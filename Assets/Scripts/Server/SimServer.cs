using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using TrafficSim.CameraSystem;
using TrafficSim.Traffic;
using TrafficSim.Vehicles;
using TrafficSim.World;
using UnityEngine;

namespace TrafficSim.Server
{
    /// <summary>
    /// TCP server cho Python API.
    /// Giao thức: mỗi message = 4 byte độ dài (uint32 big-endian) + payload.
    /// Request là JSON {"cmd": "...", ...tham số}. Response là JSON.
    /// Riêng get_frame trả về 2 message liên tiếp: JSON header rồi bytes JPEG;
    /// get_frames trả về JSON header {"frames":[...]} rồi N message JPEG theo đúng thứ tự trong header.
    ///
    /// Network chạy trên thread riêng; lệnh được đưa vào hàng đợi và thực thi trên main thread (Update).
    /// Lệnh của cùng một client luôn được xử lý và trả lời theo đúng thứ tự gửi.
    ///
    /// Tham số dòng lệnh (ghi đè giá trị trong Inspector): -port N, -width N, -height N, -sync, -seed N,
    /// -hour H (giờ trong ngày), -dayspeed S (giờ / giây mô phỏng), -weather preset, -rain R, -fog F, -clouds C.
    /// </summary>
    [DefaultExecutionOrder(-100)]
    public class SimServer : MonoBehaviour
    {
        [Header("Mạng")]
        public int port = 9000;
        [Tooltip("Chỉ nhận kết nối từ máy này. Tắt để nghe trên mọi interface (0.0.0.0)")]
        public bool localhostOnly = false;

        [Header("Mô phỏng")]
        [Tooltip("Sync: Time.timeScale = 0, mô phỏng chỉ chạy khi có lệnh step(dt)")]
        public bool syncMode = false;
        [Tooltip("Seed khi khởi động. -1 = giữ seed của VehicleSpawner")]
        public int seed = -1;
        [Tooltip("Bước con tối đa khi step (s): đèn và xe được cập nhật xen kẽ theo bước này")]
        public float maxSubstep = 0.05f;
        [Tooltip("dt tối đa cho một lệnh step (s)")]
        public float maxStepDt = 60f;

        [Header("Camera")]
        [Tooltip("Realtime: camera đang được xem tự render liên tục ở nền (async), get_frame trả frame mới nhất. Tắt = render theo từng yêu cầu")]
        public bool streamFrames = true;
        [Tooltip("Độ phân giải mặc định cho mọi CameraCapture. 0 = giữ giá trị của từng camera")]
        public int width = 1280;
        public int height = 720;

        [Header("Tham chiếu (tự tìm nếu để trống)")]
        public TrafficLightController controller;
        public VehicleSpawner spawner;
        public TrafficMetrics metrics;
        public List<CameraCapture> cameras = new List<CameraCapture>();
        public TimeOfDay timeOfDay;
        public Weather weather;
        [Tooltip("Độ cao camera ở góc overview (m), nhìn thẳng xuống tâm ngã tư")] public float overviewHeight = 45f;
        [Tooltip("FOV dọc ở góc overview (độ)")] public float overviewFov = 70f;
        public WorldLighting lighting;

        public bool logCommands = false;

        public int ClientCount { get { lock (clients) return clients.Count; } }

        TcpListener listener;
        Thread acceptThread;
        volatile bool running;
        readonly List<Client> clients = new List<Client>();
        static readonly Approach[] Approaches = { Approach.N, Approach.S, Approach.E, Approach.W };
        // giá trị thời tiết/giờ từ dòng lệnh (NaN = không đặt)
        float argHour = float.NaN, argDaySpeed = float.NaN, argRain = float.NaN, argFog = float.NaN, argClouds = float.NaN;
        string argWeather;

        // ---------- vòng đời ----------

