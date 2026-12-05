using UnityEngine;
using UnityEngine.InputSystem;

namespace TrafficSim.Traffic
{
    /// <summary>
    /// Overlay debug (IMGUI): pha đèn, thời gian còn lại, chế độ, và bảng số liệu theo từng hướng.
    /// Chỉ vẽ lên màn hình (Game view / cửa sổ app) – không xuất hiện trong ảnh camera render vào RenderTexture.
    /// Phím tắt bật/tắt: toggleKey (mặc định F1).
    /// </summary>
    public class TrafficOverlay : MonoBehaviour
    {
        public TrafficMetrics metrics;
        public TrafficLightController controller;
        public TrafficSim.World.TimeOfDay timeOfDay;
        public TrafficSim.World.Weather weather;
        public bool visible = true;
        public Key toggleKey = Key.F1;
        [Tooltip("Hàng chờ ứng với thanh đầy (xe)")] [Min(1)] public int queueBarMax = 30;
        [Tooltip("Hệ số phóng to thêm ngoài tự co giãn theo chiều cao màn hình")] [Range(0.5f, 3f)] public float scale = 1f;
        public Vector2 margin = new Vector2(16f, 16f);

        static readonly string[] DirName = { "Bắc", "Nam", "Đông", "Tây" };

        // bảng màu (tông tối, chữ sáng; màu đèn bão hòa vừa để dễ đọc trên nền tối)
        static readonly Color PanelBg = new Color(0.06f, 0.07f, 0.09f, 0.86f);
        static readonly Color RowAlt = new Color(1f, 1f, 1f, 0.035f);
        static readonly Color Divider = new Color(1f, 1f, 1f, 0.08f);
        static readonly Color TextMain = new Color(0.93f, 0.94f, 0.96f);
        static readonly Color TextDim = new Color(0.60f, 0.63f, 0.68f);
        static readonly Color BarBg = new Color(1f, 1f, 1f, 0.08f);
        static readonly Color GreenC = new Color(0.30f, 0.82f, 0.45f);
        static readonly Color YellowC = new Color(0.98f, 0.78f, 0.25f);
        static readonly Color RedC = new Color(0.95f, 0.33f, 0.31f);

        GUIStyle label, labelRight, header, pill;
        float builtFor = -1f;

        void Awake()
        {
            if (!metrics) metrics = FindFirstObjectByType<TrafficMetrics>();
            if (!controller) controller = FindFirstObjectByType<TrafficLightController>();
            if (!timeOfDay) timeOfDay = FindFirstObjectByType<TrafficSim.World.TimeOfDay>();
            if (!weather) weather = FindFirstObjectByType<TrafficSim.World.Weather>();
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb != null && kb[toggleKey].wasPressedThisFrame) visible = !visible;
        }

