using TrafficSim.Traffic;
using UnityEngine;

namespace TrafficSim.Vehicles
{
    /// <summary>
    /// Trạng thái một xe. Toàn bộ logic chuyển động (IDM, dừng đèn, nhường rẽ trái) chạy tập trung
    /// trong VehicleSpawner.Step để mọi xe cập nhật đồng bộ và tất định.
    /// </summary>
    public class Vehicle : MonoBehaviour
    {
        public int id;
        public VehicleType type;
        public Route route;
        [Tooltip("Quãng đường của tâm xe dọc theo route (m)")] public float s;
        [Tooltip("Vận tốc (m/s)")] public float v;
        public float accel;
        public float speedFactor = 1f;
        [Tooltip("Thời gian phản xạ khi đèn chuyển xanh (s), áp dụng khi xe đứng đầu hàng")] public float reactionTime = 0.6f;
        public float spawnTime;
        [Tooltip("Thời gian đứng chờ trước vạch dừng (s)")] public float waitTime;
        public bool passedStopLine;
        [Tooltip("Thời điểm mô phỏng lúc qua vạch dừng (dùng cho quyền ưu tiên trong ngã tư)")] public float stopLineTime = float.PositiveInfinity;
        [Tooltip("Đã quyết định đi tiếp khi đèn vàng")] public bool committed;
        public bool yielding;
        [Tooltip("Xe rẽ trái đã cam kết cắt qua dòng ngược chiều: đi một mạch, xe ngược chiều nhường")] public bool leftCommitted;
        [Tooltip("Thời gian liên tục đang nhường (rẽ trái chờ xe ngược chiều)")] public float yieldTime;
        [Tooltip("Màu đèn lúc đầu xe qua vạch dừng")] public LightState lightAtStopLine;
        [Tooltip("Qua vạch khi đèn đỏ mà không phải do đã quyết định đi từ lúc vàng")] public bool ranRed;
        [Tooltip("Đang rẽ phải khi đèn không xanh (đã thấy nhánh ra trống)")] public bool rightOnRed;
        [System.NonSerialized] public bool rightOnRedPrev;
        [Tooltip("Lệch ngang so với tim làn (m, dương = sang phải)")] public float lateral;
        public float lateralVel, lateralTarget, nextWanderTime, nextFilterTime;
        [Tooltip("Hướng đầu xe lệch so với làn (tan góc lái). Chỉ đổi được khi xe đang lăn bánh")] public float lateralRatio;
        [Tooltip("Khoảng trống còn được tiến tới (m) theo ràng buộc gần nhất: xe trước, vạch dừng, điểm nhường")] public float freeSpace = float.PositiveInfinity;
        /// <summary>Vị trí và hướng (cache sau ApplyTransform, tránh gọi transform liên tục trong vòng O(n²)).</summary>
        [System.NonSerialized] public Vector3 pos, fwd, rgt;
        [Tooltip("Khoảng trống phía trước ở bước mô phỏng gần nhất (m)")] public float leaderGap = float.PositiveInfinity;
        [Tooltip("id xe đang chắn phía trước (0 = không có)")] public int leaderId;

        [Tooltip("Thời gian bị chặn liên tục trong vùng giao cắt (s)")] public float stuckTime;
        [Tooltip("Đang lùi chậm để giải phóng xe được ưu tiên")] public bool reversing;

        public Approach From => route.from;
        [System.NonSerialized] public float nextBypassTime, laneChangeEndS = -1f;
        [System.NonSerialized] public bool junctionCommitted, junctionDecisionMade;
        [System.NonSerialized] public float junctionAdmissionTime;
        [System.NonSerialized] public float junctionWaitS = float.PositiveInfinity;
        /// <summary>Hành lang qua ngã tư dựng gần nhất (VehicleSpawner.BuildPassageCorridor), dùng lại khi xe chưa nhúc nhích.</summary>
        [System.NonSerialized] public readonly System.Collections.Generic.List<VehicleCollision.Motion> corridorCache =
            new System.Collections.Generic.List<VehicleCollision.Motion>();
        [System.NonSerialized] public Vector4 corridorKey = new Vector4(float.NaN, 0f, 0f, 0f);
        [System.NonSerialized] public Route corridorRoute;
        float bodyLength, bodyWidth;
        public float Length => Mathf.Max(type.length, bodyLength);
        public float Width => Mathf.Max(type.width, bodyWidth);
        public float FrontS => s + Length * 0.5f;
        public bool InJunction => s >= route.junctionStartS && s <= route.junctionEndS;
        public bool IsWaiting => !passedStopLine && v < 0.5f;
        public bool Finished => s >= route.path.Length - Length * 0.5f;

        // Include mirrors, riders and runtime light meshes, which may exceed the configured body size.
        public void MeasureBody()
        {
            bodyLength = type.length;
            bodyWidth = type.width;
            foreach (var renderer in GetComponentsInChildren<Renderer>())
            {
                if (!(renderer is MeshRenderer) && !(renderer is SkinnedMeshRenderer)) continue;
                var bounds = renderer.localBounds;
                var matrix = transform.worldToLocalMatrix * renderer.transform.localToWorldMatrix;
                for (int k = 0; k < 8; k++)
                {
                    var corner = matrix.MultiplyPoint3x4(bounds.center + Vector3.Scale(bounds.extents,
                        new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1)));
                    bodyLength = Mathf.Max(bodyLength, 2f * Mathf.Abs(corner.z));
                    bodyWidth = Mathf.Max(bodyWidth, 2f * Mathf.Abs(corner.x));
                }
            }
        }

        /// <summary>
        /// Đặt xe sao cho trục trước và trục sau cùng nằm trên quỹ đạo (như xe thật): khi vào cua
        /// thân xe dài cắt vào phía trong cua thay vì đuôi văng ra làn bên cạnh.
        /// </summary>
        public void ApplyTransform()
        {
            EvaluatePose(s, lateral, lateralRatio, out pos, out fwd, out rgt);
            transform.SetPositionAndRotation(pos, Quaternion.LookRotation(fwd, Vector3.up));
        }

        public void EvaluatePose(float distance, float offset, float steering, out Vector3 position, out Vector3 forward, out Vector3 rightAxis)
        {
            float wb = type.length * 0.32f;   // nửa khoảng cách hai trục
            var front = route.path.Eval(distance + wb, out _);
            var rear = route.path.Eval(distance - wb, out var tan);
            var dir = front - rear;
            if (dir.sqrMagnitude < 1e-4f) dir = tan;
            dir.y = 0f; dir.Normalize();
            var right = new Vector3(dir.z, 0f, -dir.x);
            // lượn ngang: dời tâm xe và quay đầu xe theo góc lái hiện tại (giữ nguyên khi xe dừng)
            float yaw = Mathf.Atan(steering) * Mathf.Rad2Deg;
            var rot = Quaternion.LookRotation(dir, Vector3.up) * Quaternion.Euler(0f, yaw, 0f);
            position = (front + rear) * 0.5f + right * offset;
            forward = rot * Vector3.forward;
            rightAxis = rot * Vector3.right;
        }
    }
}
