using System;
using System.Collections.Generic;
using TrafficSim.Traffic;
using UnityEngine;

namespace TrafficSim.Vehicles
{
    [Serializable]
    public class SpawnRates
    {
        [Min(0f)] public float N = 0.25f, S = 0.25f, E = 0.25f, W = 0.25f;
        public float Get(Approach a) => a switch { Approach.N => N, Approach.S => S, Approach.E => E, _ => W };
        public void Set(Approach a, float v)
        {
            v = Mathf.Max(0f, v);
            switch (a) { case Approach.N: N = v; break; case Approach.S: S = v; break; case Approach.E: E = v; break; default: W = v; break; }
        }
    }

    /// <summary>
    /// Sinh xe (Poisson) và chạy mô phỏng chuyển động cho mọi xe.
    /// Mô hình bám xe: IDM. Dừng ở vạch khi đèn đỏ / vàng (nếu còn đủ quãng phanh).
    /// Đèn xanh cho mọi hướng rẽ đi tiếp; chỉ phanh vì xe chắn đường và va chạm thực. Tick(dt) dùng cho chế độ sync.
    /// </summary>
    public partial class VehicleSpawner : MonoBehaviour
    {
        public LaneManager lanes;
        public TrafficLightController controller;

        [Header("Lưu lượng")]
        [Tooltip("Xe/giây cho mỗi hướng (phân phối Poisson)")] public SpawnRates spawnRate = new SpawnRates();
        [Range(0f, 1f)] public float leftTurnRatio = 0.2f;
        [Range(0f, 1f)] public float rightTurnRatio = 0.2f;
        public List<VehicleType> vehicleTypes = VehicleType.Defaults();
        public int seed = 0;
        [Min(1)] public int maxVehicles = 300;

        [Header("IDM")]
        public float minGap = 2f;
        public float timeHeadway = 1.4f;
        public float maxDecel = 8f;
        public float lookAhead = 60f;

        [Header("Xe lượn ngang (xe máy)")]
        [Tooltip("Góc lái tối đa so với làn khi lượn (độ). Vận tốc ngang = tan(góc) × vận tốc dọc → đứng yên thì không dạt ngang")]
        [Range(2f, 25f)] public float maxSteerAngle = 12f;
        [Tooltip("Tốc độ đổi góc lái theo quãng đường (tan góc / m). Nhỏ = lượn mềm")] public float steerRate = 0.15f;
        [Tooltip("Xe đang đứng yên chỉ chạy tiếp khi phía trước trống ít nhất chừng này (m) – không nhích từng chút trong hàng chờ")]
        public float startGap = 0.2f;
        [Tooltip("Đang giảm tốc mà vận tốc dưới ngưỡng này (m/s) thì dừng hẳn")] public float stopSpeed = 0.2f;
        [Tooltip("Khoảng thời gian trung bình giữa hai lần đổi vị trí ngang (s)")] public float wanderInterval = 3f;
        [Tooltip("Biên độ mỗi lần lượn (m)")] public float wanderAmplitude = 1.2f;
        [Tooltip("Luồn lách tìm khe trống khi bị xe trước chặn")] public bool filtering = true;
        [Tooltip("Khoảng cách tối thiểu từ thân xe tới tim đường / mép vỉa (m)")] public float edgeMargin = 0.3f;
        [Tooltip("Khoảng hở ngang tối thiểu với xe bên cạnh khi lượn (m)")] public float sideClearance = 0.35f;
        [Tooltip("Xe sắp rẽ chỉ lượn trong phần này của mặt đường chiều vào, phía hướng rẽ (0..1)")] [Range(0.3f, 1f)] public float turnSideFraction = 0.55f;
        [Tooltip("Lệch ngang tối đa so với quỹ đạo khi đang rẽ trong ngã tư (m)")] public float turnLateralMax = 0.6f;

        // Retained for existing serialized scenes; junction admission replaces the old
        // in-junction commitment/braking protocol.
        [HideInInspector] public float leftCommitDecel = 4f;
        [HideInInspector] public float leftClearGap = 3f;

        [Header("Đèn tín hiệu")]
        [Tooltip("Chỉ qua vạch khi đèn xanh: đèn vàng thì dừng (phanh tới maxDecel), chỉ đi tiếp khi về vật lý không thể dừng trước vạch. " +
                 "Tắt = luật vùng lưỡng nan cũ (không phanh êm kịp thì đi tiếp khi vàng).")]
        public bool strictGreen = true;
        [Tooltip("Xe nhìn đồng hồ đếm ngược: còn xanh mà ước tính không kịp tới vạch trước khi hết xanh thì giảm tốc dừng từ sớm (chỉ ở chế độ Auto)")]
        public bool anticipateGreenEnd = false;
        [Tooltip("Thời gian phản xạ của xe đứng đầu hàng khi đèn chuyển xanh (s), random trong [min, max]")]
        public Vector2 startReaction = Vector2.zero;
        [Tooltip("Đèn không xanh vẫn được rẽ phải: dừng ở vạch rồi đi khi không có xe được đi vào cùng nhánh ra")]
        public bool rightOnRed = true;
        [Tooltip("Rẽ phải khi đèn đỏ chỉ đi khi mọi xe xung đột còn cách vạch dừng của nó quá chừng này giây (s)")]
        [Min(0f)] public float rightOnRedGap = 4f;

        [Header("Giao cắt")]
        [HideInInspector] public float crossTimeMargin = 1f;
        [Tooltip("Khoảng đệm sau đuôi xe trước khi giải phóng quyền đi qua tuyến xung đột (m)")]
        public float junctionHardMargin = 0.3f;
        [Tooltip("Bắt đầu xét giao cắt khi đầu xe còn cách vạch dừng chừng này (m), để kịp phanh")]
        public float preStopLook = 25f;
        [Tooltip("Khoảng hở bảo vệ giữa hai thân xe khi kiểm tra chuyển động (m)")]
        [Min(0f)] public float collisionClearance = 0.05f;
        [Tooltip("Chỉ phanh nhường xe cắt ngang khi dự đoán hai thân xe va chạm trong chừng này giây")]
        [Range(0.5f, 3f)] public float collisionLookAheadTime = 2f;

        [Header("Mô phỏng")]
        public bool autoTick = true;
        [Tooltip("Bước con tối đa (s)")] public float maxSubstep = 0.05f;

        [Header("Hình ảnh")]
        public VehicleMaterials materials = new VehicleMaterials();

