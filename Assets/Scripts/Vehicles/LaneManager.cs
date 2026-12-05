using System.Collections.Generic;
using TrafficSim.Traffic;
using UnityEngine;

namespace TrafficSim.Vehicles
{
    public enum TurnType { Left, Straight, Right }

    /// <summary>Đường gấp khúc có độ dài tích lũy, nội suy theo quãng đường s.</summary>
    public class LanePath
    {
        public readonly List<Vector3> Points = new List<Vector3>();
        readonly List<float> cum = new List<float>();
        public float Length => cum.Count > 0 ? cum[cum.Count - 1] : 0f;

        public void Add(Vector3 p)
        {
            if (Points.Count > 0 && (p - Points[Points.Count - 1]).sqrMagnitude < 1e-6f) return;
            cum.Add(Points.Count == 0 ? 0f : cum[cum.Count - 1] + Vector3.Distance(Points[Points.Count - 1], p));
            Points.Add(p);
        }

        public Vector3 Eval(float s, out Vector3 tangent)
        {
            s = Mathf.Clamp(s, 0f, Length);
            int lo = 0, hi = cum.Count - 1;
            while (hi - lo > 1) { int mid = (lo + hi) / 2; if (cum[mid] <= s) lo = mid; else hi = mid; }
            float segLen = cum[hi] - cum[lo];
            tangent = (Points[hi] - Points[lo]).normalized;
            return segLen > 1e-5f ? Vector3.Lerp(Points[lo], Points[hi], (s - cum[lo]) / segLen) : Points[lo];
        }
    }

    /// <summary>Một tuyến hoàn chỉnh: làn vào → qua ngã tư (thẳng/rẽ) → làn ra.</summary>
    public class Route
    {
        public Approach from, to;
        public TurnType turn;
        public int inLane, outLane;
        public LanePath path;
        public float stopS;            // quãng đường tới vạch dừng
        public float junctionStartS;   // vào vùng giao
        public float junctionEndS;     // ra khỏi vùng giao
        public float turnSpeedLimit;   // tốc độ tối đa trong vùng giao (m/s)
        public float leftWaitS = -1f;
        /// <summary>(rẽ trái) đầu xe tới đây là bắt đầu lấn sang phần đường ngược chiều, không còn hủy được cam kết.</summary>
        public float leftCrossS = -1f;
        /// <summary>Điểm lấy mẫu (mỗi 1 m) của đoạn trong ngã tư, kèm quãng đường s tương ứng.</summary>
        public readonly List<Vector3> junctionPts = new List<Vector3>();
        public readonly List<float> junctionPtS = new List<float>();
        /// <summary>Vector bên phải (theo hướng đi) tại mỗi điểm junctionPts – dùng để dời quỹ đạo theo độ lệch ngang của xe.</summary>
        public readonly List<Vector3> junctionRight = new List<Vector3>();

        /// <summary>
        /// Điểm giao cắt đầu tiên (theo thứ tự trên route này, từ fromS) với phần còn lại của route kia (từ otherFromS):
        /// trả về quãng đường tương ứng trên mỗi route.
        /// </summary>
        public bool FirstConflict(float fromS, Route other, float otherFromS, float clearance, out float s, out float otherS)
            => FirstConflict(fromS, 0f, other, otherFromS, 0f, clearance, out s, out otherS);

