using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace TrafficSim.CameraSystem
{
    /// <summary>Một frame đã mã hóa JPEG.</summary>
    public class CapturedFrame
    {
        public string camera;
        public int width, height;
        public float simTime;
        public long frameId;
        public byte[] jpeg;
    }

    /// <summary>
    /// Gắn vào camera trên cột đèn. Camera để disabled (không tự render vào màn hình).
    /// Hai cách lấy ảnh:
    /// - Theo yêu cầu: Render() rồi Readback() — dùng ở chế độ sync để ảnh khớp đúng bước mô phỏng.
    ///   Render nhiều camera trước rồi mới Readback để GPU vẽ liên tiếp, chỉ phải chờ một lần.
    /// - Stream (realtime): RequestLatest() đánh dấu camera đang được xem; LateUpdate tự render
    ///   tối đa streamMaxFps lần/giây, đọc về bất đồng bộ (main thread không chờ GPU) và giữ frame mới nhất.
    ///   Không ai xem trong streamIdleTimeout giây thì ngừng render.
    /// JPEG được mã hóa trên thread pool (ImageConversion.EncodeArrayToJPG an toàn với thread).
    /// Các hàm public gọi trên main thread; callback chạy trên thread pool.
    /// </summary>
    [RequireComponent(typeof(Camera))]
    public class CameraCapture : MonoBehaviour
    {
        [Tooltip("Tên dùng trong API (get_frame camera=...). Để trống = tên GameObject")]
        public string cameraName = "";
        [Min(16)] public int width = 1280;
        [Min(16)] public int height = 720;
        [Range(1, 100)] public int jpegQuality = 85;
        [Tooltip("MSAA của RenderTexture (1, 2, 4, 8)")] public int antiAliasing = 4;

        [Header("Góc nhìn")]
        [Tooltip("Độ cao ở góc overview (m), nhìn thẳng xuống tâm ngã tư")] public float overviewHeight = 45f;
        [Tooltip("FOV dọc ở góc overview (độ)")] public float overviewFov = 70f;

        [Header("Stream (realtime)")]
        [Tooltip("Cho phép tự render liên tục khi có client xem. SimServer tắt ở chế độ sync")]
        public bool streamingAllowed = true;
        [Tooltip("Số frame tối đa mỗi giây khi stream")] [Min(1f)] public float streamMaxFps = 30f;
        [Tooltip("Không có yêu cầu trong chừng này giây thì ngừng render (s)")] public float streamIdleTimeout = 2f;
        [Tooltip("Mỗi frame màn hình chỉ render tối đa một camera stream, camera chờ lâu nhất được trước (scene mobile)")] public bool staggerStream = false;
        [Tooltip("Số frame đang đọc về/mã hóa cùng lúc tối đa")] [Range(1, 4)] public int maxInFlight = 2;

        /// <summary>Nguồn thời gian mô phỏng để gắn vào frame (SimServer đặt).</summary>
        public Func<float> simTimeSource;

        public string Name => string.IsNullOrEmpty(cameraName) ? gameObject.name : cameraName;
        public Camera Cam { get; private set; }
        public RenderTexture Target => rt;
        public bool Streaming => streamingAllowed && Time.unscaledTime - lastDemand < streamIdleTimeout;

        /// <summary>Tư thế lúc khởi động (góc "approach"), để set_camera đổi góc rồi quay lại được.</summary>
        public Vector3 HomePosition { get; private set; }
        public Quaternion HomeRotation { get; private set; }
        public float HomeFov { get; private set; }
        /// <summary>Tên góc nhìn hiện tại (approach, junction, overview).</summary>
        public string View = "approach";

        RenderTexture rt;
        long frameCounter, staleUpTo;
        int inFlight;
        float lastDemand = -1e9f, lastShot = -1e9f;
        static readonly List<CameraCapture> all = new List<CameraCapture>();
        static int lastStreamFrame = -1;
        readonly object sync = new object();
        CapturedFrame latest;
        readonly List<(long after, Action<CapturedFrame, string> cb)> waiters = new List<(long, Action<CapturedFrame, string>)>();

        float SimTime => simTimeSource != null ? simTimeSource() : Time.time;

        void Awake()
        {
            Cam = GetComponent<Camera>();
            Cam.enabled = false;
            HomePosition = transform.position;
            HomeRotation = transform.rotation;
            HomeFov = Cam.fieldOfView;
        }

        public static readonly string[] ViewNames = { "approach", "junction", "overview" };

        /// <summary>
        /// Tư thế của góc nhìn có tên: approach = góc gốc nhìn dọc nhánh về phía xe tới; junction = cùng chỗ,
        /// quay 180° nhìn vào lòng ngã tư; overview = trên tâm ngã tư cao overviewHeight m nhìn thẳng xuống.
        /// Trả về false nếu tên sai.
        /// </summary>
        public bool ViewPose(string view, out Vector3 pos, out float yaw, out float pitch, out float fov)
        {
            var home = HomeRotation.eulerAngles;
            pos = HomePosition; yaw = home.y; pitch = home.x; fov = HomeFov;
            switch (view)
            {
                case "approach": return true;
                case "junction": yaw += 180f; return true;
                case "overview": pos = new Vector3(0f, overviewHeight, 0f); pitch = 90f; fov = overviewFov; return true;
                default: return false;
            }
        }

        /// <summary>Đặt tư thế camera. Frame stream đã chụp trước đó bị bỏ để client không nhận ảnh góc cũ.</summary>
        public void SetPose(Vector3 position, Quaternion rotation, float fov, string view)
        {
            transform.SetPositionAndRotation(position, rotation);
            Cam.fieldOfView = Mathf.Clamp(fov, 1f, 179f);
            View = view;
            lock (sync) { staleUpTo = frameCounter; if (latest != null && latest.frameId <= staleUpTo) latest = null; }
        }

        void OnEnable() => all.Add(this);
        void OnDisable() => all.Remove(this);

        bool ReadyToShoot => Streaming && Volatile.Read(ref inFlight) < maxInFlight;

        /// <summary>staggerStream: frame này đã có camera render, hoặc có camera khác chờ lâu hơn.</summary>
        bool MustYield()
        {
            if (lastStreamFrame == Time.frameCount) return true;
            foreach (var o in all) if (o != this && o.ReadyToShoot && o.lastShot < lastShot) return true;
            return false;
        }

        void OnDestroy()
        {
            FailWaiters("camera destroyed");
            if (rt) { rt.Release(); Destroy(rt); }
        }

        public void SetResolution(int w, int h)
        {
            width = Mathf.Clamp(w, 16, 7680);
            height = Mathf.Clamp(h, 16, 4320);
        }

        void EnsureTarget()
        {
            if (rt && rt.width == width && rt.height == height) return;
            if (rt) { rt.Release(); Destroy(rt); }
            // sRGB: dữ liệu đọc về đã ở không gian màu hiển thị, mã hóa JPEG trực tiếp
            rt = new RenderTexture(width, height, 24, GraphicsFormat.R8G8B8A8_SRGB)
            {
                antiAliasing = Mathf.Max(1, antiAliasing),
                name = "Capture_" + Name,
            };
            rt.Create();
        }

        // ---------- theo yêu cầu ----------

        /// <summary>Render trạng thái hiện tại của scene vào RenderTexture (chưa đọc về).</summary>
        public void Render()
        {
            EnsureTarget();
            var prev = Cam.targetTexture;
            Cam.targetTexture = rt;
            Cam.Render();
            Cam.targetTexture = prev;
        }

        /// <summary>
        /// Đọc RenderTexture về rồi mã hóa JPEG trên thread pool.
        /// wait = true: chờ GPU ngay trong frame này (độ trễ thấp nhất, dùng cho sync).
        /// GPU xử lý theo thứ tự nên readback sau một lần Render vẫn lấy đúng ảnh dù RT bị render lại sau đó.
        /// </summary>
        public void Readback(bool wait, Action<CapturedFrame, string> onDone, int quality = -1)
        {
            if (!rt) { onDone(null, "nothing rendered"); return; }
            int w = rt.width, h = rt.height;
            int q = quality > 0 ? Mathf.Clamp(quality, 1, 100) : jpegQuality;
            long id = ++frameCounter;
            float simTime = SimTime;
            string camName = Name;

            if (wait)
            {
                var r = AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32);
                r.WaitForCompletion();
                OnReadback(r);
            }
            else AsyncGPUReadback.Request(rt, 0, TextureFormat.RGBA32, OnReadback);

            void OnReadback(AsyncGPUReadbackRequest req)
            {
                if (req.hasError) { onDone(null, "GPU readback failed"); return; }
                // Copy ra mảng managed trên main thread (NativeArray của request chỉ sống trong callback)
                var raw = req.GetData<byte>().ToArray();
                Task.Run(() =>
                {
                    CapturedFrame frame = null; string err = null;
                    try
                    {
                        // Dữ liệu readback theo thứ tự hàng từ dưới lên, giống Texture2D nên EncodeArrayToJPG cho ảnh đúng chiều
                        var jpg = ImageConversion.EncodeArrayToJPG(raw, GraphicsFormat.R8G8B8A8_UNorm, (uint)w, (uint)h, 0, q);
                        frame = new CapturedFrame { camera = camName, width = w, height = h, simTime = simTime, frameId = id, jpeg = jpg };
                    }
                    catch (Exception e) { err = e.Message; }
                    onDone(frame, err);
                });
            }
        }

        /// <summary>Render + Readback(wait).</summary>
        public void Capture(Action<CapturedFrame, string> onDone, int quality = -1)
        {
            Render();
            Readback(true, onDone, quality);
        }

        // ---------- stream ----------

        /// <summary>
        /// Trả về frame stream có frameId &gt; afterId (frame mới nhất nếu đã có, không thì chờ frame kế tiếp).
        /// Nếu camera đang nghỉ (lâu không ai xem) thì luôn chờ frame mới để không trả ảnh cũ.
        /// </summary>
        public void RequestLatest(long afterId, Action<CapturedFrame, string> cb)
        {
            bool wasIdle = !Streaming;
            lastDemand = Time.unscaledTime;
            CapturedFrame ready = null;
            lock (sync)
            {
                if (wasIdle && latest != null) afterId = Math.Max(afterId, latest.frameId);
                afterId = Math.Max(afterId, staleUpTo);
                if (latest != null && latest.frameId > afterId) ready = latest;
                else waiters.Add((afterId, cb));
            }
            if (ready != null) cb(ready, null);
        }

        void LateUpdate()
        {
            if (!ReadyToShoot) return;
            if (Time.unscaledTime - lastShot < 1f / streamMaxFps - 1e-4f) return;
            if (staggerStream && MustYield()) return;
            lastStreamFrame = Time.frameCount;
            lastShot = Time.unscaledTime;
            Interlocked.Increment(ref inFlight);
            Render();
            Readback(false, (frame, err) =>
            {
                Interlocked.Decrement(ref inFlight);
                Publish(frame, err);
            });
        }

        void Publish(CapturedFrame frame, string err)
        {
            var fire = new List<Action<CapturedFrame, string>>();
            CapturedFrame result;
            lock (sync)
            {
                if (frame != null && frame.frameId <= staleUpTo) return; // chụp trước khi đổi góc: bỏ, waiter chờ frame sau
                if (frame != null && (latest == null || frame.frameId > latest.frameId)) latest = frame;
                result = latest;
                for (int i = waiters.Count - 1; i >= 0; i--)
                {
                    if (frame == null || (result != null && result.frameId > waiters[i].after))
                    {
                        fire.Add(waiters[i].cb);
                        waiters.RemoveAt(i);
                    }
                }
            }
            foreach (var cb in fire)
            {
                if (frame == null) cb(null, err ?? "capture failed");
                else cb(result, null);
            }
        }

        void FailWaiters(string err)
        {
            List<(long, Action<CapturedFrame, string>)> list;
            lock (sync) { list = new List<(long, Action<CapturedFrame, string>)>(waiters); waiters.Clear(); }
            foreach (var (_, cb) in list) cb(null, err);
        }
    }
}