        public readonly List<Vehicle> Vehicles = new List<Vehicle>();
        public float SimTime { get; private set; }
        public int TotalSpawned { get; private set; }
        public event Action<Vehicle> OnVehicleSpawned;
        /// <summary>Gọi trước khi xe bị hủy khi ra khỏi vùng mô phỏng.</summary>
        public event Action<Vehicle> OnVehicleExited;
        /// <summary>Gọi khi đầu xe vừa qua vạch dừng (waitTime lúc này là tổng thời gian đã chờ trước vạch).</summary>
        public event Action<Vehicle> OnVehicleCrossedStopLine;
        /// <summary>Gọi sau ResetSim (xe đã xóa, SimTime = 0).</summary>
        public event Action OnReset;

        System.Random rng;
        readonly float[] nextSpawn = new float[4];
        readonly int[] pending = new int[4], approachCount = new int[4];
        readonly bool[] spawnFailed = new bool[4];
        float[] accBuf = new float[64];
        struct PlannedMove
        {
            public float s, lateral, ratio, lateralVel, speed;
            public VehicleCollision.Motion body;
            public bool blocked;
        }
        PlannedMove[] moves = new PlannedMove[64];
        float[] reachBuf = new float[64], standReach = new float[64];
        public int SafetyStops { get; private set; }
        Transform container;
        static readonly Approach[] AllApproaches = { Approach.N, Approach.S, Approach.E, Approach.W };

        void Awake()
        {
            if (!lanes) lanes = FindFirstObjectByType<LaneManager>();
            if (!controller) controller = FindFirstObjectByType<TrafficLightController>();
            container = new GameObject("Vehicles").transform;
            ResetSim(seed);
        }

        void Update()
        {
            if (autoTick) Tick(Time.deltaTime);
        }

        // ---------- API ----------

        public void ResetSim(int newSeed)
        {
            seed = newSeed;
            foreach (var v in Vehicles) if (v) Destroy(v.gameObject);
            Vehicles.Clear();
            rng = new System.Random(seed);
            UnityEngine.Random.InitState(seed);
            SimTime = 0f;
            TotalSpawned = 0;
            SafetyStops = 0;
            ClearRecovery();
            foreach (var a in AllApproaches) { pending[(int)a] = 0; nextSpawn[(int)a] = NextInterval(a); }
            OnReset?.Invoke();
        }

        public void SetSpawnRate(Approach a, float rate)
        {
            spawnRate.Set(a, rate);
            nextSpawn[(int)a] = Mathf.Min(nextSpawn[(int)a], NextInterval(a));
        }

        public void Tick(float dt)
        {
            while (dt > 1e-6f)
            {
                float h = Mathf.Min(dt, Mathf.Max(0.001f, maxSubstep));
                Step(h);
                dt -= h;
            }
        }

        // ---------- mô phỏng ----------

        void Step(float h)
        {
            SimTime += h;
            Spawn(h);

            int n = Vehicles.Count;
            BuildLeaderGrid();
            UpdateTurnQueueBypasses();
            UpdateRecovery();
            UpdateJunctionPassage();
            if (accBuf.Length < n) accBuf = new float[n * 2];
            for (int i = 0; i < n; i++) accBuf[i] = ComputeAccel(Vehicles[i]);

            if (moves.Length < n) moves = new PlannedMove[n * 2];
            // Build every proposal against the same cached positions and speeds.
            for (int i = 0; i < n; i++)
            {
                var veh = Vehicles[i];
                float a = accBuf[i];
                veh.accel = a;
                float v0 = veh.v;
                float v1 = Mathf.Max(0f, v0 + a * h);
                // nếu dừng giữa bước thì chỉ đi tới lúc v = 0
                float ds = v1 > 0f ? (v0 + v1) * 0.5f * h : (a < 0f ? v0 * v0 / (-2f * a) : 0f);
                // đang giảm tốc tới gần dừng thì dừng hẳn (IDM tiệm cận → xe bò mãi)
                if (a <= 0f && v1 < stopSpeed) { v1 = 0f; ds = Mathf.Min(ds, v0 * h); }
                // đang đứng yên mà phía trước chưa đủ trống thì đứng hẳn, không nhích
                if (v0 < 0.05f && a > 0f && veh.freeSpace < startGap) { a = 0f; v1 = 0f; ds = 0f; veh.accel = 0f; }
                ds = Mathf.Min(Mathf.Max(0f, ds), Mathf.Max(0f, veh.freeSpace));
                float oldS = veh.s, oldLat = veh.lateral, oldRatio = veh.lateralRatio;
                veh.s += ds;
                if (veh.type.lateralRoaming) UpdateLateral(veh, ds);
                var body = new VehicleCollision.Motion(veh.pos, veh.fwd, veh.rgt,
                    veh.Length + collisionClearance, veh.Width + collisionClearance);
                veh.EvaluatePose(veh.s, veh.lateral, veh.lateralRatio, out var end, out var endForward, out _);
                veh.EvaluatePose((oldS + veh.s) * 0.5f, (oldLat + veh.lateral) * 0.5f,
                    (oldRatio + veh.lateralRatio) * 0.5f, out var middle, out var middleForward, out _);
                body.SetEnd(end, endForward, middle, middleForward);
                body.Track(veh, oldS, oldLat, oldRatio, veh.s, veh.lateral, veh.lateralRatio);
                moves[i] = new PlannedMove { s = veh.s, lateral = veh.lateral, ratio = veh.lateralRatio,
                    lateralVel = veh.lateralVel, speed = ds <= 0f ? 0f : v1, body = body };
                veh.s = oldS;
                veh.lateral = oldLat;
                veh.lateralRatio = oldRatio;
            }

            PlanRecoveryMoves(n, h);
            ResolveMoves(n);
            for (int i = n - 1; i >= 0; i--)
            {
                var veh = Vehicles[i];
                var move = moves[i];
                float previousS = veh.s;
                if (move.blocked)
                {
                    if (!veh.passedStopLine) veh.leftCommitted = false;
                    SafetyStops++;
                    veh.accel = -veh.v / h;
                    veh.v = 0f;
                    veh.lateralVel = 0f;
                    veh.lateralTarget = veh.lateral;
                }
                else
                {
                    veh.s = move.s;
                    veh.lateral = move.lateral;
                    veh.lateralRatio = move.ratio;
                    veh.lateralVel = move.lateralVel;
                    veh.v = move.speed;
                }
                veh.reversing = veh.s < previousS - 1e-6f;
                if (recoveryWinner && (veh == recoveryWinner || veh.reversing) &&
                    Mathf.Abs(veh.s - previousS) > 1e-6f) recoveryLastProgress = SimTime;
                veh.stuckTime = veh.passedStopLine && veh.s - veh.Length * 0.5f < veh.route.junctionEndS &&
                    Mathf.Abs(veh.s - previousS) < 0.02f * h ? veh.stuckTime + h : 0f;

                if (!veh.passedStopLine && veh.FrontS > veh.route.stopS)
                {
                    veh.passedStopLine = true;
                    if (veh.route.turn == TurnType.Left) veh.leftCommitted = true;
                    veh.stopLineTime = SimTime;
                    veh.lightAtStopLine = controller ? controller.GetLight(veh.route.from) : LightState.Green;
                    veh.ranRed = veh.lightAtStopLine == LightState.Red && !veh.committed && !veh.rightOnRed;
                    veh.committed = false;
                    OnVehicleCrossedStopLine?.Invoke(veh);
                }
                if (veh.IsWaiting) veh.waitTime += h;
                veh.yieldTime = veh.yielding ? veh.yieldTime + h : 0f;

                if (veh.Finished)
                {
                    OnVehicleExited?.Invoke(veh);
                    Destroy(veh.gameObject);
                    Vehicles.RemoveAt(i);
                    continue;
                }
                veh.ApplyTransform();
            }
            leaderGridValid = false;
        }