        /// <summary>Như trên, nhưng quỹ đạo mỗi xe được dời ngang lat / otherLat (m, dương = sang phải) theo vị trí thực của xe.</summary>
        public bool FirstConflict(float fromS, float lat, Route other, float otherFromS, float otherLat, float clearance, out float s, out float otherS)
        {
            float c2 = clearance * clearance;
            s = otherS = 0f;
            for (int i = 0; i < junctionPts.Count; i++)
            {
                if (junctionPtS[i] < fromS) continue;
                for (int j = 0; j < other.junctionPts.Count; j++)
                {
                    if (other.junctionPtS[j] < otherFromS) continue;
                    if ((junctionPts[i] + junctionRight[i] * lat - other.junctionPts[j] - other.junctionRight[j] * otherLat).sqrMagnitude < c2)
                    {
                        s = junctionPtS[i]; otherS = other.junctionPtS[j];
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>Đoạn trong ngã tư của route này (quãng đường fromS..toS) có đi gần route kia (từ otherFromS) không.</summary>
        public bool PathsConflict(float fromS, Route other, float otherFromS, float clearance, float toS = float.PositiveInfinity)
        {
            float c2 = clearance * clearance;
            for (int i = 0; i < junctionPts.Count; i++)
            {
                if (junctionPtS[i] < fromS) continue;
                if (junctionPtS[i] > toS) break;
                for (int j = 0; j < other.junctionPts.Count; j++)
                {
                    if (other.junctionPtS[j] < otherFromS) continue;
                    if ((junctionPts[i] - other.junctionPts[j]).sqrMagnitude < c2) return true;
                }
            }
            return false;
        }  // (rẽ trái) điểm chờ trong ngã tư, đầu xe chưa lấn sang phần đường ngược chiều
    }

    /// <summary>
    /// Sinh waypoint cho mọi làn và mọi hướng đi từ IntersectionConfig (cùng công thức với IntersectionBuilder).
    /// Quy tắc làn: làn trong cùng (sát tim đường) được rẽ trái + đi thẳng, làn ngoài cùng đi thẳng + rẽ phải,
    /// làn giữa chỉ đi thẳng. Một làn thì đi mọi hướng.
    /// </summary>
    public class LaneManager : MonoBehaviour
    {
        public IntersectionConfig config;
        [Tooltip("Tốc độ tối đa khi rẽ trái trong ngã tư (m/s)")] public float leftTurnSpeed = 7f;
        [Tooltip("Tốc độ tối đa khi rẽ phải (m/s)")] public float rightTurnSpeed = 5f;
        public float straightSpeed = 14f;
        [Tooltip("Xe rẽ trái chờ trong ngã tư: tâm xe được lệch tối đa bao nhiêu mét về phía tim đường")]
        public float leftWaitMaxOffset = 0.5f;
        [Tooltip("Xe rẽ trái được coi là bắt đầu lấn sang phần đường ngược chiều khi tâm quỹ đạo còn cách tim đường chừng này (m)")]
        public float leftCrossMargin = 0.5f;
        [Range(4, 48)] public int curveSegments = 20;
        public bool drawGizmos = true;

        public List<Route> Routes { get; private set; }
        readonly Dictionary<(Approach, TurnType), List<Route>> byTurn = new Dictionary<(Approach, TurnType), List<Route>>();

        void Awake() => Build();

        public static Vector3 Dir(Approach a) => a switch
        {
            Approach.N => Vector3.forward, Approach.S => Vector3.back,
            Approach.E => Vector3.right, _ => Vector3.left,
        };

        public static Approach FromDir(Vector3 d) =>
            Mathf.Abs(d.z) > Mathf.Abs(d.x) ? (d.z > 0 ? Approach.N : Approach.S) : (d.x > 0 ? Approach.E : Approach.W);

        public static Approach Opposite(Approach a) => a switch
        {
            Approach.N => Approach.S, Approach.S => Approach.N, Approach.E => Approach.W, _ => Approach.E,
        };

        static Vector3 Side(Vector3 d) => new Vector3(d.z, 0f, -d.x);
        static Vector3 ArmPoint(Vector3 d, float along, float lateral) => d * along + Side(d) * lateral;
        static Vector3 LeftOf(Vector3 h) => new Vector3(-h.z, 0f, h.x);
        static Vector3 RightOf(Vector3 h) => new Vector3(h.z, 0f, -h.x);

        public List<Route> GetRoutes(Approach from, TurnType turn)
        {
            if (byTurn == null || byTurn.Count == 0) Build();
            return byTurn.TryGetValue((from, turn), out var l) ? l : null;
        }

        public void Build()
        {
            Routes = new List<Route>();
            byTurn.Clear();
            if (!config) { Debug.LogError("[LaneManager] Thiếu IntersectionConfig"); return; }
            var c = config;
            float far = c.BoxHalf + c.armLength;

            foreach (Approach a in System.Enum.GetValues(typeof(Approach)))
            {
                var d = Dir(a);
                var h = -d;
                foreach (TurnType t in System.Enum.GetValues(typeof(TurnType)))
                {
                    var exitDir = t == TurnType.Straight ? h : t == TurnType.Left ? LeftOf(h) : RightOf(h);
                    var e = FromDir(exitDir);
                    var de = Dir(e);
                    var list = new List<Route>();
                    foreach (int i in AllowedLanes(t))
                    {
                        int j = t == TurnType.Left ? 0 : t == TurnType.Right ? c.lanesOut - 1 : Mathf.Min(i, c.lanesOut - 1);
                        float latIn = -(i + 0.5f) * c.laneWidth, latOut = (j + 0.5f) * c.laneWidth;

                        var path = new LanePath();
                        path.Add(ArmPoint(d, far, latIn));
                        path.Add(ArmPoint(d, c.StopLineDistance, latIn));
                        var p0 = ArmPoint(d, c.BoxHalf, latIn);
                        path.Add(p0);
                        float jStart = path.Length;
                        var p3 = ArmPoint(de, c.BoxHalf, latOut);
                        if (t == TurnType.Straight) path.Add(p3);
                        else
                        {
                            var corner = Intersect(p0, h, p3, de);
                            var p1 = Vector3.Lerp(p0, corner, 0.55f);
                            var p2 = Vector3.Lerp(p3, corner, 0.55f);
                            for (int k = 1; k <= curveSegments; k++)
                            {
                                float u = k / (float)curveSegments, v = 1 - u;
                                path.Add(v * v * v * p0 + 3 * v * v * u * p1 + 3 * v * u * u * p2 + u * u * u * p3);
                            }
                        }
                        float jEnd = path.Length;
                        path.Add(ArmPoint(de, far, latOut));

                        var r = new Route
                        {
                            from = a, to = e, turn = t, inLane = i, outLane = j, path = path,
                            stopS = far - c.StopLineDistance, junctionStartS = jStart, junctionEndS = jEnd,
                            turnSpeedLimit = t == TurnType.Left ? leftTurnSpeed : t == TurnType.Right ? rightTurnSpeed : straightSpeed,
                        };
                        // vùng ngã tư mở rộng thêm phần vạch người đi bộ phía trước
                        for (float ss = r.stopS; ss <= jEnd + 1f; ss += 1f)
                        {
                            r.junctionPts.Add(path.Eval(ss, out var tan));
                            r.junctionPtS.Add(ss);
                            r.junctionRight.Add(new Vector3(tan.z, 0f, -tan.x).normalized);
                        }
                        if (t == TurnType.Left)
                        {
                            var left = LeftOf(h);
                            r.leftWaitS = jStart;
                            for (float ss = jStart; ss <= jEnd; ss += 0.25f)
                            {
                                if (Vector3.Dot(path.Eval(ss, out _) - p0, left) > leftWaitMaxOffset) break;
                                r.leftWaitS = ss;
                            }
                            r.leftCrossS = jEnd;
                            for (float ss = jStart; ss <= jEnd; ss += 0.25f)
                                if (Vector3.Dot(path.Eval(ss, out _) - p0, left) > (i + 0.5f) * c.laneWidth - leftCrossMargin) { r.leftCrossS = ss; break; }
                        }
                        Routes.Add(r);
                        list.Add(r);
                    }
                    byTurn[(a, t)] = list;
                }
            }
        }

        IEnumerable<int> AllowedLanes(TurnType t)
        {
            int n = config.lanesIn;
            if (n == 1) { yield return 0; yield break; }
            if (t == TurnType.Left) yield return 0;
            else if (t == TurnType.Right) yield return n - 1;
            else for (int i = 0; i < n; i++) yield return i;
        }

        // Giao điểm 2 đường thẳng trên mặt phẳng XZ: p + h*t và q - de*u
        static Vector3 Intersect(Vector3 p, Vector3 h, Vector3 q, Vector3 de)
        {
            float den = h.x * de.z - h.z * de.x;
            if (Mathf.Abs(den) < 1e-5f) return (p + q) * 0.5f;
            var diff = q - p;
            float tt = (diff.x * de.z - diff.z * de.x) / den;
            return p + h * tt;
        }

        void OnDrawGizmos()
        {
            if (!drawGizmos) return;
            if (Routes == null || Routes.Count == 0) { if (config) Build(); else return; }
            foreach (var r in Routes)
            {
                Gizmos.color = r.turn == TurnType.Left ? new Color(1f, 0.5f, 0f) : r.turn == TurnType.Right ? Color.cyan : Color.green;
                var pts = r.path.Points;
                for (int k = 1; k < pts.Count; k++) Gizmos.DrawLine(pts[k - 1] + Vector3.up * 0.2f, pts[k] + Vector3.up * 0.2f);
            }
        }
    }
}