        void Awake()
        {
            ParseCommandLine();
            if (!controller) controller = FindFirstObjectByType<TrafficLightController>();
            if (!spawner) spawner = FindFirstObjectByType<VehicleSpawner>();
            if (!metrics) metrics = FindFirstObjectByType<TrafficMetrics>();
            if (!timeOfDay) timeOfDay = FindFirstObjectByType<TimeOfDay>();
            if (!weather) weather = FindFirstObjectByType<Weather>();
            if (!lighting) lighting = FindFirstObjectByType<WorldLighting>();
            if (timeOfDay)
            {
                if (!float.IsNaN(argHour)) timeOfDay.SetHour(argHour);
                if (!float.IsNaN(argDaySpeed)) timeOfDay.speed = Mathf.Max(0f, argDaySpeed);
            }
            if (weather)
            {
                if (argWeather != null && !weather.ApplyPreset(argWeather)) Debug.LogWarning($"[SimServer] -weather '{argWeather}' không hợp lệ ({string.Join(", ", Weather.PresetNames)})");
                weather.Set(float.IsNaN(argRain) ? weather.rain : argRain, float.IsNaN(argFog) ? weather.fog : argFog, float.IsNaN(argClouds) ? weather.clouds : argClouds);
            }
            if (cameras.Count == 0) cameras.AddRange(FindObjectsByType<CameraCapture>(FindObjectsSortMode.InstanceID));
            cameras.RemoveAll(c => !c);
            // Thứ tự N, S, E, W (theo hậu tố _N/_S/_E/_W), còn lại theo tên
            int Rank(CameraCapture c) { int i = Array.FindIndex(Approaches, a => c.Name.EndsWith("_" + a)); return i < 0 ? 99 : i; }
            cameras.Sort((a, b) => Rank(a) != Rank(b) ? Rank(a).CompareTo(Rank(b)) : string.CompareOrdinal(a.Name, b.Name));
            if (width > 0 && height > 0) foreach (var c in cameras) c.SetResolution(width, height);
            foreach (var c in cameras) c.simTimeSource = () => spawner ? spawner.SimTime : Time.time;

            Application.runInBackground = true;
            ApplySyncMode();
        }

        void Start()
        {
            // Sau Awake của spawner (nó đã ResetSim với seed riêng) mới áp seed dòng lệnh
            if (seed >= 0 && spawner) { spawner.ResetSim(seed); if (controller) controller.ResetController(); }
            StartServer();
        }

        void OnDisable() => StopServer();
        void OnApplicationQuit() => StopServer();

        void ApplySyncMode()
        {
            if (controller) controller.autoTick = !syncMode;
            if (spawner) spawner.autoTick = !syncMode;
            if (timeOfDay) timeOfDay.autoTick = !syncMode;
            if (weather) weather.autoTick = !syncMode;
            Time.timeScale = syncMode ? 0f : 1f;
            foreach (var c in cameras) if (c) c.streamingAllowed = !syncMode && streamFrames;
        }