        // Reserve old footprints first: a rejected move must remain safe even if another vehicle
        // brakes in this same step. Then arbitrate intersecting proposed sweeps by traffic priority.
        // This also catches side impacts, long vehicle tails, and crossings between step endpoints.
        void ResolveMoves(int count)
        {
            // Lọc trước bằng đúng phép thử khoảng cách đầu tiên của EnvelopeIntersects (kết quả không đổi):
            // 300 xe là 90k cặp, chép struct Motion cho mỗi cặp từng tốn ~6 ms mỗi bước.
            if (reachBuf.Length < count) { reachBuf = new float[count * 2]; standReach = new float[count * 2]; }
            for (int i = 0; i < count; i++)
            {
                ref var b = ref moves[i].body;
                standReach[i] = b.halfLength + b.halfWidth;
                reachBuf[i] = standReach[i] + b.padding + b.delta.magnitude;
            }
            for (int i = 0; i < count; i++)
            {
                var move = moves[i];
                if (move.blocked) continue;
                if (move.s == Vehicles[i].s && move.lateral == Vehicles[i].lateral && move.ratio == Vehicles[i].lateralRatio) continue;
                for (int j = 0; j < count; j++)
                {
                    if (i == j) continue;
                    float reach = reachBuf[i] + standReach[j];
                    if ((moves[j].body.position - move.body.position).sqrMagnitude > reach * reach) continue;
                    if (!VehicleCollision.Intersects(move.body, moves[j].body.Stationary())) continue;
                    moves[i].blocked = true;
                    break;
                }
            }
            for (int i = 0; i < count; i++)
            {
                if (moves[i].blocked) continue;
                for (int j = i + 1; j < count; j++)
                {
                    if (moves[j].blocked) continue;
                    float reach = reachBuf[i] + reachBuf[j];
                    if ((moves[j].body.position - moves[i].body.position).sqrMagnitude > reach * reach) continue;
                    if (!VehicleCollision.Intersects(moves[i].body, moves[j].body)) continue;
                    int loser = HasPriority(Vehicles[i], Vehicles[j]) ? j : i;
                    moves[loser].blocked = true;
                    if (loser == i) break;
                }
            }
        }

        float NextInterval(Approach a)
        {
            float rate = spawnRate.Get(a);
            if (rate <= 1e-6f) return float.PositiveInfinity;
            return -Mathf.Log(1f - (float)rng.NextDouble()) / rate;   // phân phối mũ → Poisson
        }

        void Spawn(float h)
        {
            foreach (var a in AllApproaches)
            {
                int k = (int)a;
                nextSpawn[k] -= h;
                while (nextSpawn[k] <= 0f)
                {
                    pending[k] = Mathf.Min(pending[k] + 1, 50);
                    nextSpawn[k] += NextInterval(a);
                }
            }
            // Xe chờ sinh (đầu làn kẹt hoặc đã đủ maxVehicles) được thử lại mỗi bước. Chỗ trống
            // dành cho hướng đang có ít xe nhất, nếu không thì khi chạm maxVehicles hướng N luôn được sinh trước.
            for (int k = 0; k < 4; k++) { approachCount[k] = 0; spawnFailed[k] = false; }
            foreach (var v in Vehicles) approachCount[(int)v.From]++;
            while (Vehicles.Count < maxVehicles)
            {
                int best = -1;
                for (int k = 0; k < 4; k++)
                    if (pending[k] > 0 && !spawnFailed[k] && (best < 0 || approachCount[k] < approachCount[best])) best = k;
                if (best < 0) break;
                if (TrySpawn((Approach)best)) { pending[best]--; approachCount[best]++; }
                else spawnFailed[best] = true;
            }
        }

        bool TrySpawn(Approach a)
        {
            double u = rng.NextDouble();
            var turn = u < leftTurnRatio ? TurnType.Left : u < leftTurnRatio + rightTurnRatio ? TurnType.Right : TurnType.Straight;
            var routes = lanes.GetRoutes(a, turn);
            if (routes == null || routes.Count == 0) return false;
            var type = PickType();

            // chọn làn trống, ưu tiên ngẫu nhiên
            int start = rng.Next(routes.Count);
            for (int t = 0; t < routes.Count; t++)
            {
                var route = routes[(start + t) % routes.Count];
                float startS = type.length * 0.5f;
                float lat = 0f, leaderV = 0f;
                bool clear = false;
                if (type.lateralRoaming)
                {
                    // xe máy: thử vài vị trí ngang ngẫu nhiên trên cả phần đường chiều vào
                    ApproachRange(route, type.width, out float lo, out float hi);
                    for (int k = 0; k < 4 && !clear; k++)
                    {
                        lat = Mathf.Lerp(lo, hi, (float)rng.NextDouble());
                        clear = LaneClear(route, startS, type, lat, out leaderV);
                    }
                }
                else clear = LaneClear(route, startS, type, 0f, out leaderV);
                if (!clear) continue;

                var go = VehicleFactory.Build(type, type.colors != null && type.colors.Length > 0 ? type.colors[rng.Next(type.colors.Length)] : Color.gray,
                    materials, container, rng);
                var veh = go.AddComponent<Vehicle>();
                veh.id = TotalSpawned + 1;
                go.name = $"{type.name}_{veh.id}_{a}{turn.ToString()[0]}";
                veh.type = type;
                veh.route = route;
                veh.s = startS;
                veh.lateral = veh.lateralTarget = lat;
                veh.nextWanderTime = SimTime + (float)rng.NextDouble() * wanderInterval;
                veh.speedFactor = Mathf.Lerp(type.speedFactorMin, type.speedFactorMax, (float)rng.NextDouble());
                veh.reactionTime = Mathf.Lerp(startReaction.x, startReaction.y, (float)rng.NextDouble());
                veh.v = Mathf.Min(type.desiredSpeed * veh.speedFactor * 0.8f, leaderV);
                veh.spawnTime = SimTime;
                veh.ApplyTransform();
                veh.MeasureBody();
                // Prefab mirrors and a neighbour steering out of its lane can
                // exceed the type dimensions used by the cheap spawn precheck.
                // Reject the spawn before publishing it or overlapping bodies.
                var spawnBody = new VehicleCollision.Motion(veh.pos, veh.fwd, veh.rgt,
                    veh.Length + Mathf.Max(0.1f, collisionClearance),
                    veh.Width + Mathf.Max(0.1f, collisionClearance));
                foreach (var other in Vehicles)
                {
                    var occupied = new VehicleCollision.Motion(other.pos, other.fwd, other.rgt,
                        other.Length + collisionClearance, other.Width + collisionClearance);
                    if (VehicleCollision.Intersects(spawnBody, occupied)) { clear = false; break; }
                }
                if (!clear) { go.SetActive(false); Destroy(go); continue; }
                TotalSpawned++;
                Vehicles.Add(veh);
                OnVehicleSpawned?.Invoke(veh);
                veh.MeasureBody();
                return true;
            }
            return false;
        }

