using System;
using System.Collections.Generic;
using UnityEngine;

namespace TrafficSim.World
{
    /// <summary>
    /// Thời tiết: mưa, sương mù, mây và độ ướt mặt đường (đều trong [0, 1]).
    /// Mưa gồm nhiều ParticleSystem, seed cố định:
    /// - một vùng thưa phủ cả ngã tư (rainArea);
    /// - một vùng dày ngay trước mỗi camera trong `focus` (hạt gần camera mới thấy rõ trên ảnh).
    /// Realtime: hệ hạt tự chạy. Sync (autoTick = false): hạt chỉ rơi khi SimServer gọi Tick(dt),
    /// nên ảnh tất định và đứng yên khi không step.
    /// WorldLighting đọc các giá trị Effective* để chỉnh ánh sáng, sương mù, vật liệu mặt đường.
    /// </summary>
    public class Weather : MonoBehaviour
    {
        [Header("Thông số (0..1)")]
        [Range(0f, 1f)] public float rain = 0f;
        [Range(0f, 1f)] public float fog = 0f;
        [Tooltip("Mây che (trời âm u). Khi mưa, mây tối thiểu = 0.9 * rain")] [Range(0f, 1f)] public float clouds = 0f;
        [Tooltip("Độ ướt mặt đường. < 0 = tự theo mưa")] [Range(-1f, 1f)] public float wetness = -1f;

        [Header("Mưa")]
        [Tooltip("Material hạt mưa (URP Particles/Unlit, trong suốt). IntersectionBuilder tạo sẵn")]
        public Material rainMaterial;
        [Tooltip("Vùng mưa thưa phủ cả cảnh (m), tâm ở gốc tọa độ")] public Vector2 rainArea = new Vector2(130f, 130f);
        public float rainHeight = 22f;
        [Tooltip("Số hạt tối đa của vùng thưa khi rain = 1")] public int maxDrops = 15000;
        [Tooltip("Các camera cần thấy mưa rõ: mỗi camera có một vùng mưa dày ngay phía trước")]
        public List<Transform> focus = new List<Transform>();
        [Tooltip("Kích thước vùng mưa dày trước camera (ngang, sâu) (m)")] public Vector2 focusArea = new Vector2(26f, 34f);
        [Tooltip("Vùng dày bắt đầu cách camera chừng này theo hướng nhìn (m): hạt sát ống kính thành vệt khổng lồ")] public float focusNear = 4f;
        [Tooltip("Số hạt tối đa mỗi vùng dày khi rain = 1")] public int focusDrops = 3000;
        [Tooltip("Vận tốc rơi (m/s)")] public float dropSpeed = 10f;
        [Tooltip("Gió (m/s) theo X, Z: làm hạt mưa rơi xiên")] public Vector2 wind = new Vector2(1.2f, 0.4f);
        public Vector2 dropSize = new Vector2(0.01f, 0.02f);
        [Tooltip("Độ dài vệt = vận tốc x hệ số này")] public float streakScale = 0.045f;
        public Color dropColor = new Color(0.82f, 0.85f, 0.9f, 0.4f);
        public int seed = 1234;

        [Tooltip("Tự chạy hệ hạt theo thời gian thực. SimServer tắt ở chế độ sync và gọi Tick(dt)")]
        public bool autoTick = true;

        public float EffectiveClouds => Mathf.Max(clouds, rain * 0.9f);
        public float EffectiveFog => Mathf.Max(fog, rain * 0.3f);
        public float EffectiveWetness => wetness >= 0f ? wetness : Mathf.Clamp01(rain * 1.5f);

        public static readonly string[] PresetNames = { "clear", "cloudy", "light_rain", "rain", "storm", "fog" };

        readonly List<(ParticleSystem ps, int max)> systems = new List<(ParticleSystem, int)>();
        float appliedRain = -1f;
        bool appliedAuto;

        float Life => rainHeight / Mathf.Max(1f, dropSpeed);

        void Start()
        {
            BuildSystems();
            ResetParticles(seed);
        }

        void Update()
        {
            if (systems.Count == 0) return;
            if (!Mathf.Approximately(appliedRain, rain) || appliedAuto != autoTick) ApplyRain();
        }

        /// <summary>Đặt theo preset: clear, cloudy, light_rain, rain, storm, fog.</summary>
        public bool ApplyPreset(string name)
        {
            switch ((name ?? "").Trim().ToLowerInvariant())
            {
                case "clear": Set(0f, 0f, 0f); break;
                case "cloudy": Set(0f, 0.05f, 0.75f); break;
                case "light_rain": Set(0.3f, 0.1f, 0.7f); break;
                case "rain": Set(0.65f, 0.2f, 0.9f); break;
                case "storm": Set(1f, 0.35f, 1f); break;
                case "fog": Set(0f, 0.8f, 0.5f); break;
                default: return false;
            }
            wetness = -1f;
            return true;
        }

        /// <summary>
        /// Đặt thời tiết. Nếu lượng mưa đổi, hệ hạt được chạy lại ngay tới trạng thái ổn định của lượng mưa mới
        /// (không còn hạt sót từ trận mưa trước, ảnh chụp ngay sau lệnh đã đúng thời tiết; vẫn tất định theo seed).
        /// </summary>
        public void Set(float rainV, float fogV, float cloudsV)
        {
            float old = rain;
            rain = Mathf.Clamp01(rainV);
            fog = Mathf.Clamp01(fogV);
            clouds = Mathf.Clamp01(cloudsV);
            if (systems.Count > 0 && !Mathf.Approximately(old, rain)) ResetParticles(seed);
        }

