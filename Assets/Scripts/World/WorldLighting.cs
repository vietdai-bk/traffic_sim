using System;
using System.Collections.Generic;
using TrafficSim.Vehicles;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace TrafficSim.World
{
    /// <summary>Material mặt đường đổi theo độ ướt (bản sao runtime, không sửa asset).</summary>
    [Serializable]
    public class WetSurface
    {
        public Material material;
        [Tooltip("Độ bóng khi ướt hoàn toàn")] [Range(0f, 1f)] public float wetSmoothness = 0.8f;
        [Tooltip("Hệ số màu khi ướt hoàn toàn (tối đi)")] [Range(0f, 1f)] public float wetDarken = 0.6f;
    }

    /// <summary>
    /// Áp TimeOfDay + Weather lên cảnh mỗi frame:
    /// - mặt trời (hướng, cường độ, màu, bóng), mặt trăng, bầu trời procedural, ánh sáng môi trường, phản xạ, sương mù;
    /// - đèn đường, cửa sổ nhà sáng đèn ban đêm, đèn pha/đèn hậu xe (bật ban đêm hoặc khi mưa/sương mù dày);
    /// - mặt đường ướt (tối và bóng hơn);
    /// - bù phơi sáng ban đêm như camera thật (volume runtime, không sửa profile gốc).
    /// Material được nhân bản lúc chạy nên asset trong project không bị đổi.
    /// Mọi thứ chỉ phụ thuộc giờ + thời tiết (không phụ thuộc thời gian thực) nên ảnh vẫn tất định ở chế độ sync.
    /// </summary>
    [DefaultExecutionOrder(-50)] // trước CameraCapture.LateUpdate
    public class WorldLighting : MonoBehaviour
    {
        public TimeOfDay timeOfDay;
        public Weather weather;
        public VehicleSpawner spawner;

        [Header("Mặt trời / mặt trăng")]
        public Light sun;
        public float sunIntensity = 1.6f;
        public Color sunNoonColor = new Color(1f, 0.95f, 0.88f);
        public Color sunLowColor = new Color(1f, 0.55f, 0.28f);
        [Range(0f, 1f)] public float sunShadowStrength = 0.85f;
        public float moonIntensity = 0.12f;
        public Color moonColor = new Color(0.62f, 0.72f, 1f);

        [Header("Bầu trời và môi trường")]
        public float skyDayExposure = 1.2f;
        public float skyNightExposure = 0.06f;
        public Color skyTint = new Color(0.55f, 0.65f, 0.8f);
        public Color skyOvercastTint = new Color(0.5f, 0.52f, 0.55f);
        [Tooltip("27 hệ số SH (r0..r8, g0..g8, b0..b8) của ánh sáng môi trường ban ngày, IntersectionBuilder lưu từ Editor. " +
                 "Bản build không có sẵn ambient probe lúc Awake (Unity tính từ skybox sau khi load), nên phải lưu sẵn để Editor và build giống nhau")]
        public float[] baseAmbientSH = new float[0];
        [Tooltip("Như trên, cho trời âm u (từ HDRI âm u). Trống = dùng baseAmbientSH tối đi")]
        public float[] overcastAmbientSH = new float[0];
        [Tooltip("Cubemap phản chiếu mặc định khi trời quang / âm u (đổi ở mây = 0.5)")]
        public Cubemap clearReflection, overcastReflection;
        [Header("Bầu trời HDRI (shader TrafficSim/SkyHDRI)")]
        public float skyHdriExposure = 1f;
        [Tooltip("Xoay HDRI quanh trục đứng (độ)")] public float skyRotation = 0f;
        public Color skyDuskTint = new Color(1f, 0.6f, 0.42f);
        public Color skyDuskGlow = new Color(1.2f, 0.5f, 0.2f);
        public float sunDiskIntensity = 30f;
        [Tooltip("Ánh sáng môi trường ban đêm (cộng thêm)")] public Color nightAmbient = new Color(0.035f, 0.045f, 0.075f);
        public Color fogDayColor = new Color(0.72f, 0.77f, 0.82f);
        public Color fogOvercastColor = new Color(0.58f, 0.6f, 0.62f);
        public Color fogNightColor = new Color(0.035f, 0.04f, 0.055f);
        [Tooltip("Sương mù (bắt đầu, hết) khi fog = 0 (m)")] public Vector2 fogClear = new Vector2(120f, 450f);
        [Tooltip("Sương mù (bắt đầu, hết) khi fog = 1 (m). Nội suy theo thang log")] public Vector2 fogDense = new Vector2(1f, 25f);

        [Header("Phơi sáng (như camera tự chỉnh)")]
        [Tooltip("EV cộng thêm khi đêm hoàn toàn")] public float nightExposureBoost = 1.3f;
        [Tooltip("EV cộng thêm khi trời âm u hoàn toàn (ban ngày)")] public float overcastExposureBoost = 0.35f;

        [Header("Đèn đường")]
        public List<Light> streetLights = new List<Light>();
        public List<Renderer> streetLampHeads = new List<Renderer>();
        public float streetLightIntensity = 90f;
        public Color streetLightColor = new Color(1f, 0.83f, 0.6f);
        public float lampHeadEmission = 4f;

        [Header("Cửa sổ nhà")]
        [Tooltip("Material có _EmissionMap = cửa sổ sáng đèn; emission được bật ban đêm")]
        public List<Material> windowMaterials = new List<Material>();
        public Color windowColor = new Color(1f, 0.82f, 0.55f);
        public float windowIntensity = 1.2f;

        [Header("Mặt đường ướt")]
        public List<WetSurface> wetSurfaces = new List<WetSurface>();

        [Header("Đèn xe")]
        [Tooltip("Gắn đèn pha/đèn hậu cho từng xe. Scene mobile tắt để bớt draw call")] public bool vehicleLights = true;
        public Material headlightGlow;
        public Material taillightGlow;
        public Color headlightColor = new Color(1f, 0.95f, 0.85f);
        public float headlightEmission = 2.5f;
        public float taillightEmission = 2f;
        public float headlightIntensity = 30f;
        public float headlightRange = 32f;
        [Tooltip("Bật đèn xe khi sương mù hiệu dụng vượt ngưỡng này hoặc mưa vượt rainLightsOn")] public float fogLightsOn = 0.45f;
        public float rainLightsOn = 0.55f;

        public float Daylight { get; private set; } = 1f;
        public bool VehicleLightsOn { get; private set; }

        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int EmissionId = Shader.PropertyToID("_EmissionColor");
        static readonly int SmoothnessId = Shader.PropertyToID("_Smoothness");

        Light moon;
        Material sky;
        SphericalHarmonicsL2 baseAmbient, overcastAmbient;
        bool hasOvercastAmbient;
        static readonly int CubeClearId = Shader.PropertyToID("_CubeClear");
        float baseReflection;
        ColorAdjustments exposure;
        float basePostExposure;
        readonly List<(Material clone, Color baseColor, float smooth, WetSurface cfg)> wetClones = new List<(Material, Color, float, WetSurface)>();
        readonly List<Material> windowClones = new List<Material>();
        MaterialPropertyBlock mpb;
        Mesh cube;

        class Rig { public Light spot; public Renderer[] heads, tails; }
        readonly Dictionary<Vehicle, Rig> rigs = new Dictionary<Vehicle, Rig>();
        bool rigsOn;

        // ---------- vòng đời ----------

        void Awake()
        {
            if (!timeOfDay) timeOfDay = FindFirstObjectByType<TimeOfDay>();
            if (!weather) weather = FindFirstObjectByType<Weather>();
            if (!spawner) spawner = FindFirstObjectByType<VehicleSpawner>();
            if (!sun) sun = RenderSettings.sun;

            baseAmbient = LoadAmbient(baseAmbientSH, out bool stored);
            if (!stored) baseAmbient = RenderSettings.ambientProbe;
            overcastAmbient = LoadAmbient(overcastAmbientSH, out hasOvercastAmbient);
            baseReflection = RenderSettings.reflectionIntensity;
            if (RenderSettings.skybox) { sky = new Material(RenderSettings.skybox) { name = "Sky (runtime)" }; RenderSettings.skybox = sky; }
            if (sun) RenderSettings.sun = sun;

            var moonGo = new GameObject("Moon");
            moonGo.transform.SetParent(transform, false);
            moon = moonGo.AddComponent<Light>();
            moon.type = LightType.Directional;
            moon.shadows = LightShadows.None;
            moon.color = moonColor;
            moon.transform.rotation = Quaternion.LookRotation(-new Vector3(-0.4f, 0.75f, 0.5f).normalized);

            CloneMaterials();
            CreateExposureVolume();

            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube = go.GetComponent<MeshFilter>().sharedMesh;
            Destroy(go);
        }

        void OnEnable()
        {
            if (!spawner) return;
            spawner.OnVehicleSpawned += AttachRig;
            spawner.OnVehicleExited += DetachRig;
            spawner.OnReset += ClearRigs;
        }

        void OnDisable()
        {
            if (!spawner) return;
            spawner.OnVehicleSpawned -= AttachRig;
            spawner.OnVehicleExited -= DetachRig;
            spawner.OnReset -= ClearRigs;
        }

        void Start()
        {
            // xe sinh trước khi WorldLighting kịp đăng ký (thứ tự Awake)
            if (spawner) foreach (var v in spawner.Vehicles) if (v && !rigs.ContainsKey(v)) AttachRig(v);
            Apply();
        }

        void LateUpdate() => Apply();

        // ---------- áp dụng ----------

        /// <summary>Tính lại toàn bộ ánh sáng từ giờ + thời tiết hiện tại. SimServer gọi trực tiếp trước khi chụp ở chế độ sync.</summary>
        public void Apply()
        {
            if (!timeOfDay) return;
            float elev = timeOfDay.SunElevation;
            float day = timeOfDay.Daylight;
            Daylight = day;
            float clouds = weather ? weather.EffectiveClouds : 0f;
            float fog = weather ? weather.EffectiveFog : 0f;
            float wet = weather ? weather.EffectiveWetness : 0f;
            float rain = weather ? weather.rain : 0f;

            // Mặt trời: luôn bật (là main light, quyết định màu trời procedural), cường độ về ~0 khi lặn
            if (sun)
            {
                var dir = timeOfDay.SunDirection;
                sun.transform.rotation = Quaternion.LookRotation(-dir, Vector3.up);
                float up = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1f, 12f, elev));
                sun.intensity = Mathf.Max(1e-4f, sunIntensity * up * Mathf.Lerp(1f, 0.2f, clouds));
                sun.color = Color.Lerp(sunLowColor, sunNoonColor, Mathf.InverseLerp(2f, 35f, elev));
                sun.shadows = up > 0.01f ? LightShadows.Soft : LightShadows.None;
                sun.shadowStrength = sunShadowStrength * Mathf.Lerp(1f, 0.15f, clouds);
            }
            // Mặt trăng: ánh sáng xanh mờ ban đêm, không bóng (một directional phụ)
            float night = 1f - day;
            moon.intensity = moonIntensity * night * Mathf.Clamp01(1f - clouds * 1.25f); // mây dày che hẳn trăng
            moon.enabled = moon.intensity > 1e-3f;

            // Ánh sáng môi trường: SH ban ngày (trời quang ↔ âm u theo mây) nhân theo ngày/đêm, cộng ánh sáng đêm
            var dayAmb = hasOvercastAmbient ? baseAmbient * (1f - clouds) + overcastAmbient * (clouds * 0.75f) : baseAmbient * Mathf.Lerp(1f, 0.75f, clouds);
            var amb = dayAmb * day;
            amb.AddAmbientLight(nightAmbient * night);
            RenderSettings.ambientProbe = amb;
            RenderSettings.reflectionIntensity = baseReflection * Mathf.Lerp(0.04f, 1f, day) * Mathf.Lerp(1f, 0.6f, clouds);
            if (clearReflection && overcastReflection)
            {
                var want = clouds >= 0.5f ? overcastReflection : clearReflection;
                if (RenderSettings.customReflectionTexture != want) RenderSettings.customReflectionTexture = want;
            }

            // Sương mù
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            // nội suy log: fog 0.3 → hết ~190 m, 0.5 → ~95 m, 0.8 → ~45 m
            RenderSettings.fogStartDistance = Mathf.Exp(Mathf.Lerp(Mathf.Log(fogClear.x), Mathf.Log(fogDense.x), fog));
            RenderSettings.fogEndDistance = Mathf.Exp(Mathf.Lerp(Mathf.Log(fogClear.y), Mathf.Log(fogDense.y), fog));
            var fogDay = Color.Lerp(fogDayColor, fogOvercastColor, Mathf.Max(clouds, fog));
            RenderSettings.fogColor = Color.Lerp(fogNightColor, fogDay, day);

            // Bầu trời (sau sương mù vì skybox HDRI hòa vào màu sương)
            if (sky) ApplySky(elev, day, clouds, fog);

            // Phơi sáng
            if (exposure) exposure.postExposure.value = basePostExposure + nightExposureBoost * night + overcastExposureBoost * clouds * day;

            // Đèn đường + cửa sổ: bật dần khi mặt trời xuống thấp
            float lamps = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(TimeOfDay.LightsOnElevation - 6f, TimeOfDay.LightsOnElevation, elev));
            lamps = Mathf.Max(lamps, clouds > 0.9f && fog > 0.5f ? 0.6f : 0f);
            ApplyStreetLights(lamps);
            foreach (var m in windowClones) m.SetColor(EmissionId, windowColor * (windowIntensity * lamps));

            // Mặt đường ướt
            foreach (var w in wetClones)
            {
                w.clone.SetFloat(SmoothnessId, Mathf.Lerp(w.smooth, w.cfg.wetSmoothness, wet));
                var c = w.baseColor * Mathf.Lerp(1f, w.cfg.wetDarken, wet);
                c.a = w.baseColor.a;
                w.clone.SetColor(BaseColorId, c);
            }

            // Đèn xe
            bool vOn = lamps > 0.3f || fog >= fogLightsOn || rain >= rainLightsOn;
            if (vOn != rigsOn) { rigsOn = vOn; foreach (var r in rigs.Values) SetRig(r, vOn); }
            VehicleLightsOn = vOn;
        }

        void ApplySky(float elev, float day, float clouds, float fog)
        {
            if (sky.HasProperty(CubeClearId))
            {
                // HDRI: sáng dần từ lúc mặt trời -8° tới 10°, nhuộm cam khi thấp, đêm hẳn khi dưới -12°
                float bright = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-8f, 10f, elev));
                var tint = Color.Lerp(skyDuskTint, Color.white, Mathf.InverseLerp(0f, 25f, elev)) * Mathf.Lerp(0.08f, 1f, bright);
                sky.SetColor("_Tint", tint);
                sky.SetFloat("_Overcast", clouds);
                sky.SetFloat("_Exposure", skyHdriExposure * Mathf.Lerp(1f, 0.55f, clouds));
                sky.SetFloat("_Rotation", skyRotation);
                float glow = Mathf.Exp(-(elev / 7f) * (elev / 7f)) * (1f - clouds * 0.8f);
                sky.SetColor("_HorizonGlow", skyDuskGlow * glow);
                sky.SetFloat("_NightMix", 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-12f, -2f, elev)));
                sky.SetVector("_SunDir", timeOfDay.SunDirection);
                float up = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-1f, 6f, elev));
                sky.SetColor("_SunColor", (sun ? sun.color : Color.white) * (sunDiskIntensity * up * (1f - clouds)));
                sky.SetColor("_SkyFogColor", RenderSettings.fogColor);
                sky.SetFloat("_SkyFog", Mathf.SmoothStep(0f, 0.95f, Mathf.InverseLerp(0.15f, 0.9f, fog)));
            }
            else
            {
                // Skybox/Procedural (dự phòng khi không có HDRI)
                sky.SetFloat("_Exposure", Mathf.Lerp(skyNightExposure, skyDayExposure, day) * Mathf.Lerp(1f, 0.7f, clouds));
                sky.SetColor("_SkyTint", Color.Lerp(skyTint, skyOvercastTint, clouds));
                sky.SetFloat("_AtmosphereThickness", Mathf.Lerp(0.9f, 2.2f, clouds));
            }
        }

        void ApplyStreetLights(float k)
        {
            mpb ??= new MaterialPropertyBlock();
            foreach (var l in streetLights)
            {
                if (!l) continue;
                l.enabled = k > 0.01f;
                l.intensity = streetLightIntensity * k;
                l.color = streetLightColor;
            }
            foreach (var r in streetLampHeads)
            {
                if (!r) continue;
                r.GetPropertyBlock(mpb);
                mpb.SetColor(EmissionId, streetLightColor * (lampHeadEmission * k));
                r.SetPropertyBlock(mpb);
            }
        }

        public static float[] SaveAmbient(SphericalHarmonicsL2 sh)
        {
            var a = new float[27];
            for (int c = 0; c < 3; c++) for (int i = 0; i < 9; i++) a[c * 9 + i] = sh[c, i];
            return a;
        }

        static SphericalHarmonicsL2 LoadAmbient(float[] a, out bool ok)
        {
            var sh = new SphericalHarmonicsL2();
            ok = a != null && a.Length == 27 && Array.Exists(a, v => v != 0f);
            if (ok) for (int c = 0; c < 3; c++) for (int i = 0; i < 9; i++) sh[c, i] = a[c * 9 + i];
            return sh;
        }

        // ---------- material runtime ----------

        void CloneMaterials()
        {
            var map = new Dictionary<Material, Material>();
            foreach (var w in wetSurfaces)
            {
                if (w?.material == null || map.ContainsKey(w.material)) continue;
                var c = new Material(w.material) { name = w.material.name + " (wet)" };
                map[w.material] = c;
                wetClones.Add((c, w.material.GetColor(BaseColorId), w.material.GetFloat(SmoothnessId), w));
            }
            foreach (var m in windowMaterials)
            {
                if (!m || map.ContainsKey(m)) continue;
                var c = new Material(m) { name = m.name + " (night)" };
                c.EnableKeyword("_EMISSION");
                c.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
                map[m] = c;
                windowClones.Add(c);
            }
            if (map.Count == 0) return;
            // thay trên mọi renderer đang dùng material gốc
            foreach (var r in FindObjectsByType<Renderer>(FindObjectsSortMode.None))
            {
                var arr = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < arr.Length; i++)
                    if (arr[i] && map.TryGetValue(arr[i], out var clone)) { arr[i] = clone; changed = true; }
                if (changed) r.sharedMaterials = arr;
            }
        }

        void CreateExposureVolume()
        {
            // postExposure gốc lấy từ volume toàn cục đang có
            foreach (var v in FindObjectsByType<Volume>(FindObjectsSortMode.None))
                if (v.isGlobal && v.sharedProfile && v.sharedProfile.TryGet(out ColorAdjustments ca) && ca.postExposure.overrideState)
                { basePostExposure = ca.postExposure.value; break; }

            var go = new GameObject("Exposure (runtime)");
            go.transform.SetParent(transform, false);
            var vol = go.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.priority = 50f;
            var profile = ScriptableObject.CreateInstance<VolumeProfile>();
            exposure = profile.Add<ColorAdjustments>(false);
            exposure.postExposure.overrideState = true;
            exposure.postExposure.value = basePostExposure;
            vol.profile = profile;
        }

        // ---------- đèn xe ----------

        void AttachRig(Vehicle v)
        {
            if (!vehicleLights || !v || rigs.ContainsKey(v) || !cube) return;
            var t = v.type;
            bool bike = t.kind == VehicleKind.Motorbike;
            bool big = t.kind == VehicleKind.Bus || t.kind == VehicleKind.Truck;
            float L = t.length, W = t.width, H = t.height;
            float headY = bike ? 1.0f : Mathf.Clamp(H * 0.42f, 0.6f, big ? 1.0f : 0.8f);
            float tailY = bike ? 0.8f : Mathf.Clamp(H * 0.48f, 0.75f, big ? 1.2f : 0.95f);
            float hz = L * 0.5f - (bike ? 0.3f : 0.02f);
            float tz = -L * 0.5f + (bike ? 0.1f : 0.02f);

            var root = new GameObject("Lights").transform;
            root.SetParent(v.transform, false);
            var rig = new Rig();
            if (bike)
            {
                rig.heads = new[] { Glow(root, headlightGlow, new Vector3(0, headY, hz), new Vector3(0.14f, 0.1f, 0.06f)) };
                rig.tails = new[] { Glow(root, taillightGlow, new Vector3(0, tailY, tz), new Vector3(0.12f, 0.06f, 0.05f)) };
            }
            else
            {
                float hx = W * 0.5f - (big ? 0.35f : 0.28f);
                var hs = new Vector3(big ? 0.3f : 0.26f, 0.11f, 0.08f);
                var ts = new Vector3(0.22f, big ? 0.18f : 0.1f, 0.06f);
                rig.heads = new[] { Glow(root, headlightGlow, new Vector3(-hx, headY, hz), hs), Glow(root, headlightGlow, new Vector3(hx, headY, hz), hs) };
                rig.tails = new[] { Glow(root, taillightGlow, new Vector3(-hx, tailY, tz), ts), Glow(root, taillightGlow, new Vector3(hx, tailY, tz), ts) };
            }
            var spotGo = new GameObject("Headlight");
            spotGo.transform.SetParent(root, false);
            spotGo.transform.localPosition = new Vector3(0f, headY, hz + 0.15f);
            spotGo.transform.localRotation = Quaternion.Euler(9f, 0f, 0f);
            rig.spot = spotGo.AddComponent<Light>();
            rig.spot.type = LightType.Spot;
            rig.spot.shadows = LightShadows.None;
            rig.spot.color = headlightColor;
            rig.spot.spotAngle = bike ? 55f : 75f;
            rig.spot.innerSpotAngle = bike ? 25f : 40f;
            rig.spot.range = bike ? headlightRange * 0.65f : headlightRange;
            rig.spot.intensity = bike ? headlightIntensity * 0.45f : headlightIntensity;
            rigs[v] = rig;
            SetRig(rig, rigsOn);
        }

        Renderer Glow(Transform parent, Material mat, Vector3 pos, Vector3 size)
        {
            var go = new GameObject("Glow");
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localScale = size;
            go.AddComponent<MeshFilter>().sharedMesh = cube;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            r.shadowCastingMode = ShadowCastingMode.Off;
            return r;
        }

        void SetRig(Rig r, bool on)
        {
            mpb ??= new MaterialPropertyBlock();
            if (r.spot) r.spot.enabled = on;
            foreach (var h in r.heads)
            {
                if (!h) continue;
                h.GetPropertyBlock(mpb);
                mpb.SetColor(EmissionId, on ? headlightColor * headlightEmission : Color.black);
                h.SetPropertyBlock(mpb);
            }
            foreach (var t in r.tails)
            {
                if (!t) continue;
                t.GetPropertyBlock(mpb);
                mpb.SetColor(EmissionId, on ? new Color(1f, 0.04f, 0.02f) * taillightEmission : Color.black);
                t.SetPropertyBlock(mpb);
            }
        }

        void DetachRig(Vehicle v) => rigs.Remove(v);
        void ClearRigs() => rigs.Clear();
    }
}