        IntersectionConfig config => lanes.config;
        float MinGap(VehicleType t) => t.minGap >= 0f ? t.minGap : minGap;
        float Headway(VehicleType t) => t.timeHeadway >= 0f ? t.timeHeadway : timeHeadway;

        // Khoảng cách từ tim đường sang phải (m) của một điểm trên nhánh vào của hướng a
        static float RightDist(Approach a, Vector3 p)
        {
            var d = LaneManager.Dir(a);
            return -(p.x * d.z - p.z * d.x);   // -Dot(p, Side(d)), Side(d) = (d.z, 0, -d.x)
        }

        // Đầu làn đủ chỗ cho xe mới (đặt lệch ngang lat)? Trả về vận tốc xe gần nhất phía trước để xe mới không lao vào.
        bool LaneClear(Route route, float startS, VehicleType type, float lat, out float leaderV)
        {
            leaderV = float.PositiveInfinity;
            float myRd = (route.inLane + 0.5f) * config.laneWidth + lat;
            foreach (var o in Vehicles)
            {
                if (o.route.from != route.from || o.passedStopLine) continue;
                if (Mathf.Abs(RightDist(route.from, o.pos) - myRd) > (type.width + o.Width) * 0.5f + 0.3f) continue;
                float gap = (o.s - o.Length * 0.5f) - (startS + type.length * 0.5f);
                if (gap < MinGap(type) + 1f) return false;
                if (gap < 30f) leaderV = Mathf.Min(leaderV, o.v + gap * 0.3f);
            }
            return true;
        }

        VehicleType PickType()
        {
            float total = 0f;
            foreach (var t in vehicleTypes) total += t.weight;
            double r = rng.NextDouble() * total;
            foreach (var t in vehicleTypes) { r -= t.weight; if (r <= 0) return t; }
            return vehicleTypes[vehicleTypes.Count - 1];
        }

        float ComputeAccel(Vehicle me)
        {
            var t = me.type;
            var route = me.route;
            float v = me.v;

            // tốc độ mong muốn, giảm dần trước khi vào cua
            float v0 = t.desiredSpeed * me.speedFactor;
            float lim = route.turnSpeedLimit;
            if (me.s < route.junctionEndS)
            {
                float distToJ = Mathf.Max(0f, route.junctionStartS - me.FrontS);
                v0 = Mathf.Min(v0, Mathf.Sqrt(lim * lim + 2f * t.comfortDecel * distToJ));
            }
            v0 = Mathf.Max(v0, 0.5f);

            float acc = t.maxAccel * (1f - Mathf.Pow(v / v0, 4f));

            // xe phía trước
            me.leaderGap = float.PositiveInfinity;
            me.leaderId = 0;
            float free = float.PositiveInfinity;
            if (FindLeader(me, 0f, lookAhead, out float gap, out float leaderV))
            {
                me.leaderGap = gap;
                free = gap - MinGap(t);
                acc = Mathf.Min(acc, Idm(me, gap, leaderV, v0));
            }

            float collisionGap = CrossingObstacleGap(me);
            if (collisionGap < float.PositiveInfinity)
            {
                float space = Mathf.Max(0f, collisionGap - junctionHardMargin);
                free = Mathf.Min(free, space);
                float brakingDistance = v * v / (2f * Mathf.Max(0.1f, t.comfortDecel));
                if (space <= startGap || brakingDistance >= space)
                    acc = Mathf.Min(acc, -v * v / (2f * Mathf.Max(space, 0.01f)));
            }

            // vạch dừng
            me.yielding = false;
            if (!float.IsPositiveInfinity(me.junctionWaitS))
            {
                float space = Mathf.Max(0f, me.junctionWaitS - me.s);
                free = Mathf.Min(free, space);
                me.yielding = true;
                float brakingDistance = v * v / (2f * Mathf.Max(0.1f, t.comfortDecel));
                if (space <= startGap || brakingDistance >= space)
                    acc = Mathf.Min(acc, -v * v / (2f * Mathf.Max(space, 0.01f)));
            }
            if (!me.passedStopLine)
            {
                float dist = route.stopS - me.FrontS;
                if (MustStop(me, dist))
                {
                    acc = Mathf.Min(acc, Idm(me, Mathf.Max(dist, 0.05f), 0f, v0));
                    free = Mathf.Min(free, dist);
                }
            }

            // Turning direction never introduces an extra stop during green.
            if (me.passedStopLine && route.turn == TurnType.Left) me.leftCommitted = true;
            me.freeSpace = free;
            return Mathf.Clamp(acc, -maxDecel, t.maxAccel);
        }

        float Idm(Vehicle me, float gap, float leaderV, float v0)
        {
            var t = me.type;
            float v = me.v;
            float sStar = MinGap(t) + Mathf.Max(0f, v * Headway(t) + v * (v - leaderV) / (2f * Mathf.Sqrt(t.maxAccel * t.comfortDecel)));
            gap = Mathf.Max(gap, 0.05f);
            return t.maxAccel * (1f - Mathf.Pow(v / v0, 4f) - (sStar / gap) * (sStar / gap));
        }

