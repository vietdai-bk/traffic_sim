using System;
using UnityEngine;

namespace TrafficSim.Traffic
{
    /// <summary>
    /// Máy trạng thái đèn cho cả ngã tư:
    /// NS_GREEN → NS_YELLOW → ALL_RED → EW_GREEN → EW_YELLOW → ALL_RED → ...
    /// Auto: tự chuyển theo thời gian. External: giữ xanh cho tới khi có RequestPhase();
    /// khi chuyển vẫn tự chèn vàng và đỏ toàn phần.
    /// Các hàm public (SetMode, RequestPhase, SetTimings, ResetController, Tick) là điểm nối cho SimServer.
    /// Mọi hàm phải gọi trên main thread.
    /// </summary>
    public class TrafficLightController : MonoBehaviour
    {
        [Header("Chế độ")]
        public ControlMode mode = ControlMode.Auto;
        public Phase initialPhase = Phase.NS_GREEN;

        [Header("Thời gian pha (giây)")]
        [Min(1f)] public float greenTime = 20f;
        [Min(0f)] public float yellowTime = 3f;
        [Min(0f)] public float allRedTime = 2f;

        [Header("Khác")]
        [Tooltip("Tự chạy theo Time.deltaTime trong Update. Tắt khi SimServer điều khiển bằng Tick(dt) ở chế độ sync.")]
        public bool autoTick = true;
        public bool logPhaseChanges = true;

        public Phase CurrentPhase { get; private set; }
        /// <summary>Thời gian đã ở trong pha hiện tại (giây).</summary>
        public float PhaseTime { get; private set; }
        /// <summary>Pha xanh sẽ được bật sau ALL_RED hiện tại.</summary>
        public Phase NextGreen { get; private set; }
        /// <summary>Pha xanh mà API yêu cầu (chế độ External).</summary>
        public Phase RequestedGreen { get; private set; }

        /// <summary>Thời gian còn lại của pha hiện tại (giây). Vô cực khi đang xanh ở chế độ External và chưa có lệnh đổi pha.</summary>
        public float PhaseRemaining
        {
            get
            {
                switch (CurrentPhase)
                {
                    case Phase.NS_GREEN:
                    case Phase.EW_GREEN:
                        if (mode == ControlMode.Auto) return Mathf.Max(0f, greenTime - PhaseTime);
                        return RequestedGreen != CurrentPhase ? 0f : float.PositiveInfinity;
                    case Phase.NS_YELLOW:
                    case Phase.EW_YELLOW: return Mathf.Max(0f, yellowTime - PhaseTime);
                    default: return Mathf.Max(0f, allRedTime - PhaseTime);
                }
            }
        }

        /// <summary>(pha cũ, pha mới)</summary>
        public event Action<Phase, Phase> OnPhaseChanged;

        void Awake() => ResetController();

        void Update()
        {
            if (autoTick) Tick(Time.deltaTime);
        }

        // ---------- API ----------

        public void ResetController()
        {
            var start = IsGreen(initialPhase) ? initialPhase : Phase.NS_GREEN;
            RequestedGreen = start;
            NextGreen = Opposite(start);
            Enter(start, true);
        }

        public void SetMode(ControlMode m)
        {
            if (mode == m) return;
            mode = m;
            // Khi chuyển sang External, giữ nguyên pha xanh đang chạy làm yêu cầu hiện tại
            if (m == ControlMode.External)
                RequestedGreen = IsGreen(CurrentPhase) ? CurrentPhase : NextGreen;
            Log($"mode = {m}");
        }

        /// <summary>Yêu cầu pha xanh (chỉ NS_GREEN hoặc EW_GREEN). Tự chuyển sang External.</summary>
        public bool RequestPhase(Phase green)
        {
            if (!IsGreen(green)) return false;
            if (mode != ControlMode.External) SetMode(ControlMode.External);
            RequestedGreen = green;
            if (CurrentPhase == Phase.ALL_RED) NextGreen = green;
            return true;
        }

        public void SetTimings(float green, float yellow, float allRed)
        {
            greenTime = Mathf.Max(1f, green);
            yellowTime = Mathf.Max(0f, yellow);
            allRedTime = Mathf.Max(0f, allRed);
        }

        /// <summary>
        /// Chạy máy trạng thái thêm dt giây (dùng trực tiếp ở chế độ sync).
        /// dt lớn có thể đi qua nhiều pha, nhưng mỗi pha vàng/đỏ toàn phần luôn kéo dài đủ thời gian của nó.
        /// </summary>
        public void Tick(float dt)
        {
            float remaining = Mathf.Max(0f, dt);
            for (int guard = 0; guard < 16; guard++)
            {
                float duration;
                Phase next;
                switch (CurrentPhase)
                {
                    case Phase.NS_GREEN:
                    case Phase.EW_GREEN:
                        next = CurrentPhase == Phase.NS_GREEN ? Phase.NS_YELLOW : Phase.EW_YELLOW;
                        if (mode == ControlMode.Auto) duration = greenTime;
                        else duration = RequestedGreen != CurrentPhase ? 0f : float.PositiveInfinity;
                        break;
                    case Phase.NS_YELLOW:
                    case Phase.EW_YELLOW:
                        next = Phase.ALL_RED;
                        duration = yellowTime;
                        break;
                    default: // ALL_RED
                        next = mode == ControlMode.External ? RequestedGreen : NextGreen;
                        duration = allRedTime;
                        break;
                }

                float need = Mathf.Max(0f, duration - PhaseTime);
                if (remaining < need || (remaining == 0f && need > 0f))
                {
                    PhaseTime += remaining;
                    return;
                }
                remaining -= need;
                if (IsGreen(CurrentPhase)) NextGreen = Opposite(CurrentPhase);
                Enter(next);
            }
        }

        // ---------- truy vấn ----------

        public LightState GetLight(Approach a)
        {
            bool ns = a.IsNS();
            switch (CurrentPhase)
            {
                case Phase.NS_GREEN: return ns ? LightState.Green : LightState.Red;
                case Phase.NS_YELLOW: return ns ? LightState.Yellow : LightState.Red;
                case Phase.EW_GREEN: return ns ? LightState.Red : LightState.Green;
                case Phase.EW_YELLOW: return ns ? LightState.Red : LightState.Yellow;
                default: return LightState.Red;
            }
        }

        public static bool IsGreen(Phase p) => p == Phase.NS_GREEN || p == Phase.EW_GREEN;
        public static Phase Opposite(Phase green) => green == Phase.NS_GREEN ? Phase.EW_GREEN : Phase.NS_GREEN;

        /// <summary>Parse chuỗi từ API: "NS_GREEN", "ew_green", "auto", ...</summary>
        public static bool TryParsePhase(string s, out Phase p) => Enum.TryParse(s?.Trim(), true, out p);
        public static bool TryParseMode(string s, out ControlMode m) => Enum.TryParse(s?.Trim(), true, out m);

        // ---------- nội bộ ----------

        void Enter(Phase p, bool isReset = false)
        {
            var old = CurrentPhase;
            CurrentPhase = p;
            PhaseTime = 0f;
            Log(isReset ? $"reset → {p}" : $"{old} → {p}");
            OnPhaseChanged?.Invoke(old, p);
        }

        void Log(string msg)
        {
            if (logPhaseChanges) Debug.Log($"[TrafficLight] t={Time.timeSinceLevelLoad:F1}s {msg}");
        }
    }
}
