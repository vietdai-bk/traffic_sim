using UnityEngine;

namespace TrafficSim.Traffic
{
    /// <summary>Tham số hình học ngã tư. Sửa asset rồi chạy lại TrafficSim/Build Intersection.</summary>
    [CreateAssetMenu(menuName = "TrafficSim/Intersection Config", fileName = "IntersectionConfig")]
    public class IntersectionConfig : ScriptableObject
    {
        [Header("Làn")]
        [Min(1)] public int lanesIn = 2;      // số làn đi vào mỗi nhánh
        [Min(1)] public int lanesOut = 2;     // số làn đi ra mỗi nhánh
        [Min(2f)] public float laneWidth = 3.5f;

        [Header("Nhánh")]
        [Min(10f)] public float armLength = 80f;       // tính từ mép vùng giao
        [Tooltip("Bán kính bo góc bó vỉa (m)")] public float cornerRadius = 8f;

        [Header("Vạch kẻ")]
        public float markingWidth = 0.15f;
        public float stopLineWidth = 0.4f;
        public float dashLength = 3f;
        public float dashGap = 6f;
        public float markingHeight = 0.01f;
        [Tooltip("Bề rộng vạch người đi bộ (dọc theo nhánh)")] public float crosswalkWidth = 4f;
        public float crosswalkStripe = 0.5f;
        [Tooltip("Khoảng cách từ mép vùng giao tới vạch người đi bộ")] public float crosswalkOffset = 0.5f;
        [Tooltip("Khoảng cách từ vạch người đi bộ tới vạch dừng")] public float stopLineGap = 1.5f;

        [Header("Vỉa hè")]
        public float sidewalkWidth = 4f;
        public float sidewalkHeight = 0.15f;

        [Header("Cảnh quan")]
        public bool buildings = true;
        public bool trees = true;
        [Tooltip("Vật dụng vỉa hè thật (Poly Haven): chậu cây, bồn cây, ghế, thùng rác")] public bool props = true;
        [Tooltip("Cửa cuốn thật trên mặt tiền tầng trệt (Poly Haven)")] public bool shutters = true;
        [Tooltip("Tỉ lệ ô cửa tầng trệt đóng cửa cuốn")] [Range(0f, 1f)] public float shutterClosedRatio = 0.5f;
        public float treeSpacing = 12f;
        public int sceneSeed = 1;

        [Header("Cột đèn và camera")]
        public float poleHeight = 5.5f;
        public float cameraHeight = 8f;
        [Tooltip("Góc cúi xuống (độ)")] public float cameraPitch = 35f;
        public float cameraFov = 65f;
        [Tooltip("Lệch ngang so với tim đường (m). 0 = ngay trên vạch tim, thấy cả làn vào và làn ra")]
        public float cameraLateral = 0f;
        [Tooltip("Dời camera từ cần đèn về phía tâm ngã tư (m). 0 = gắn trên cần")]
        public float cameraSetback = 4f;

        [Header("Capture và server (giai đoạn 5)")]
        public int captureWidth = 1280;
        public int captureHeight = 720;
        [Range(1, 100)] public int jpegQuality = 85;
        public int serverPort = 9000;

        public float HalfIn => lanesIn * laneWidth;
        public float HalfOut => lanesOut * laneWidth;
        /// <summary>Nửa cạnh vùng giao (hình vuông tâm gốc tọa độ), hết đoạn bo góc.</summary>
        public float BoxHalf => Mathf.Max(HalfIn, HalfOut) + cornerRadius;
        public float CrosswalkStart => BoxHalf + crosswalkOffset;
        public float StopLineDistance => CrosswalkStart + crosswalkWidth + stopLineGap;
    }
}