        float PreviewDistance(Vehicle vehicle, float time)
        {
            if (recoveryWinner && recoveryHeld.Contains(vehicle.id)) return 0f;
            // A blocked stationary queue is not about to accelerate through the
            // crossing. Predicting that motion creates obstacles in empty space.
            if (vehicle.v < 0.1f && vehicle.freeSpace < startGap) return 0f;
            float limit = vehicle.type.desiredSpeed * vehicle.speedFactor;
            if (vehicle.s < vehicle.route.junctionEndS) limit = Mathf.Min(limit, vehicle.route.turnSpeedLimit);
            float distance = Mathf.Min(vehicle.v * time + 0.5f * vehicle.type.maxAccel * time * time,
                Mathf.Max(vehicle.v, limit) * time);
            distance = Mathf.Min(distance, Mathf.Max(0f, vehicle.junctionWaitS - vehicle.s));
            if (!vehicle.passedStopLine && !vehicle.committed && !vehicle.rightOnRed && controller && controller.GetLight(vehicle.From) != LightState.Green)
                distance = Mathf.Min(distance, Mathf.Max(0f, vehicle.route.stopS - vehicle.FrontS));
            return distance;
        }

        VehicleCollision.Motion PreviewBody(Vehicle vehicle, float distance)
        {
            var body = new VehicleCollision.Motion(vehicle.pos, vehicle.fwd, vehicle.rgt,
                vehicle.Length + collisionClearance, vehicle.Width + collisionClearance);
            vehicle.EvaluatePose(vehicle.s + distance, vehicle.lateral, vehicle.lateralRatio, out var end, out var ef, out _);
            vehicle.EvaluatePose(vehicle.s + distance * 0.5f, vehicle.lateral, vehicle.lateralRatio, out var mid, out var mf, out _);
            body.SetEnd(end, ef, mid, mf);
            body.Track(vehicle, vehicle.s, vehicle.lateral, vehicle.lateralRatio,
                vehicle.s + distance, vehicle.lateral, vehicle.lateralRatio);
            return body;
        }

        float CrossingObstacleGap(Vehicle me)
        {
            float best = float.PositiveInfinity;
            float distance = Mathf.Max(startGap + junctionHardMargin + 0.25f,
                PreviewDistance(me, collisionLookAheadTime));
            // Ngoài lòng ngã tư mọi xe xung quanh đều cùng chiều (FindLeader lo) hoặc ngược chiều ở làn
            // bên kia, nên bỏ qua: hàng chờ dài (hàng trăm xe) từng làm phần này tốn ~8 ms mỗi bước.
            if (me.FrontS + distance + 5f < me.route.junctionStartS ||
                me.s - me.Length * 0.5f > me.route.junctionEndS + 5f) return best;
            var mine = PreviewBody(me, distance);
            foreach (var other in Vehicles)
            {
                if (other == me || Vector3.Dot(me.fwd, other.fwd) > 0.85f) continue;
                float otherDistance = PreviewDistance(other, collisionLookAheadTime);
                float reach = distance + otherDistance + me.Length + other.Length;
                if ((other.pos - me.pos).sqrMagnitude > reach * reach) continue;
                // Physical obstacles constrain every vehicle, regardless of priority.
                var obstacle = PreviewBody(other, 0f);
                if (VehicleCollision.Intersects(mine, obstacle))
                {
                    float lo = 0f, hi = 1f;
                    for (int i = 0; i < 8; i++)
                    {
                        float mid = (lo + hi) * 0.5f;
                        if (VehicleCollision.Intersects(mine.Slice(0f, mid), obstacle)) hi = mid;
                        else lo = mid;
                    }
                    best = Mathf.Min(best, distance * lo);
                }
                if (HasPriority(me, other) ||
                    (me == recoveryWinner && recoveryHeld.Contains(other.id))) continue;
                // Predict only short-term swept collisions. PreviewDistance respects
                // the other vehicle's actual holding point, so a stopped queue cannot
                // falsely appear to accelerate across the path of a vehicle on green.
                var theirs = PreviewBody(other, otherDistance);
                if (!VehicleCollision.Intersects(mine, theirs)) continue;
                float enterLo = 0f, enterHi = 1f;
                for (int i = 0; i < 8; i++)
                {
                    float mid = (enterLo + enterHi) * 0.5f;
                    if (VehicleCollision.Intersects(mine.Slice(0f, mid), theirs.Slice(0f, mid))) enterHi = mid;
                    else enterLo = mid;
                }
                best = Mathf.Min(best, distance * enterLo);
            }
            return best;
        }

        bool MustStop(Vehicle me, float dist)
        {
            var light = controller ? controller.GetLight(me.route.from) : LightState.Green;
            me.rightOnRed = false;
            bool go;
            switch (light)
            {
                case LightState.Green:
                    return false; // Green means go immediately, for straight, left and right.
                case LightState.Yellow:
                    if (!me.committed)
                    {
                        // strict: chỉ đi tiếp khi phanh hết cỡ cũng không dừng kịp trước vạch;
                        // không strict: vùng lưỡng nan (không phanh êm kịp thì đi tiếp)
                        float decel = strictGreen ? maxDecel * 0.9f : me.type.comfortDecel * 1.5f;
                        float brake = me.v * me.v / (2f * decel);
                        if (dist < brake && me.freeSpace > dist + me.Length) me.committed = true;
                    }
                    go = me.committed; break;
                default:
                    go = me.committed; break;   // đã quyết định đi khi vàng thì đi hết
            }
            if (!go && RightOnRedClear(me, dist)) { me.rightOnRed = true; go = true; }
            return !go;
        }

        // Rẽ phải bám mép đường chỉ nhập vào nhánh ra, nên chỉ xung đột với xe khác hướng cùng đi vào nhánh đó
        // (đi thẳng từ bên trái, rẽ trái từ phía đối diện). Xe phải gần như dừng ở vạch rồi mới được đi.
        bool RightOnRedClear(Vehicle me, float dist)
        {
            if (!rightOnRed || me.route.turn != TurnType.Right) return false;
            bool wasGoing = me.rightOnRedPrev;
            me.rightOnRedPrev = false;
            if (!wasGoing && (dist > 1.5f || me.v > 1.5f)) return false;
            foreach (var o in Vehicles)
            {
                if (o == me || o.From == me.From || o.route.to != me.route.to) continue;
                if (o.s - o.Length * 0.5f > o.route.junctionEndS) continue;   // đã ra khỏi ngã tư
                if (o.passedStopLine) return false;
                bool moving = o.committed || o.rightOnRed || !controller || controller.GetLight(o.From) == LightState.Green;
                if (!moving) continue;
                float eta = Mathf.Max(0f, o.route.stopS - o.FrontS) / Mathf.Max(o.v, 1f);
                if (eta < rightOnRedGap) return false;
            }
            me.rightOnRedPrev = true;
            return true;
        }