        void BuildStyles(float s)
        {
            builtFor = s;
            label = new GUIStyle(GUI.skin.label) { fontSize = Mathf.RoundToInt(13 * s), alignment = TextAnchor.MiddleLeft, richText = true, clipping = TextClipping.Clip };
            label.normal.textColor = TextMain;
            label.padding = new RectOffset(0, 0, 0, 0);
            labelRight = new GUIStyle(label) { alignment = TextAnchor.MiddleRight };
            header = new GUIStyle(label) { fontSize = Mathf.RoundToInt(15 * s), fontStyle = FontStyle.Bold };
            pill = new GUIStyle(label) { fontSize = Mathf.RoundToInt(13 * s), fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            pill.normal.textColor = new Color(0.05f, 0.06f, 0.07f);
        }

        static void Fill(Rect r, Color c)
        {
            var old = GUI.color; GUI.color = c;
            GUI.DrawTexture(r, Texture2D.whiteTexture);
            GUI.color = old;
        }

        static Color LightColor(LightState l) => l == LightState.Green ? GreenC : l == LightState.Yellow ? YellowC : RedC;

        static Color PhaseColor(Phase p) => p switch
        {
            Phase.NS_GREEN or Phase.EW_GREEN => GreenC,
            Phase.NS_YELLOW or Phase.EW_YELLOW => YellowC,
            _ => RedC,
        };

        static string Hex(Color c) => ColorUtility.ToHtmlStringRGB(c);

        void OnGUI()
        {
            if (!visible || !metrics || !controller) return;
            float s = Mathf.Clamp(Screen.height / 1080f, 0.75f, 2.5f) * scale;
            if (label == null || !Mathf.Approximately(builtFor, s)) BuildStyles(s);

            float pad = 14 * s, rowH = 26 * s, headH = 30 * s;
            // cột: hướng | đèn | hàng chờ (số + thanh) | chờ TB | đã qua | xe/h
            float[] col = { 58 * s, 22 * s, 120 * s, 64 * s, 58 * s, 64 * s };
            float tableW = 0; foreach (var c in col) tableW += c;
            float w = tableW + pad * 2;
            float h = pad + headH + 8 * s + rowH /*tiêu đề cột*/ + rowH * 4 + 8 * s + rowH /*tổng*/ + (timeOfDay || weather ? rowH : 0f) /*giờ, thời tiết*/ + pad;
            var panel = new Rect(margin.x * s, margin.y * s, w, h);
            Fill(panel, PanelBg);

            float x0 = panel.x + pad, y = panel.y + pad;

            // --- dòng đầu: pha đèn + còn lại + chế độ ---
            var phase = controller.CurrentPhase;
            string phaseName = phase.ToString().Replace('_', ' ');
            float pillW = 112 * s;
            var pr = new Rect(x0, y, pillW, headH);
            Fill(pr, PhaseColor(phase));
            GUI.Label(pr, phaseName, pill);
            float rem = controller.PhaseRemaining;
            string remTxt = float.IsInfinity(rem) ? "giữ pha" : $"còn {rem:F1}s";
            GUI.Label(new Rect(pr.xMax + 10 * s, y, 110 * s, headH), remTxt, header);
            string mode = controller.mode == ControlMode.Auto ? "AUTO" : "EXTERNAL";
            GUI.Label(new Rect(x0, y, tableW, headH),
                $"<color=#{Hex(TextDim)}>{mode}  ·  t = </color>{metrics.SimTime:F0}s", labelRight);
            y += headH + 8 * s;

            // --- tiêu đề cột ---
            string dim = Hex(TextDim);
            float cx = x0;
            string[] heads = { "Hướng", "", "Hàng chờ", "Chờ TB", "Đã qua", "Xe/h" };
            for (int i = 0; i < heads.Length; i++)
            {
                var r = new Rect(cx, y, col[i], rowH);
                GUI.Label(r, $"<color=#{dim}>{heads[i]}</color>", i >= 3 ? labelRight : label);
                cx += col[i];
            }
            y += rowH;
            Fill(new Rect(x0, y - 1, tableW, 1), Divider);

            // --- 4 hướng ---
            for (int k = 0; k < 4; k++)
            {
                var a = TrafficMetrics.Approaches[k];
                if (k % 2 == 1) Fill(new Rect(x0 - 6 * s, y, tableW + 12 * s, rowH), RowAlt);
                cx = x0;
                GUI.Label(new Rect(cx, y, col[0], rowH), DirName[k], label); cx += col[0];

                // chấm đèn
                float d = 10 * s;
                Fill(new Rect(cx + 2 * s, y + (rowH - d) / 2, d, d), LightColor(controller.GetLight(a)));
                cx += col[1];

                // hàng chờ: số + thanh
                int q = metrics.Queue(a);
                GUI.Label(new Rect(cx, y, 28 * s, rowH), q.ToString(), label);
                float bx = cx + 30 * s, bw = col[2] - 40 * s, bh = 6 * s;
                var bar = new Rect(bx, y + (rowH - bh) / 2, bw, bh);
                Fill(bar, BarBg);
                float frac = Mathf.Clamp01(q / (float)queueBarMax);
                Color qc = frac < 0.4f ? GreenC : frac < 0.75f ? YellowC : RedC;
                if (frac > 0f) Fill(new Rect(bar.x, bar.y, Mathf.Max(bh, bw * frac), bh), qc);
                cx += col[2];

                GUI.Label(new Rect(cx, y, col[3], rowH), $"{metrics.AvgWait(a):F1}s", labelRight); cx += col[3];
                GUI.Label(new Rect(cx, y, col[4], rowH), metrics.Throughput(a).ToString(), labelRight); cx += col[4];
                GUI.Label(new Rect(cx, y, col[5], rowH), metrics.RecentFlow(a).ToString("F0"), labelRight);
                y += rowH;
            }

            // --- tổng ---
            y += 4 * s;
            Fill(new Rect(x0, y, tableW, 1), Divider);
            y += 4 * s;
            int inScene = metrics.spawner ? metrics.spawner.Vehicles.Count : 0;
            GUI.Label(new Rect(x0, y, tableW, rowH),
                $"<color=#{dim}>Trong cảnh</color> {inScene}   <color=#{dim}>Chờ TB chung</color> {metrics.AvgWaitAll:F1}s   <color=#{dim}>Tổng qua</color> {metrics.ThroughputAll}",
                label);
            GUI.Label(new Rect(x0, y, tableW, rowH), $"<color=#{dim}>{toggleKey}</color>", labelRight);

            // --- giờ, thời tiết ---
            if (timeOfDay || weather)
            {
                y += rowH;
                string txt = "";
                if (timeOfDay)
                {
                    int hh = Mathf.FloorToInt(timeOfDay.hour), mm = Mathf.FloorToInt((timeOfDay.hour - hh) * 60f);
                    txt += $"<color=#{dim}>Giờ</color> {hh:00}:{mm:00}";
                    if (timeOfDay.speed > 0f) txt += $"<color=#{dim}> (x{timeOfDay.speed * 3600f:F0})</color>";
                }
                if (weather)
                    txt += $"   <color=#{dim}>Mưa</color> {weather.rain * 100f:F0}%   <color=#{dim}>Sương</color> {weather.fog * 100f:F0}%   <color=#{dim}>Mây</color> {weather.EffectiveClouds * 100f:F0}%";
                GUI.Label(new Rect(x0, y, tableW, rowH), txt, label);
            }
        }
    }
}
