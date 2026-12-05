using System;
using System.Collections.Generic;
using TrafficSim.Vehicles;
using UnityEngine;

namespace TrafficSim.Traffic
{
    /// <summary>Ảnh chụp số liệu tại một thời điểm (dùng cho overlay và lệnh get_state của SimServer). Mảng đánh chỉ số theo Approach (N, S, E, W).</summary>
    [Serializable]
    public struct MetricsSnapshot
    {
        public float simTime;
        public int[] queue;              // số xe đang đứng chờ trước vạch
        public float[] currentWait;      // thời gian chờ trung bình của các xe đang trong hàng (s)
        public float[] avgWait;          // thời gian chờ trung bình của xe đã qua vạch, từ lúc reset (s)
        public float[] recentAvgWait;    // như trên, chỉ tính các xe qua vạch trong cửa sổ gần đây (s)
        public int[] throughput;         // số xe đã qua vạch dừng từ lúc reset
        public float[] recentFlow;       // lưu lượng qua vạch trong cửa sổ gần đây (xe/giờ)
        public float avgWaitAll;         // trung bình có trọng số theo số xe, mọi hướng
        public int throughputAll;
        public int vehiclesInScene;
    }

    /// <summary>
    /// Số liệu giao thông theo từng hướng: hàng chờ (queue length), thời gian chờ trung bình, số xe đã qua ngã tư (throughput).
    /// - Thời gian chờ của một xe = tổng thời gian nó đứng chờ (v &lt; 0.5 m/s) trước vạch dừng, chốt lúc đầu xe qua vạch.
    /// - Throughput đếm tại vạch dừng (như đầu dò vòng từ ở vạch).
    /// Số liệu theo thời gian mô phỏng của VehicleSpawner nên đúng cả ở chế độ sync.
    /// </summary>
    public class TrafficMetrics : MonoBehaviour
    {
        public VehicleSpawner spawner;
        public TrafficLightController controller;

        [Tooltip("Cửa sổ thời gian (giây mô phỏng) để tính thời gian chờ gần đây và lưu lượng xe/giờ")]
        [Min(10f)] public float window = 300f;
        [Tooltip("Xe được tính vào hàng chờ khi chưa qua vạch, vận tốc dưới ngưỡng này (m/s)…")]
        public float queueSpeed = 0.5f;
        [Tooltip("…và đầu xe cách vạch dừng không quá chừng này (m)")]
        public float queueRange = 80f;

        public static readonly Approach[] Approaches = { Approach.N, Approach.S, Approach.E, Approach.W };

        readonly int[] queue = new int[4];
        readonly float[] currentWaitSum = new float[4];
        readonly int[] throughput = new int[4];
        readonly double[] waitSum = new double[4];
        readonly Queue<(float t, int a, float wait)> recent = new Queue<(float, int, float)>();
        float lastRecount = -1f;

        public float SimTime => spawner ? spawner.SimTime : 0f;

        void Awake()
        {
            if (!spawner) spawner = FindFirstObjectByType<VehicleSpawner>();
            if (!controller) controller = FindFirstObjectByType<TrafficLightController>();
        }

        void OnEnable()
        {
            if (!spawner) return;
            spawner.OnVehicleCrossedStopLine += HandleCrossed;
            spawner.OnReset += ResetMetrics;
        }

        void OnDisable()
        {
            if (!spawner) return;
            spawner.OnVehicleCrossedStopLine -= HandleCrossed;
            spawner.OnReset -= ResetMetrics;
        }

        void LateUpdate() => Recount();

        public void ResetMetrics()
        {
            Array.Clear(queue, 0, 4);
            Array.Clear(currentWaitSum, 0, 4);
            Array.Clear(throughput, 0, 4);
            Array.Clear(waitSum, 0, 4);
            recent.Clear();
            lastRecount = -1f;
        }

        void HandleCrossed(Vehicle v)
        {
            int a = (int)v.From;
            throughput[a]++;
            waitSum[a] += v.waitTime;
            recent.Enqueue((spawner.SimTime, a, v.waitTime));
        }

        /// <summary>Đếm lại hàng chờ từ trạng thái xe hiện tại. Gọi tự động mỗi frame; SimServer gọi thêm sau mỗi step ở chế độ sync.</summary>
        public void Recount()
        {
            if (!spawner || lastRecount == spawner.SimTime) return;
            lastRecount = spawner.SimTime;
            Array.Clear(queue, 0, 4);
            Array.Clear(currentWaitSum, 0, 4);
            foreach (var v in spawner.Vehicles)
            {
                if (!v || v.passedStopLine || v.v >= queueSpeed) continue;
                if (v.route.stopS - v.FrontS > queueRange) continue;
                int a = (int)v.From;
                queue[a]++;
                currentWaitSum[a] += v.waitTime;
            }
            float t0 = spawner.SimTime - window;
            while (recent.Count > 0 && recent.Peek().t < t0) recent.Dequeue();
        }

        // ---------- truy vấn ----------

        public int Queue(Approach a) => queue[(int)a];
        public int Throughput(Approach a) => throughput[(int)a];
        public float AvgWait(Approach a) => throughput[(int)a] > 0 ? (float)(waitSum[(int)a] / throughput[(int)a]) : 0f;
        public float CurrentWait(Approach a) => queue[(int)a] > 0 ? currentWaitSum[(int)a] / queue[(int)a] : 0f;

        public float RecentAvgWait(Approach a)
        {
            double sum = 0; int n = 0;
            foreach (var e in recent) if (e.a == (int)a) { sum += e.wait; n++; }
            return n > 0 ? (float)(sum / n) : 0f;
        }

        /// <summary>Lưu lượng qua vạch trong cửa sổ gần đây (xe/giờ). Đầu mô phỏng chia cho thời gian đã chạy.</summary>
        public float RecentFlow(Approach a)
        {
            int n = 0;
            foreach (var e in recent) if (e.a == (int)a) n++;
            float span = Mathf.Min(window, Mathf.Max(SimTime, 1f));
            return n * 3600f / span;
        }

        public int ThroughputAll => throughput[0] + throughput[1] + throughput[2] + throughput[3];

        public float AvgWaitAll
        {
            get
            {
                int n = ThroughputAll;
                return n > 0 ? (float)((waitSum[0] + waitSum[1] + waitSum[2] + waitSum[3]) / n) : 0f;
            }
        }

        public MetricsSnapshot Snapshot()
        {
            Recount();
            var s = new MetricsSnapshot
            {
                simTime = SimTime,
                queue = new int[4], currentWait = new float[4], avgWait = new float[4], recentAvgWait = new float[4],
                throughput = new int[4], recentFlow = new float[4],
                avgWaitAll = AvgWaitAll, throughputAll = ThroughputAll,
                vehiclesInScene = spawner ? spawner.Vehicles.Count : 0,
            };
            foreach (var a in Approaches)
            {
                int i = (int)a;
                s.queue[i] = Queue(a);
                s.currentWait[i] = CurrentWait(a);
                s.avgWait[i] = AvgWait(a);
                s.recentAvgWait[i] = RecentAvgWait(a);
                s.throughput[i] = Throughput(a);
                s.recentFlow[i] = RecentFlow(a);
            }
            return s;
        }
    }
}