        // Thứ tự ưu tiên khi hai xe chắn nhau: đã qua vạch > chưa qua; qua vạch trước > qua sau; bằng nhau thì xe sinh trước.
        bool HasPriority(Vehicle a, Vehicle b)
        {
            if (recoveryWinner)
            {
                if (a == recoveryWinner && recoveryHeld.Contains(b.id)) return true;
                if (b == recoveryWinner && recoveryHeld.Contains(a.id)) return false;
            }
            return a.passedStopLine != b.passedStopLine ? a.passedStopLine : EnteredBefore(a, b);
        }

        static bool EnteredBefore(Vehicle a, Vehicle b) =>
            a.stopLineTime < b.stopLineTime || (a.stopLineTime == b.stopLineTime && a.id < b.id);

        // Same-direction following only. Crossing traffic is checked against actual swept bodies.
        // Khoảng hở ngang để coi xe kia là "chắn phía trước". Phải nhỏ hơn sideClearance, nếu không xe lượn sát hông
        // sẽ bị xe bên cạnh coi là chướng ngại chồng lấn (gap âm) và cả hai đứng chết.
        const float LeaderLateralMargin = 0.3f;

        // Lưới vị trí xe, dựng một lần mỗi bước (pos chỉ đổi ở ApplyTransform cuối bước). FindLeader chỉ
        // duyệt các ô phủ dải phía trước thay vì mọi xe: 300 xe từng làm mỗi bước tốn ~50 ms.
        const float LeaderCellSize = 8f;
        readonly Dictionary<long, List<Vehicle>> leaderGrid = new Dictionary<long, List<Vehicle>>();
        readonly List<Vehicle> leaderCandidates = new List<Vehicle>();
        bool leaderGridValid;
        float[] leaderAlong = new float[64];
        Vehicle[] leaderSorted = new Vehicle[64];
        float leaderMaxHalfDiag;

        void BuildLeaderGrid()
        {
            foreach (var bucket in leaderGrid.Values) bucket.Clear();
            leaderMaxHalfDiag = 0f;
            foreach (var v in Vehicles)
            {
                long cell = PassageCell(Mathf.FloorToInt(v.pos.x / LeaderCellSize), Mathf.FloorToInt(v.pos.z / LeaderCellSize));
                if (!leaderGrid.TryGetValue(cell, out var bucket)) leaderGrid[cell] = bucket = new List<Vehicle>();
                bucket.Add(v);
                leaderMaxHalfDiag = Mathf.Max(leaderMaxHalfDiag, 0.5f * Mathf.Sqrt(v.Length * v.Length + v.Width * v.Width));
            }
            leaderGridValid = true;
        }

        // Xe có thể nằm trong dải [p, p + f*range], rộng đủ cho mọi điều kiện ngang của FindLeader.
        List<Vehicle> LeaderCandidates(Vector3 p, Vector3 f, float range, float halfWidth)
        {
            if (!leaderGridValid) return Vehicles;
            leaderCandidates.Clear();
            float pad = halfWidth + leaderMaxHalfDiag + LeaderLateralMargin + 0.1f;
            Vector3 end = p + f * range;
            int loX = Mathf.FloorToInt((Mathf.Min(p.x, end.x) - pad) / LeaderCellSize);
            int hiX = Mathf.FloorToInt((Mathf.Max(p.x, end.x) + pad) / LeaderCellSize);
            int loZ = Mathf.FloorToInt((Mathf.Min(p.z, end.z) - pad) / LeaderCellSize);
            int hiZ = Mathf.FloorToInt((Mathf.Max(p.z, end.z) + pad) / LeaderCellSize);
            for (int x = loX; x <= hiX; x++)
            for (int z = loZ; z <= hiZ; z++)
                if (leaderGrid.TryGetValue(PassageCell(x, z), out var bucket)) leaderCandidates.AddRange(bucket);
            return leaderCandidates;
        }

        // shift: thử dời xe sang ngang (m) để tìm khe trống khi luồn lách.
        bool FindLeader(Vehicle me, float shift, float range, out float gap, out float leaderV)
        {
            gap = float.PositiveInfinity; leaderV = 0f;
            Vector3 f = me.fwd, r = me.rgt, p = me.pos + r * shift;
            float reach = range + me.Length + 12f;
            var candidates = LeaderCandidates(p, f, range, me.Width * 0.5f);
            int count = 0;
            if (leaderAlong.Length < candidates.Count)
            {
                leaderAlong = new float[candidates.Count * 2];
                leaderSorted = new Vehicle[candidates.Count * 2];
            }
            for (int i = 0; i < candidates.Count; i++)
            {
                var o = candidates[i];
                if (o == me) continue;
                if (Vector3.Dot(me.fwd, o.fwd) < 0.85f) continue;
                var rel = o.pos - p;
                if (rel.sqrMagnitude > reach * reach) continue;
                float along = Vector3.Dot(rel, f);
                if (along <= 0f || along > range) continue;
                // Khóa sắp xếp: cận dưới của mép sau xe kia (nửa đường chéo ≥ mọi nửa kích thước chiếu).
                leaderAlong[count] = along - 0.5f * Mathf.Sqrt(o.Length * o.Length + o.Width * o.Width);
                leaderSorted[count++] = o;
            }
            // Gần trước, xa sau: khi xe xa hơn không thể có gap nhỏ hơn gap đã tìm thì dừng.
            // Hàng chờ dài có ~30 xe phía trước mỗi xe, phần lớn từng phải qua ForwardPathBlocked.
            System.Array.Sort(leaderAlong, leaderSorted, 0, count);
            for (int i = 0; i < count; i++)
            {
                var o = leaderSorted[i];
                if (leaderAlong[i] - me.Length * 0.5f >= gap) break;
                var rel = o.pos - p;
                float along = Vector3.Dot(rel, f);
                // Hai xe cùng thấy nhau phía trước (cắt hướng / chen ngang): xe ưu tiên hơn đi, xe kia nhường (tránh chờ vòng tròn)
                bool hasPriority = shift == 0f && HasPriority(me, o);
                // nửa kích thước của xe kia chiếu lên trục dọc / ngang của mình (xe cắt ngang thì dùng chiều dài)
                var of = o.fwd; var orr = o.rgt;
                float oHalfLat = Mathf.Abs(Vector3.Dot(of, r)) * o.Length * 0.5f + Mathf.Abs(Vector3.Dot(orr, r)) * o.Width * 0.5f;
                float oHalfAlong = Mathf.Abs(Vector3.Dot(of, f)) * o.Length * 0.5f + Mathf.Abs(Vector3.Dot(orr, f)) * o.Width * 0.5f;
                float lat = Mathf.Abs(Vector3.Dot(rel, r));
                if (lat > me.Width * 0.5f + oHalfLat + LeaderLateralMargin) continue;
                float g = along - me.Length * 0.5f - oHalfAlong;
                // During an accepted lane change the curved corridor, rather
                // than a straight projection of the current heading, determines
                // whether the waiting turner is still a leader.
                // Projecting a tilted neighbour onto our axes can produce a negative gap
                // even with clear space between the bodies. Only follow an adjacent car
                // if our actual route would hit it; otherwise let both lanes keep moving.
                bool checkPath = me.s < me.laneChangeEndS || o.route.turn != me.route.turn ||
                    (g < MinGap(me.type) && Vector3.Dot(f, o.fwd) > 0.85f);
                if (checkPath && !ForwardPathBlocked(me, o, shift, Mathf.Min(range, along + o.Length))) continue;
                // có quyền đi trước: chỉ bỏ qua xe kia khi nó cũng thấy mình ở phía trước VÀ còn kịp phanh (nó sẽ nhường).
                // Nó không thấy mình (đang lao ngang tới, hoặc đã đứng chắn trên đường mình) hay không kịp dừng thì mình phải tự phanh.
                if (hasPriority && SeesAhead(o, me, out float oGap) && (o.v < 0.5f || o.v * o.v / (2f * maxDecel * 0.7f) < oGap - 0.3f)) continue;
                if (g < gap)
                {
                    gap = g;
                    leaderV = Mathf.Max(0f, o.v * Vector3.Dot(o.fwd, f));
                    if (shift == 0f) me.leaderId = o.id;
                }
            }
            return gap < float.PositiveInfinity;
        }

