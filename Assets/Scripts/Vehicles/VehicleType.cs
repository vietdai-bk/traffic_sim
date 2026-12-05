using System;
using System.Collections.Generic;
using UnityEngine;

namespace TrafficSim.Vehicles
{
    public enum VehicleKind { Car, SUV, Motorbike, Bus, Truck }

    /// <summary>
    /// Biến thể cho một slot vật liệu của prefab (khớp đúng tên vật liệu gốc): mỗi xe sinh ra chọn ngẫu nhiên
    /// một vật liệu trong 'options' (ví dụ texture áo người lái khác màu), hoặc nếu 'options' rỗng thì một màu trong 'colors'
    /// (đặt qua MaterialPropertyBlock, ví dụ màu mũ bảo hiểm).
    /// </summary>
    [Serializable]
    public class MaterialVariantSet
    {
        public string materialName;
        public Material[] options;
        public Color[] colors;
    }

    /// <summary>Thông số một loại xe (hình dạng + động học IDM).</summary>
    [Serializable]
    public class VehicleType
    {
        public string name = "Car";
        public VehicleKind kind = VehicleKind.Car;
        [Tooltip("Trọng số khi random loại xe")] [Min(0f)] public float weight = 1f;
        public float length = 4.5f, width = 1.8f, height = 1.45f;
        [Tooltip("Tốc độ mong muốn (m/s)")] public float desiredSpeed = 13.9f;
        [Tooltip("Gia tốc tối đa (m/s²)")] public float maxAccel = 2f;
        [Tooltip("Giảm tốc thoải mái (m/s²)")] public float comfortDecel = 3f;
        [Tooltip("Khoảng cách tối thiểu khi dừng sau xe trước (m). <0 thì dùng giá trị của VehicleSpawner")] public float minGap = -1f;
        [Tooltip("Khoảng thời gian bám xe (s). <0 thì dùng giá trị của VehicleSpawner")] public float timeHeadway = -1f;
        [Tooltip("Hệ số tốc độ mong muốn được random trong [min, max] cho từng xe")] public float speedFactorMin = 0.85f, speedFactorMax = 1.1f;
        [Tooltip("Xe được lượn ngang tự do trong phần đường chiều mình và luồn lách khi kẹt (xe máy)")] public bool lateralRoaming;
        public Color[] colors;
        [Tooltip("Model 3D thật (prefab, đầu xe hướng +Z, gốc ở mặt đất). Rỗng thì dùng hình dựng bằng code.")]
        public GameObject[] prefabs;
        [Tooltip("Vật liệu của prefab có tên chứa một trong các từ khóa này (không phân biệt hoa thường) được coi là sơn thân xe và tô cùng một màu từ 'colors'. Rỗng thì dùng mặc định.")]
        public string[] paintMaterialKeywords = DefaultPaintKeywords;
        [Tooltip("Biến thể vật liệu / màu theo slot (người lái, thân xe máy, mũ bảo hiểm...) để các xe cùng model trông khác nhau")]
        public MaterialVariantSet[] materialVariants;

        public static readonly string[] DefaultPaintKeywords = { "paint", "primary" };

        public static readonly Color[] HelmetColors =
        {
            new Color(0.88f, 0.25f, 0.25f), Color.white, new Color(0.08f, 0.08f, 0.08f), new Color(0.95f, 0.8f, 0.15f),
            new Color(0.15f, 0.35f, 0.75f), new Color(0.55f, 0.57f, 0.6f), new Color(0.95f, 0.5f, 0.75f), new Color(0.2f, 0.55f, 0.3f),
            new Color(0.95f, 0.45f, 0.1f), new Color(0.55f, 0.75f, 0.95f),
        };

        public static List<VehicleType> Defaults() => new List<VehicleType>
        {
            new VehicleType { name = "Car", kind = VehicleKind.Car, weight = 0.08f, length = 4.5f, width = 1.8f, height = 1.45f, desiredSpeed = 13.9f, maxAccel = 2.0f,
                colors = new[] { Color.white, new Color(0.1f, 0.1f, 0.1f), new Color(0.6f, 0.6f, 0.62f), new Color(0.75f, 0.1f, 0.1f), new Color(0.1f, 0.2f, 0.5f), new Color(0.85f, 0.85f, 0.8f) } },
            new VehicleType { name = "SUV", kind = VehicleKind.SUV, weight = 0.03f, length = 4.8f, width = 1.9f, height = 1.75f, desiredSpeed = 13.9f, maxAccel = 1.8f,
                colors = new[] { Color.white, new Color(0.15f, 0.15f, 0.15f), new Color(0.45f, 0.45f, 0.47f), new Color(0.25f, 0.3f, 0.2f) } },
            new VehicleType { name = "Motorbike", kind = VehicleKind.Motorbike, weight = 0.85f, length = 1.9f, width = 0.75f, height = 1.45f, desiredSpeed = 11.5f, maxAccel = 2.5f, comfortDecel = 3.5f,
                minGap = 0.7f, timeHeadway = 0.7f, speedFactorMin = 0.7f, speedFactorMax = 1.25f, lateralRoaming = true,
                materialVariants = new[] { new MaterialVariantSet { materialName = "HelmetMat", colors = HelmetColors } },
                colors = new[] { new Color(0.1f, 0.1f, 0.1f), new Color(0.75f, 0.1f, 0.1f), new Color(0.1f, 0.25f, 0.6f), Color.white } },
            new VehicleType { name = "Bus", kind = VehicleKind.Bus, weight = 0.02f, length = 11f, width = 2.5f, height = 3.2f, desiredSpeed = 11f, maxAccel = 1.0f, comfortDecel = 2.5f,
                colors = new[] { new Color(0.1f, 0.5f, 0.25f), new Color(0.9f, 0.7f, 0.1f), new Color(0.15f, 0.35f, 0.7f) } },
            new VehicleType { name = "Truck", kind = VehicleKind.Truck, weight = 0.02f, length = 8f, width = 2.4f, height = 3.0f, desiredSpeed = 11f, maxAccel = 1.0f, comfortDecel = 2.5f,
                colors = new[] { new Color(0.2f, 0.35f, 0.6f), Color.white, new Color(0.7f, 0.2f, 0.15f) } },
        };
    }
}