        void ParseCommandLine()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i].ToLowerInvariant();
                string next = i + 1 < args.Length ? args[i + 1] : null;
                switch (a)
                {
                    case "-port": if (int.TryParse(next, out var p)) { port = p; i++; } break;
                    case "-width": if (int.TryParse(next, out var w)) { width = w; i++; } break;
                    case "-height": if (int.TryParse(next, out var h)) { height = h; i++; } break;
                    case "-seed": if (int.TryParse(next, out var s)) { seed = s; i++; } break;
                    case "-sync": syncMode = true; break;
                    case "-hour": if (TryF(next, out var hr)) { argHour = hr; i++; } break;
                    case "-dayspeed": if (TryF(next, out var ds)) { argDaySpeed = ds; i++; } break;
                    case "-rain": if (TryF(next, out var rn)) { argRain = rn; i++; } break;
                    case "-fog": if (TryF(next, out var fg)) { argFog = fg; i++; } break;
                    case "-clouds": if (TryF(next, out var cl)) { argClouds = cl; i++; } break;
                    case "-weather": if (next != null) { argWeather = next; i++; } break;
                }
            }
        }

        static bool TryF(string s, out float v) => float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

        void StartServer()
        {
            if (running) return;
            try
            {
                listener = new TcpListener(localhostOnly ? IPAddress.Loopback : IPAddress.Any, port);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start();
            }
            catch (Exception e)
            {
                Debug.LogError($"[SimServer] Không mở được port {port}: {e.Message}");
                listener = null;
                return;
            }
            running = true;
            acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "SimServer.Accept" };
            acceptThread.Start();
            var camNames = string.Join(", ", cameras.ConvertAll(c => $"{c.Name} {c.width}x{c.height}"));
            Debug.Log($"[SimServer] Listening on port {port} ({(syncMode ? "sync" : "realtime")}). Cameras: {camNames}");
        }

        void StopServer()
        {
            if (!running) return;
            running = false;
            try { listener?.Stop(); } catch { }
            lock (clients) { foreach (var c in clients) c.Close(); clients.Clear(); }
            Time.timeScale = 1f;
            Debug.Log("[SimServer] Stopped");
        }

        void AcceptLoop()
        {
            while (running)
            {
                TcpClient tcp;
                try { tcp = listener.AcceptTcpClient(); }
                catch { break; }
                tcp.NoDelay = true;
                var c = new Client(tcp);
                lock (clients) clients.Add(c);
                c.Start();
                Debug.Log($"[SimServer] Client connected: {c.Endpoint}");
            }
        }

        // ---------- main thread ----------

        void Update()
        {
            Client[] snapshot;
            lock (clients)
            {
                clients.RemoveAll(c =>
                {
                    if (c.Alive) return false;
                    Debug.Log($"[SimServer] Client disconnected: {c.Endpoint}");
                    c.Close();
                    return true;
                });
                snapshot = clients.ToArray();
            }

            foreach (var c in snapshot)
            {
                // busy = đang chờ frame (readback bất đồng bộ): giữ các lệnh sau để trả lời đúng thứ tự
                while (!c.Busy && c.Inbox.TryDequeue(out var payload))
                    Handle(c, payload);
            }
        }

        void Handle(Client c, byte[] payload)
        {
            JObject req;
            try { req = JObject.Parse(Encoding.UTF8.GetString(payload)); }
            catch (Exception e) { c.SendJson(Error("invalid JSON: " + e.Message)); return; }

            string cmd = ((string)req["cmd"])?.Trim().ToLowerInvariant() ?? "";
            if (logCommands) Debug.Log($"[SimServer] {c.Endpoint} → {req.ToString(Formatting.None)}");
            try
            {
                switch (cmd)
                {
                    case "ping": c.SendJson(Ok()); break;
                    case "reset": c.SendJson(CmdReset(req)); break;
                    case "set_mode": c.SendJson(CmdSetMode(req)); break;
                    case "set_phase": c.SendJson(CmdSetPhase(req)); break;
                    case "set_spawn_rate": c.SendJson(CmdSetSpawnRate(req)); break;
                    case "step": c.SendJson(CmdStep(req)); break;
                    case "get_state": c.SendJson(State()); break;
                    case "get_cameras": c.SendJson(CmdGetCameras()); break;
                    case "set_camera": c.SendJson(CmdSetCamera(req)); break;
                    case "set_time_of_day": c.SendJson(CmdSetTimeOfDay(req)); break;
                    case "set_weather": c.SendJson(CmdSetWeather(req)); break;
                    case "get_frame": CmdGetFrames(c, req, false); break;
                    case "get_frames": CmdGetFrames(c, req, true); break;
                    default: c.SendJson(Error($"unknown cmd '{cmd}'")); break;
                }
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                c.SendJson(Error($"{cmd}: {e.Message}"));
            }
        }

        // ---------- lệnh ----------

        JObject CmdReset(JObject req)
        {
            int s = req["seed"] != null && req["seed"].Type != JTokenType.Null ? (int)req["seed"] : spawner.seed;
            var rates = RatesToken(req);
            if (rates != null) ApplyRates(rates);
            // vehicle_weights {car: 0.3, motorbike: 0.5, ...}: trọng số random loại xe, theo VehicleKind hoặc tên loại.
            if (req["vehicle_weights"] is JObject weights)
                foreach (var p in weights.Properties())
                {
                    var types = spawner.vehicleTypes.FindAll(t =>
                        string.Equals(t.kind.ToString(), p.Name, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(t.name, p.Name, StringComparison.OrdinalIgnoreCase));
                    if (types.Count == 0) return Error($"vehicle type '{p.Name}' not found");
                    foreach (var t in types) t.weight = Mathf.Max(0f, (float)p.Value);
                }
            spawner.ResetSim(s);
            controller.ResetController();
            metrics.ResetMetrics();
            if (weather) weather.ResetParticles(s);
            if (lighting) lighting.Apply();
            return State();
        }

        JObject CmdSetMode(JObject req)
        {
            string m = (string)(req["mode"] ?? req["value"]);
            if (!TrafficLightController.TryParseMode(m, out var mode)) return Error($"invalid mode '{m}' (auto | external)");
            controller.SetMode(mode);
            return Ok();
        }

        JObject CmdSetPhase(JObject req)
        {
            string p = (string)(req["phase"] ?? req["value"]);
            if (!TrafficLightController.TryParsePhase(p, out var phase) || !TrafficLightController.IsGreen(phase))
                return Error($"invalid phase '{p}' (NS_GREEN | EW_GREEN)");
            controller.RequestPhase(phase);
            return Ok();
        }

        JObject CmdSetSpawnRate(JObject req)
        {
            var rates = RatesToken(req);
            if (rates == null) return Error("missing spawn_rate {N,S,E,W}");
            ApplyRates(rates);
            return Ok();
        }

        JObject CmdStep(JObject req)
        {
            if (!syncMode) return Error("step chỉ dùng ở chế độ sync (chạy app với -sync)");
            float dt = req["dt"] != null ? (float)req["dt"] : 0.05f;
            if (!(dt >= 0f)) return Error("dt must be >= 0");
            dt = Mathf.Min(dt, maxStepDt);
            Advance(dt);
            if (weather) weather.Tick(dt);
            if (lighting) lighting.Apply();
            return State();
        }

        /// <summary>Chạy mô phỏng thêm đúng dt giây: đèn và xe được cập nhật xen kẽ theo bước con.</summary>
        public void Advance(float dt)
        {
            float h = Mathf.Max(1e-3f, maxSubstep);
            while (dt > 1e-6f)
            {
                float step = Mathf.Min(dt, h);
                controller.Tick(step);
                spawner.Tick(step);
                if (timeOfDay) timeOfDay.Tick(step);
                dt -= step;
            }
            metrics.Recount();
        }

        /// <summary>{"hour": 0..24, "speed": giờ / giây mô phỏng}. Thiếu tham số nào thì giữ nguyên.</summary>
        JObject CmdSetTimeOfDay(JObject req)
        {
            if (!timeOfDay) return Error("scene không có TimeOfDay (chạy lại TrafficSim/Build Intersection)");
            var h = req["hour"] ?? req["value"];
            if (h != null && h.Type != JTokenType.Null) timeOfDay.SetHour((float)h);
            if (req["speed"] != null && req["speed"].Type != JTokenType.Null) timeOfDay.speed = Mathf.Max(0f, (float)req["speed"]);
            if (lighting) lighting.Apply();
            var r = Ok();
            r["time_of_day"] = TimeState();
            return r;
        }

        /// <summary>{"preset": clear|cloudy|light_rain|rain|storm|fog, "rain", "fog", "clouds", "wetness" (null hoặc &lt;0 = theo mưa)}. Preset áp trước rồi mới tới các giá trị riêng.</summary>
        JObject CmdSetWeather(JObject req)
        {
            if (!weather) return Error("scene không có Weather (chạy lại TrafficSim/Build Intersection)");
            string preset = (string)req["preset"];
            if (!string.IsNullOrEmpty(preset) && !weather.ApplyPreset(preset))
                return Error($"invalid preset '{preset}' ({string.Join(", ", Weather.PresetNames)})");
            float Get(string k, float cur) => req[k] != null && req[k].Type != JTokenType.Null ? (float)req[k] : cur;
            weather.Set(Get("rain", weather.rain), Get("fog", weather.fog), Get("clouds", weather.clouds));
            if (req.ContainsKey("wetness")) weather.wetness = req["wetness"].Type == JTokenType.Null ? -1f : Mathf.Clamp((float)req["wetness"], -1f, 1f);
            if (lighting) lighting.Apply();
            var r = Ok();
            r["weather"] = WeatherState();
            return r;
        }

        JObject TimeState() => timeOfDay ? new JObject
        {
            ["hour"] = Round(timeOfDay.hour, 4),
            ["speed"] = timeOfDay.speed,
            ["sun_elevation"] = Round(timeOfDay.SunElevation, 2),
            ["daylight"] = Round(timeOfDay.Daylight),
            ["lights_on"] = lighting && lighting.VehicleLightsOn,
        } : null;

        JObject WeatherState() => weather ? new JObject
        {
            ["rain"] = Round(weather.rain), ["fog"] = Round(weather.fog), ["clouds"] = Round(weather.clouds),
            ["wetness"] = Round(weather.EffectiveWetness),
        } : null;

        JObject CmdGetCameras()
        {
            var arr = new JArray();
            foreach (var cam in cameras) arr.Add(CameraInfo(cam));
            var r = Ok();
            r["cameras"] = arr;
            return r;
        }

        static JObject CameraInfo(CameraCapture cam)
        {
            var p = cam.transform.position;
            var e = cam.transform.eulerAngles;
            return new JObject
            {
                ["name"] = cam.Name, ["width"] = cam.width, ["height"] = cam.height, ["view"] = cam.View,
                ["position"] = new JArray(Round(p.x, 2), Round(p.y, 2), Round(p.z, 2)),
                ["yaw"] = Round(e.y, 2), ["pitch"] = Round(e.x > 180f ? e.x - 360f : e.x, 2), ["fov"] = Round(cam.Cam.fieldOfView, 2),
            };
        }

        /// <summary>
        /// {"camera", "view": approach|junction|overview, "position": [x,y,z], "yaw", "pitch", "fov"} (độ).
        /// approach = góc gốc nhìn dọc nhánh về phía xe tới; junction = cùng chỗ, quay 180° nhìn vào lòng ngã tư;
        /// overview = trên tâm ngã tư cao overviewHeight m nhìn thẳng xuống, thấy cả 4 nhánh.
        /// position/yaw/pitch/fov (nếu có) ghi đè lên góc đã chọn. Thiếu view thì lấy góc gốc của camera.
        /// </summary>
        JObject CmdSetCamera(JObject req)
        {
            var cam = FindCamera((string)req["camera"]);
            if (!cam) return Error($"unknown camera '{(string)req["camera"]}'");
            string view = ((string)req["view"] ?? "approach").Trim().ToLowerInvariant();
            var home = cam.HomeRotation.eulerAngles;
            float yaw = home.y, pitch = home.x, fov = cam.HomeFov;
            var pos = cam.HomePosition;
            switch (view)
            {
                case "approach": break;
                case "junction": yaw += 180f; break;
                case "overview": pos = new Vector3(0f, overviewHeight, 0f); pitch = 90f; fov = overviewFov; break;
                default: return Error($"invalid view '{view}' (approach, junction, overview)");
            }
            try
            {
                if (req["position"] is JArray a && a.Count == 3) pos = new Vector3((float)a[0], (float)a[1], (float)a[2]);
                else if (req["position"] != null && req["position"].Type != JTokenType.Null) return Error("position must be [x, y, z]");
                float Get(string k, float cur) => req[k] != null && req[k].Type != JTokenType.Null ? (float)req[k] : cur;
                yaw = Get("yaw", yaw); pitch = Get("pitch", pitch); fov = Get("fov", fov);
            }
            catch (Exception e) when (e is FormatException || e is ArgumentException || e is InvalidCastException)
            {
                return Error("position/yaw/pitch/fov must be numbers");
            }
            cam.SetPose(pos, Quaternion.Euler(Mathf.Clamp(pitch, -90f, 90f), yaw, 0f), fov, view);
            if (weather) weather.RefreshFocus();
            var r = Ok();
            r["camera"] = CameraInfo(cam);
            return r;
        }

        /// <summary>
        /// get_frame (một camera) và get_frames (nhiều camera, mặc định tất cả).
        /// Sync: render mọi camera ngay rồi đọc về (GPU vẽ liên tiếp, chờ một lần), ảnh khớp đúng sim_time hiện tại.
        /// Realtime: lấy frame stream mới hơn frame client đã nhận gần nhất của camera đó.
        /// Trả về header JSON rồi lần lượt N message JPEG theo đúng thứ tự camera trong header.
        /// Tham số state=true: kèm luôn state vào header (đỡ một lượt gửi/nhận).
        /// </summary>
        void CmdGetFrames(Client c, JObject req, bool multi)
        {
            var list = new List<CameraCapture>();
            var tok = multi ? req["cameras"] : req["camera"];
            var names = new List<string>();
            if (tok == null || tok.Type == JTokenType.Null) { if (!multi) names.Add(null); }
            else if (tok is JArray arr) foreach (var t in arr) names.Add((string)t);
            else names.Add((string)tok);
            if (multi && names.Count == 0) foreach (var cam in cameras) names.Add(cam.Name);   // bỏ trống = tất cả
            foreach (var n in names)
            {
                var cam = FindCamera(n);
                if (cam == null)
                {
                    c.SendJson(Error($"camera '{n}' not found. Có: {string.Join(", ", cameras.ConvertAll(x => x.Name))}"));
                    return;
                }
                list.Add(cam);
            }
            if (list.Count == 0) { c.SendJson(Error("no camera")); return; }

            int quality = req["quality"] != null && req["quality"].Type != JTokenType.Null ? (int)req["quality"] : -1;
            JObject state = req["state"] != null && (bool)req["state"] ? State() : null;
            bool stream = !syncMode && streamFrames;
            bool withBoxes = req["boxes"] != null && req["boxes"].Type == JTokenType.Boolean && (bool)req["boxes"];
            // Frame stream được render trước lúc nhận lệnh, hộp tính lúc này sẽ lệch với ảnh.
            if (withBoxes && stream) { c.SendJson(Error("boxes chỉ dùng được ở chế độ sync (-sync)")); return; }
            var boxes = new List<BoxLabeler.Box>[list.Count];

            int count = list.Count, remaining = count;
            var frames = new CapturedFrame[count];
            string firstErr = null;
            c.Busy = true; // callback có thể chạy ngay (frame stream đã sẵn) nên phải đặt trước

            void Done(int i, CapturedFrame f, string err)
            {
                if (f == null) Interlocked.CompareExchange(ref firstErr, err ?? "capture failed", null);
                frames[i] = f;
                if (Interlocked.Decrement(ref remaining) != 0) return;
                // frame cuối cùng xong (thread pool hoặc main thread)
                if (firstErr != null) c.SendJson(Error("capture failed: " + firstErr));
                else
                {
                    JObject header;
                    if (multi)
                    {
                        header = Ok();
                        var arr2 = new JArray();
                        for (int k = 0; k < count; k++) arr2.Add(WithBoxes(FrameMeta(frames[k]), boxes[k]));
                        header["frames"] = arr2;
                    }
                    else
                    {
                        header = WithBoxes(FrameMeta(frames[0]), boxes[0]);
                        header["ok"] = true;
                    }
                    if (state != null) header["state"] = state;
                    var jpegs = new byte[count][];
                    for (int k = 0; k < count; k++)
                    {
                        jpegs[k] = frames[k].jpeg;
                        c.LastFrameId[frames[k].camera] = frames[k].frameId;
                    }
                    c.SendFrames(header, jpegs);
                }
                c.Busy = false;
            }

            if (stream)
            {
                for (int i = 0; i < count; i++)
                {
                    int idx = i;
                    if (quality > 0) list[i].jpegQuality = Mathf.Clamp(quality, 1, 100);
                    c.LastFrameId.TryGetValue(list[i].Name, out long after);
                    list[i].RequestLatest(after, (f, e) => Done(idx, f, e));
                }
            }
            else
            {
                if (lighting) lighting.Apply();
                foreach (var cam in list) cam.Render();
                if (withBoxes)
                    for (int i = 0; i < count; i++) boxes[i] = BoxLabeler.Compute(list[i], spawner ? spawner.Vehicles : new List<Vehicle>());
                for (int i = 0; i < count; i++)
                {
                    int idx = i;
                    list[i].Readback(true, (f, e) => Done(idx, f, e), quality);
                }
            }
        }

        static JObject FrameMeta(CapturedFrame f) => new JObject
        {
            ["camera"] = f.camera, ["width"] = f.width, ["height"] = f.height, ["format"] = "jpeg",
            ["size"] = f.jpeg.Length, ["sim_time"] = Math.Round(f.simTime, 4), ["frame_id"] = f.frameId,
        };

        // boxes: [{id, cls, x1, y1, x2, y2, visible, in_frame}], pixel, gốc trên-trái.
        static JObject WithBoxes(JObject meta, List<BoxLabeler.Box> boxes)
        {
            if (boxes == null) return meta;
            var arr = new JArray();
            foreach (var b in boxes)
                arr.Add(new JObject
                {
                    ["id"] = b.id, ["cls"] = b.kind.ToString().ToLowerInvariant(),
                    ["x1"] = Math.Round(b.x1, 1), ["y1"] = Math.Round(b.y1, 1),
                    ["x2"] = Math.Round(b.x2, 1), ["y2"] = Math.Round(b.y2, 1),
                    ["visible"] = Math.Round(b.visible, 3), ["in_frame"] = Math.Round(b.inFrame, 3),
                });
            meta["boxes"] = arr;
            return meta;
        }

        CameraCapture FindCamera(string name)
        {
            if (cameras.Count == 0) return null;
            if (string.IsNullOrEmpty(name)) return cameras[0];
            foreach (var cam in cameras)
                if (string.Equals(cam.Name, name, StringComparison.OrdinalIgnoreCase)) return cam;
            // cho phép viết tắt "N" thay cho "Cam_N"
            foreach (var cam in cameras)
                if (cam.Name.EndsWith("_" + name, StringComparison.OrdinalIgnoreCase)) return cam;
            return null;
        }

        // ---------- state ----------

        JObject State()
        {
            var s = metrics.Snapshot();
            var r = Ok();
            r["phase"] = controller.CurrentPhase.ToString();
            r["phase_time"] = Round(controller.PhaseTime);
            float rem = controller.PhaseRemaining;
            r["phase_remaining"] = float.IsInfinity(rem) ? null : (JToken)Round(rem);
            r["mode"] = controller.mode.ToString().ToLowerInvariant();
            r["sync"] = syncMode;
            r["queue"] = PerApproach(i => s.queue[i]);
            r["wait"] = PerApproach(i => Round(s.currentWait[i]));
            r["avg_wait"] = PerApproach(i => Round(s.avgWait[i]));
            r["throughput"] = PerApproach(i => s.throughput[i]);
            r["flow"] = PerApproach(i => Round(s.recentFlow[i]));
            r["spawn_rate"] = PerApproach(i => spawner.spawnRate.Get(Approaches[i]));
            r["avg_wait_all"] = Round(s.avgWaitAll);
            r["throughput_all"] = s.throughputAll;
            r["vehicles"] = s.vehiclesInScene;
            r["sim_time"] = Round(s.simTime, 4);
            r["time_of_day"] = TimeState();
            r["weather"] = WeatherState();
            return r;
        }

        static JObject PerApproach(Func<int, JToken> f)
        {
            var o = new JObject();
            for (int i = 0; i < 4; i++) o[Approaches[i].ToString()] = f(i);
            return o;
        }

        static double Round(float v, int digits = 3) => Math.Round(v, digits);

        static JObject RatesToken(JObject req)
        {
            if (req["spawn_rate"] is JObject o) return o;
            if (req["rates"] is JObject r) return r;
            // cho phép gửi thẳng {"cmd":"set_spawn_rate","N":0.3,...}
            foreach (var a in Approaches) if (req[a.ToString()] != null) return req;
            return null;
        }

        void ApplyRates(JObject rates)
        {
            foreach (var prop in rates.Properties())
            {
                if (!Enum.TryParse(prop.Name.Trim(), true, out Approach a)) continue;
                spawner.SetSpawnRate(a, Mathf.Max(0f, prop.Value.Value<float>()));
            }
        }

        static JObject Ok() => new JObject { ["ok"] = true };
        static JObject Error(string msg) => new JObject { ["ok"] = false, ["error"] = msg };

        // ---------- kết nối ----------

        class Client
        {
            readonly TcpClient tcp;
            readonly NetworkStream stream;
            readonly BlockingCollection<byte[]> outbox = new BlockingCollection<byte[]>();
            public readonly ConcurrentQueue<byte[]> Inbox = new ConcurrentQueue<byte[]>();
            public readonly string Endpoint;
            volatile bool alive = true;
            volatile bool busy;
            public bool Alive => alive;
            public bool Busy { get => busy; set => busy = value; }
            /// <summary>frame_id gần nhất client đã nhận theo camera (để stream không gửi trùng frame).</summary>
            public readonly ConcurrentDictionary<string, long> LastFrameId = new ConcurrentDictionary<string, long>();

            const int MaxMessage = 64 * 1024 * 1024;

            public Client(TcpClient tcp)
            {
                this.tcp = tcp;
                stream = tcp.GetStream();
                Endpoint = tcp.Client.RemoteEndPoint?.ToString() ?? "?";
            }

            public void Start()
            {
                new Thread(ReadLoop) { IsBackground = true, Name = "SimServer.Read " + Endpoint }.Start();
                new Thread(WriteLoop) { IsBackground = true, Name = "SimServer.Write " + Endpoint }.Start();
            }

            void ReadLoop()
            {
                var lenBuf = new byte[4];
                try
                {
                    while (alive)
                    {
                        if (!ReadExact(lenBuf, 4)) break;
                        int len = (lenBuf[0] << 24) | (lenBuf[1] << 16) | (lenBuf[2] << 8) | lenBuf[3];
                        if (len < 0 || len > MaxMessage) throw new IOException($"message too large ({len} bytes)");
                        var payload = new byte[len];
                        if (!ReadExact(payload, len)) break;
                        Inbox.Enqueue(payload);
                    }
                }
                catch (Exception e)
                {
                    if (alive) Debug.Log($"[SimServer] {Endpoint}: {e.Message}");
                }
                alive = false;
                outbox.CompleteAdding();
            }

            bool ReadExact(byte[] buf, int n)
            {
                int off = 0;
                while (off < n)
                {
                    int r = stream.Read(buf, off, n - off);
                    if (r <= 0) return false;
                    off += r;
                }
                return true;
            }

            void WriteLoop()
            {
                try
                {
                    foreach (var msg in outbox.GetConsumingEnumerable())
                        stream.Write(msg, 0, msg.Length);
                }
                catch { }
                alive = false;
            }

            static byte[] Frame(byte[] payload)
            {
                var buf = new byte[4 + payload.Length];
                int n = payload.Length;
                buf[0] = (byte)(n >> 24); buf[1] = (byte)(n >> 16); buf[2] = (byte)(n >> 8); buf[3] = (byte)n;
                Buffer.BlockCopy(payload, 0, buf, 4, n);
                return buf;
            }

            void Enqueue(byte[] msg)
            {
                try { if (!outbox.IsAddingCompleted) outbox.Add(msg); } catch (InvalidOperationException) { }
            }

            public void SendJson(JObject o) => Enqueue(Frame(Encoding.UTF8.GetBytes(o.ToString(Formatting.None))));

            /// <summary>Header và các JPEG được gộp thành một khối nên không bị xen bởi message khác.</summary>
            public void SendFrames(JObject header, byte[][] jpegs)
            {
                var h = Encoding.UTF8.GetBytes(header.ToString(Formatting.None));
                int total = 4 + h.Length;
                foreach (var j in jpegs) total += 4 + j.Length;
                var buf = new byte[total];
                int off = Put(buf, 0, h);
                foreach (var j in jpegs) off = Put(buf, off, j);
                Enqueue(buf);
            }

            static int Put(byte[] buf, int off, byte[] payload)
            {
                int n = payload.Length;
                buf[off] = (byte)(n >> 24); buf[off + 1] = (byte)(n >> 16); buf[off + 2] = (byte)(n >> 8); buf[off + 3] = (byte)n;
                Buffer.BlockCopy(payload, 0, buf, off + 4, n);
                return off + 4 + n;
            }

            public void Close()
            {
                alive = false;
                try { outbox.CompleteAdding(); } catch { }
                try { tcp.Close(); } catch { }
            }
        }
    }
}