        // Xe a có thấy xe b nằm trong dải đường phía trước của a không (cùng tiêu chí với FindLeader); gap = khoảng trống a → b.
        bool SeesAhead(Vehicle a, Vehicle b, out float gap)
        {
            gap = float.PositiveInfinity;
            var rel = b.pos - a.pos;
            float along = Vector3.Dot(rel, a.fwd);
            if (along <= 0f || along > lookAhead) return false;
            float bHalfLat = Mathf.Abs(Vector3.Dot(b.fwd, a.rgt)) * b.Length * 0.5f + Mathf.Abs(Vector3.Dot(b.rgt, a.rgt)) * b.Width * 0.5f;
            if (Mathf.Abs(Vector3.Dot(rel, a.rgt)) > a.Width * 0.5f + bHalfLat + LeaderLateralMargin) return false;
            float bHalfAlong = Mathf.Abs(Vector3.Dot(b.fwd, a.fwd)) * b.Length * 0.5f + Mathf.Abs(Vector3.Dot(b.rgt, a.fwd)) * b.Width * 0.5f;
            gap = along - a.Length * 0.5f - bHalfAlong;
            if (gap < MinGap(a.type) && Vector3.Dot(a.fwd, b.fwd) > 0.85f &&
                !ForwardPathBlocked(a, b, 0f)) return false;
            return true;
        }

        bool ForwardPathBlocked(Vehicle me, Vehicle other, float shift, float previewDistance = -1f)
        {
            float distance = previewDistance >= 0f ? previewDistance : Mathf.Max(me.Length, MinGap(me.type));
            float offset = me.lateral + shift;
            me.EvaluatePose(me.s, offset, me.lateralRatio, out var p, out var f, out var r);
            me.EvaluatePose(me.s + distance, offset, me.lateralRatio, out var end, out var ef, out _);
            me.EvaluatePose(me.s + distance * 0.5f, offset, me.lateralRatio, out var mid, out var mf, out _);
            var sweep = new VehicleCollision.Motion(p, f, r, me.Length + collisionClearance, me.Width + collisionClearance);
            sweep.SetEnd(end, ef, mid, mf);
            sweep.Track(me, me.s, offset, me.lateralRatio, me.s + distance, offset, me.lateralRatio);
            return VehicleCollision.Intersects(sweep, new VehicleCollision.Motion(other.pos, other.fwd, other.rgt,
                other.Length + collisionClearance, other.Width + collisionClearance));
        }

        // ---------- lượn ngang (xe máy) ----------

        // Khoảng lệch ngang hợp lệ so với tim làn index `lane` của phần đường có `n` làn: thân xe nằm giữa tim đường và mép vỉa.
        void LateralRange(Route route, float width, int lane, int n, out float lo, out float hi)
        {
            float w = config.laneWidth, m = edgeMargin + width * 0.5f, c = (lane + 0.5f) * w;
            lo = m - c;
            hi = n * w - m - c;
        }

        // Before the stop line, lateral roaming stays in the incoming lane of the chosen route.
        void ApproachRange(Route r, float width, out float lo, out float hi)
        {
            int n = config.lanesIn;
            LateralRange(r, width, r.inLane, n, out lo, out hi);
            float total = n * config.laneWidth, c = (r.inLane + 0.5f) * config.laneWidth;
            if (r.turn == TurnType.Left) hi = Mathf.Max(lo, Mathf.Min(hi, turnSideFraction * total - width * 0.5f - c));
            else if (r.turn == TurnType.Right) lo = Mathf.Min(hi, Mathf.Max(lo, (1f - turnSideFraction) * total + width * 0.5f - c));
            // The selected route must match the lane occupied by the vehicle. Letting a
            // bike roam over both incoming lanes makes it cut across another movement
            // when the routes diverge, forcing emergency stops after the stop line.
            float laneRoom = Mathf.Max(0f, (config.laneWidth - width) * 0.5f - edgeMargin);
            lo = Mathf.Max(lo, -laneRoom);
            hi = Mathf.Min(hi, laneRoom);
        }

        void LateralRangeAt(Vehicle me, out float lo, out float hi)
        {
            var r = me.route;
            if (!me.passedStopLine) { ApproachRange(r, me.Width, out lo, out hi); return; }
            LateralRange(r, me.Width, r.outLane, config.lanesOut, out float outLo, out float outHi);
            if (me.s > r.junctionEndS) { lo = outLo; hi = outHi; return; }
            // trong ngã tư: phần chung của làn vào và làn ra; khi rẽ chỉ lệch ít quanh quỹ đạo để không cắt bó vỉa
            LateralRange(r, me.Width, r.inLane, config.lanesIn, out float inLo, out float inHi);
            lo = Mathf.Max(inLo, outLo); hi = Mathf.Min(inHi, outHi);
            if (r.turn != TurnType.Straight) { lo = Mathf.Max(lo, -turnLateralMax); hi = Mathf.Min(hi, turnLateralMax); }
        }