        /// <summary>Chạy hệ hạt thêm dt giây (chế độ sync).</summary>
        public void Tick(float dt)
        {
            if (systems.Count == 0 || autoTick || dt <= 0f) return;
            if (!Mathf.Approximately(appliedRain, rain)) ApplyRain();
            foreach (var (ps, _) in systems) ps.Simulate(dt, true, false, false);
        }

        /// <summary>Xóa hạt cũ, đặt seed rồi cho mưa rơi sẵn đủ một lượt để không bắt đầu từ trời trống.</summary>
        public void ResetParticles(int newSeed)
        {
            seed = newSeed;
            ApplyRain();
            for (int i = 0; i < systems.Count; i++)
            {
                var ps = systems[i].ps;
                ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                ps.randomSeed = (uint)(seed * 31 + i * 7919);
                ps.Simulate(Life + 0.2f, true, true, false);
                if (autoTick) ps.Play(true);
            }
        }

        void ApplyRain()
        {
            appliedRain = rain;
            appliedAuto = autoTick;
            foreach (var (ps, max) in systems)
            {
                var em = ps.emission;
                em.rateOverTime = rain * max / Life;
                if (autoTick && !ps.isPlaying) ps.Play(true);
                if (!autoTick && ps.isPlaying) ps.Pause(true);
            }
        }

        void BuildSystems()
        {
            if (systems.Count > 0) return;
            if (!rainMaterial) Debug.LogWarning("[Weather] Chưa gán rainMaterial (chạy lại TrafficSim/Build Intersection)");
            // vùng thưa phủ cả cảnh
            systems.Add((Create("Rain", new Vector3(0f, rainHeight * 0.5f, 0f), Quaternion.identity,
                new Vector3(rainArea.x, rainHeight, rainArea.y), maxDrops), maxDrops));
            // vùng dày trước từng camera, xoay theo hướng nhìn (chỉ lấy góc ngang)
            foreach (var f in focus)
            {
                if (!f) continue;
                var (center, rot) = FocusPose(f);
                systems.Add((Create("Rain_" + f.name, center, rot,
                    new Vector3(focusArea.x, rainHeight, focusArea.y), focusDrops), focusDrops));
            }
        }

        (Vector3, Quaternion) FocusPose(Transform f)
        {
            var fwd = f.forward; fwd.y = 0f;
            float ahead = focusNear + focusArea.y * 0.5f;
            if (fwd.sqrMagnitude < 1e-4f) { fwd = f.up; fwd.y = 0f; ahead = 0f; } // nhìn thẳng xuống: vùng dày ngay dưới camera
            fwd.Normalize();
            var center = f.position + fwd * ahead;
            center.y = rainHeight * 0.5f;
            return (center, Quaternion.LookRotation(fwd, Vector3.up));
        }

        /// <summary>Camera đổi góc nhìn: dời vùng mưa dày theo, rồi cho mưa rơi lại tới trạng thái ổn định.</summary>
        public void RefreshFocus()
        {
            if (systems.Count == 0) return;
            int i = 1; // systems[0] là vùng thưa, sau đó theo đúng thứ tự focus (bỏ qua phần tử null)
            foreach (var f in focus)
            {
                if (!f) continue;
                var (center, rot) = FocusPose(f);
                systems[i++].ps.transform.SetPositionAndRotation(center, rot);
            }
            ResetParticles(seed);
        }

        ParticleSystem Create(string name, Vector3 pos, Quaternion rot, Vector3 box, int max)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            go.transform.SetPositionAndRotation(pos, rot);
            var ps = go.AddComponent<ParticleSystem>();
            ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
            ps.useAutoRandomSeed = false;

            var main = ps.main;
            main.duration = 10f;
            main.loop = true;
            main.playOnAwake = false;
            main.startLifetime = Life;
            main.startSpeed = 0f;
            main.startSize = new ParticleSystem.MinMaxCurve(dropSize.x, dropSize.y);
            main.startColor = dropColor;
            main.simulationSpace = ParticleSystemSimulationSpace.World;
            main.maxParticles = max;

            var shape = ps.shape;
            shape.enabled = true;
            shape.shapeType = ParticleSystemShapeType.Box;
            shape.scale = box;

            var vel = ps.velocityOverLifetime;
            vel.enabled = true;
            vel.space = ParticleSystemSimulationSpace.World;
            vel.x = new ParticleSystem.MinMaxCurve(wind.x * 0.8f, wind.x * 1.2f);
            vel.y = new ParticleSystem.MinMaxCurve(-dropSpeed * 1.1f, -dropSpeed * 0.9f);
            vel.z = new ParticleSystem.MinMaxCurve(wind.y * 0.8f, wind.y * 1.2f);

            var r = go.GetComponent<ParticleSystemRenderer>();
            r.renderMode = ParticleSystemRenderMode.Stretch;
            r.velocityScale = streakScale;
            r.lengthScale = 1f;
            r.sharedMaterial = rainMaterial;
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.sortMode = ParticleSystemSortMode.None;
            r.maxParticleSize = 0.03f;
            return ps;
        }

        public static string Describe(Weather w) =>
            w ? FormattableString.Invariant($"rain={w.rain:F2} fog={w.fog:F2} clouds={w.clouds:F2} wet={w.EffectiveWetness:F2}") : "-";
    }
}
