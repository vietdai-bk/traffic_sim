using UnityEngine;

namespace TrafficSim.World
{
    /// <summary>
    /// Giờ trong ngày. Giờ trôi theo thời gian mô phỏng (Tick), nên chế độ sync vẫn tất định.
    /// Mô hình mặt trời đơn giản: mọc 6h ở hướng Đông (X+), lên cao nhất lúc 12h (nghiêng về phía Nam theo vĩ độ), lặn 18h ở hướng Tây.
    /// WorldLighting đọc các giá trị ở đây để đặt ánh sáng, bầu trời, đèn.
    /// </summary>
    public class TimeOfDay : MonoBehaviour
    {
        [Tooltip("Giờ hiện tại [0, 24)")] [Range(0f, 24f)] public float hour = 10f;
        [Tooltip("Số giờ trôi qua mỗi giây mô phỏng. 0 = đứng yên; 1/60 = 1 giờ mỗi phút")] [Min(0f)] public float speed = 0f;
        [Tooltip("Góc nghiêng quỹ đạo mặt trời về phía Nam (độ) — xấp xỉ vĩ độ (Việt Nam ~16°)")] [Range(0f, 60f)] public float latitude = 16f;
        [Tooltip("Xoay toàn bộ hướng mặt trời quanh trục đứng (độ), để chọn hướng bóng đổ")] public float azimuthOffset = -20f;
        [Tooltip("Tự chạy theo Time.deltaTime trong Update. SimServer tắt ở chế độ sync và gọi Tick(dt)")]
        public bool autoTick = true;

        /// <summary>Tăng mỗi khi giờ đổi (WorldLighting dùng để biết cần cập nhật).</summary>
        public int Version { get; private set; }

        float lastHour = -1f;

        void Update()
        {
            if (autoTick) Tick(Time.deltaTime);
            if (!Mathf.Approximately(hour, lastHour)) { lastHour = hour; Version++; }
        }

        public void Tick(float dt)
        {
            if (speed <= 0f || dt <= 0f) return;
            SetHour(hour + dt * speed);
        }

        public void SetHour(float h)
        {
            h %= 24f;
            if (h < 0f) h += 24f;
            hour = h;
            lastHour = h;
            Version++;
        }

        /// <summary>Góc của mặt trời trên quỹ đạo (độ): 0 lúc 6h, 90 lúc 12h, 180 lúc 18h, 270 lúc 0h.</summary>
        public float SunOrbitAngle => (hour - 6f) / 24f * 360f;

        /// <summary>Vector đơn vị từ mặt đất hướng về mặt trời.</summary>
        public Vector3 SunDirection
        {
            get
            {
                float a = SunOrbitAngle * Mathf.Deg2Rad;
                float tilt = latitude * Mathf.Deg2Rad;
                // quỹ đạo trong mặt phẳng Đông–Tây, nghiêng về phía Nam (Z-)
                var d = new Vector3(Mathf.Cos(a), Mathf.Sin(a) * Mathf.Cos(tilt), -Mathf.Sin(a) * Mathf.Sin(tilt));
                return Quaternion.Euler(0f, azimuthOffset, 0f) * d;
            }
        }

        /// <summary>Độ cao mặt trời so với chân trời (độ, âm = dưới chân trời).</summary>
        public float SunElevation => Mathf.Asin(Mathf.Clamp(SunDirection.y, -1f, 1f)) * Mathf.Rad2Deg;

        /// <summary>1 = ban ngày, 0 = ban đêm, chuyển dần trong lúc chạng vạng (mặt trời từ -6° tới 8°).</summary>
        public float Daylight => Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-6f, 8f, SunElevation));

        /// <summary>Đèn đường/đèn xe bật khi mặt trời thấp hơn chừng này (độ).</summary>
        public static float LightsOnElevation = 4f;
    }
}