        // ds: quãng đường xe vừa tiến được trong bước này. Xe hai bánh chỉ dạt ngang được khi đang tiến về phía trước.
        void UpdateLateral(Vehicle me, float ds)
        {
            if (me.s < me.laneChangeEndS) return;
            // Keep the accepted corridor stable while crossing. New wandering targets
            // inside the junction can make otherwise compatible vehicles cut each other off.
            if (me.passedStopLine && me.s - me.Length * 0.5f <= me.route.junctionEndS)
            {
                me.lateralTarget = me.lateral;
                me.lateralVel = 0f;
                if (ds > 0f) me.lateralRatio = Mathf.MoveTowards(me.lateralRatio, 0f, steerRate * ds * 2f);
                return;
            }
            LateralRangeAt(me, out float lo, out float hi);
            bool holdLane = me.route.stopS - me.FrontS < preStopLook;
            if (holdLane) me.lateralTarget = Mathf.Clamp(me.lateral, lo, hi);

            // lượn ngẫu nhiên
            if (!holdLane && SimTime >= me.nextWanderTime)
            {
                me.lateralTarget = me.lateral + ((float)rng.NextDouble() * 2f - 1f) * wanderAmplitude;
                me.nextWanderTime = SimTime + wanderInterval * (0.4f + 1.2f * (float)rng.NextDouble());
            }

            // luồn lách: bị chặn ở gần thì tìm vị trí ngang có khoảng trống phía trước lớn nhất
            var leadVehicle = me.leaderId != 0 ? Vehicles.Find(v => v.id == me.leaderId) : null;
            bool turningQueueAhead = leadVehicle && leadVehicle.route.turn != me.route.turn;
            bool allowFiltering = (!holdLane || turningQueueAhead) && filtering &&
                (!me.passedStopLine || me.FrontS < me.route.junctionStartS) &&
                (me.leaderGap < 8f + me.v || turningQueueAhead) && me.v < 8f && SimTime >= me.nextFilterTime;
            if (allowFiltering)
            {
                me.nextFilterTime = SimTime + 0.3f;
                const float range = 25f;
                float best = me.leaderGap, bestLat = me.lateral;
                for (float c = lo; c <= hi + 1e-3f; c += 0.25f)
                {
                    FindLeader(me, c - me.lateral, range, out float g, out _);
                    g = Mathf.Min(g, range) - 0.25f * Mathf.Abs(c - me.lateral);
                    if (g > best + 1.2f) { best = g; bestLat = c; }
                }
                if (bestLat != me.lateral) me.lateralTarget = bestLat;
            }

            me.lateralTarget = Mathf.Clamp(me.lateralTarget, lo, hi);
            if (ds <= 0f)
            {
                if (turningQueueAhead && Mathf.Abs(me.lateralTarget - me.lateral) > 0.05f)
                {
                    float nudge = Mathf.Sign(me.lateralTarget - me.lateral) * steerRate * 0.1f;
                    if (!SideBlocked(me, Mathf.Sign(nudge)))
                        me.lateral = Mathf.MoveTowards(me.lateral, me.lateralTarget, Mathf.Abs(nudge));
                }
                me.lateralVel = 0f;
                return;
            }

            // lái về vị trí ngang mục tiêu (hoặc về lại khoảng hợp lệ khi vừa vào ngã tư) trong một quãng đường phía trước
            float err = me.lateral < lo ? lo - me.lateral : me.lateral > hi ? hi - me.lateral : me.lateralTarget - me.lateral;
            float maxRatio = Mathf.Tan(maxSteerAngle * Mathf.Deg2Rad);
            float look = Mathf.Max(2.5f * me.v, 4f);
            float want = Mathf.Clamp(err / look, -maxRatio, maxRatio);
            if (Mathf.Abs(want) > 1e-3f && SideBlocked(me, Mathf.Sign(want)))
            {
                want = 0f;
                if (me.lateral >= lo && me.lateral <= hi) me.lateralTarget = me.lateral;
            }
            me.lateralRatio = Mathf.MoveTowards(me.lateralRatio, want, steerRate * ds);
            float dl = me.lateralRatio * ds;
            if (Mathf.Abs(dl) > 1e-5f && SideBlocked(me, Mathf.Sign(dl))) dl = 0f;
            me.lateral += dl;
            me.lateralVel = me.v > 0f ? dl / Mathf.Max(ds / me.v, 1e-4f) : 0f;
        }

        // Có xe sát bên phía dir (+1 phải, -1 trái) đang chồng theo chiều dọc không?
        bool SideBlocked(Vehicle me, float dir)
        {
            Vector3 p = me.pos, f = me.fwd, r = me.rgt;
            // Chỉ duyệt dải ±30 m dọc thân xe, đủ rộng cho mọi xe có thể chạm điều kiện khe hở ngang bên dưới.
            float clearance = Mathf.Max(sideClearance, LeaderLateralMargin + 0.05f);
            foreach (var o in LeaderCandidates(p - f * 30f, f, 60f, me.Width * 0.5f + clearance))
            {
                if (o == me) continue;
                var rel = o.pos - p;
                if (rel.sqrMagnitude > 900f) continue;   // xa hơn 30 m thì không liên quan
                float lat = Vector3.Dot(rel, r) * dir;
                if (lat <= 0f) continue;
                var of = o.fwd; var orr = o.rgt;
                float oHalfLat = Mathf.Abs(Vector3.Dot(of, r)) * o.Length * 0.5f + Mathf.Abs(Vector3.Dot(orr, r)) * o.Width * 0.5f;
                float oHalfAlong = Mathf.Abs(Vector3.Dot(of, f)) * o.Length * 0.5f + Mathf.Abs(Vector3.Dot(orr, f)) * o.Width * 0.5f;
                float along = Vector3.Dot(rel, f);
                // không tạt ngang vào chỗ mà xe phía sau (nó) hoặc chính mình (xe phía trước) không kịp phanh
                float rv = along < 0f ? Mathf.Max(0f, o.v - me.v) : Mathf.Max(0f, me.v - o.v);
                var bt = along < 0f ? o.type : me.type;
                float margin = 0.4f + rv * rv / (2f * bt.comfortDecel) + rv * 0.3f + (along < 0f ? o.v : me.v) * 0.2f;
                if (Mathf.Abs(along) > me.Length * 0.5f + oHalfAlong + margin) continue;
                if (lat - me.Width * 0.5f - oHalfLat < clearance) return true;
            }
            return false;
        }
    }
}
