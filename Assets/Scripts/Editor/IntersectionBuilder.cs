using System.Collections.Generic;
using TrafficSim.CameraSystem;
using TrafficSim.Server;
using TrafficSim.Traffic;
using TrafficSim.Vehicles;
using TrafficSim.World;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace TrafficSim.EditorTools
{
    /// <summary>
    /// Sinh hình học ngã tư 4 hướng từ IntersectionConfig. Chạy lại được bất cứ lúc nào:
    /// object gốc "Intersection" cũ sẽ bị xóa và dựng lại.
    /// Quy ước: Z+ = Bắc, X+ = Đông, đi bên phải.
    /// </summary>
    public static class IntersectionBuilder
    {
        const string ScenePath = "Assets/Scenes/Intersection.unity";
        const string ConfigPath = "Assets/Settings/IntersectionConfig.asset";
        const string MatDir = "Assets/Materials";
        const string RootName = "Intersection";

        // Hướng nhánh (vector từ tâm ra ngoài)
        static readonly (string name, Vector3 dir)[] Arms =
        {
            ("N", Vector3.forward), ("S", Vector3.back), ("E", Vector3.right), ("W", Vector3.left)
        };

        static Dictionary<string, Material> mats;
        static TrafficLightController controller;
        static Light sunLight;
        static SkyBuilder.Result hdriSky;
        static readonly List<Light> streetLights = new List<Light>();
        static readonly List<Renderer> streetLampHeads = new List<Renderer>();

        [MenuItem("TrafficSim/Build Intersection")]
        public static void Build()
        {
            var cfg = LoadOrCreateConfig();
            cfgForShutters = cfg;
            streetLights.Clear();
            streetLampHeads.Clear();
            CreateMaterials();
            OpenOrCreateScene();

            var old = GameObject.Find(RootName);
            if (old) Object.DestroyImmediate(old);
            var root = new GameObject(RootName).transform;
            controller = new GameObject("TrafficLightController").AddComponent<TrafficLightController>();
            controller.transform.SetParent(root, false);

            EnsureEnvironment();
            BuildGround(cfg, root);
            BuildRoads(cfg, root);
            BuildMarkings(cfg, root);
            BuildSidewalks(cfg, root);
            BuildPolesAndCameras(cfg, root);
            BuildTraffic(cfg, root);
            BuildServer(cfg, root);
            CreateTreeMeshes(cfg.sceneSeed);
            BuildScenery(cfg, root);
            BuildWorld(cfg, root);

            var scene = SceneManager.GetActiveScene();
            EditorSceneManager.MarkSceneDirty(scene);
            EditorSceneManager.SaveScene(scene, ScenePath);
            AddSceneToBuild();
            Debug.Log($"[IntersectionBuilder] Built intersection: lanesIn={cfg.lanesIn}, lanesOut={cfg.lanesOut}, " +
                      $"laneWidth={cfg.laneWidth}, boxHalf={cfg.BoxHalf}, armLength={cfg.armLength}. Saved {ScenePath}");
        }

        // ---------- setup ----------
        static IntersectionConfig LoadOrCreateConfig()
        {
            var cfg = AssetDatabase.LoadAssetAtPath<IntersectionConfig>(ConfigPath);
            if (cfg) return cfg;
            cfg = ScriptableObject.CreateInstance<IntersectionConfig>();
            AssetDatabase.CreateAsset(cfg, ConfigPath);
            AssetDatabase.SaveAssets();
            return cfg;
        }

        static void OpenOrCreateScene()
        {
            var active = SceneManager.GetActiveScene();
            if (active.path == ScenePath) return;
            EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();
            if (System.IO.File.Exists(ScenePath))
                EditorSceneManager.OpenScene(ScenePath);
            else
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        static void EnsureEnvironment()
        {
            // tìm theo tên: cảnh còn có đèn đường, mặt trăng... cũng là Light
            var lightGo = GameObject.Find("Directional Light");
            var light = lightGo ? lightGo.GetComponent<Light>() : null;
            if (!light)
            {
                light = new GameObject("Directional Light").AddComponent<Light>();
                light.type = LightType.Directional;
            }
            sunLight = light;
            light.intensity = 1.6f;
            light.color = new Color(1f, 0.95f, 0.88f);
            light.shadows = LightShadows.Soft;
            light.shadowStrength = 0.85f;
            light.transform.rotation = Quaternion.Euler(48f, -35f, 0f);

            var mainGo = GameObject.Find("Main Camera");
            if (!mainGo)
            {
                mainGo = new GameObject("Main Camera") { tag = "MainCamera" };
                mainGo.AddComponent<Camera>();
                mainGo.AddComponent<AudioListener>();
            }
            // Góc nhìn tổng quan: trên trục nhánh Nam (không bị nhà che), nhìn chéo xuống tâm ngã tư
            mainGo.transform.position = new Vector3(0f, 30f, -52f);
            mainGo.transform.LookAt(new Vector3(0f, 0f, 6f));
            var mainCam = mainGo.GetComponent<Camera>();
            mainCam.fieldOfView = 55f;
            mainCam.farClipPlane = 500f;
            SetupCameraData(mainGo.GetComponent<Camera>());

            // Bầu trời procedural + ánh sáng môi trường từ bầu trời + sương mù nhẹ
            string skyPath = $"{MatDir}/Sky.mat";
            var sky = AssetDatabase.LoadAssetAtPath<Material>(skyPath);
            if (!sky) { sky = new Material(Shader.Find("Skybox/Procedural")); AssetDatabase.CreateAsset(sky, skyPath); }
            sky.SetFloat("_SunSize", 0.04f);
            sky.SetFloat("_AtmosphereThickness", 0.9f);
            sky.SetColor("_SkyTint", new Color(0.55f, 0.65f, 0.8f));
            sky.SetColor("_GroundColor", new Color(0.4f, 0.4f, 0.38f));
            sky.SetFloat("_Exposure", 1.2f);
            RenderSettings.skybox = sky;
            // Bầu trời HDRI (nếu có file nguồn): skybox + phản chiếu mặc định; procedural ở trên làm dự phòng
            hdriSky = SkyBuilder.Ensure();
            if (hdriSky != null)
            {
                RenderSettings.skybox = hdriSky.sky;
                RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
                RenderSettings.customReflectionTexture = hdriSky.clear;
            }
            else RenderSettings.defaultReflectionMode = DefaultReflectionMode.Skybox;
            RenderSettings.sun = light;
            RenderSettings.ambientMode = AmbientMode.Skybox;
            RenderSettings.ambientIntensity = 1f;
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = 120f;
            RenderSettings.fogEndDistance = 450f;
            RenderSettings.fogColor = new Color(0.72f, 0.77f, 0.82f);
            DynamicGI.UpdateEnvironment();

            // Post-processing: ACES, bloom nhẹ, chỉnh màu
            const string profPath = "Assets/Settings/IntersectionVolume.asset";
            var prof = AssetDatabase.LoadAssetAtPath<VolumeProfile>(profPath);
            if (!prof)
            {
                prof = ScriptableObject.CreateInstance<VolumeProfile>();
                AssetDatabase.CreateAsset(prof, profPath);
                var tm = prof.Add<Tonemapping>(true); tm.mode.value = TonemappingMode.ACES;
                var bloom = prof.Add<Bloom>(true); bloom.intensity.value = 0.25f; bloom.threshold.value = 1.1f;
                var ca = prof.Add<ColorAdjustments>(true); ca.postExposure.value = 0.3f; ca.contrast.value = 12f; ca.saturation.value = 8f;
                var wb = prof.Add<WhiteBalance>(true); wb.temperature.value = 5f;
                foreach (var comp in prof.components) AssetDatabase.AddObjectToAsset(comp, prof);
                AssetDatabase.SaveAssets();
            }
            EnsurePostProcessing(prof);
            var volGo = GameObject.Find("Global Volume");
            if (!volGo) volGo = new GameObject("Global Volume");
            var vol = volGo.GetComponent<Volume>();
            if (!vol) vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.sharedProfile = prof;

            // Bóng đổ xa hơn để camera thấy bóng xe/nhà ở cuối nhánh
            if (GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)
            {
                urp.shadowDistance = 150f;
                EditorUtility.SetDirty(urp);
            }
            ConfigureRendererFeatures();
        }

        /// <summary>
        /// Post-processing kiểu camera giám sát: ACES, bloom nhẹ, vignette, quang sai màu nhẹ.
        /// Không dùng film grain / TAA / motion blur: nhiễu hoặc trạng thái đổi theo frame làm mất tính tất định.
        /// </summary>
        static void EnsurePostProcessing(VolumeProfile prof)
        {
            T Get<T>() where T : VolumeComponent
            {
                if (prof.TryGet(out T c)) return c;
                c = prof.Add<T>(true);
                AssetDatabase.AddObjectToAsset(c, prof);
                return c;
            }
            var tm = Get<Tonemapping>(); tm.mode.overrideState = true; tm.mode.value = TonemappingMode.ACES;
            var bloom = Get<Bloom>();
            bloom.intensity.overrideState = true; bloom.intensity.value = 0.3f;
            bloom.threshold.overrideState = true; bloom.threshold.value = 1.0f;
            bloom.scatter.overrideState = true; bloom.scatter.value = 0.6f;
            var ca = Get<ColorAdjustments>();
            ca.postExposure.overrideState = true; ca.postExposure.value = 0.3f;
            ca.contrast.overrideState = true; ca.contrast.value = 10f;
            ca.saturation.overrideState = true; ca.saturation.value = 6f;
            var wb = Get<WhiteBalance>(); wb.temperature.overrideState = true; wb.temperature.value = 4f;
            var vig = Get<Vignette>();
            vig.intensity.overrideState = true; vig.intensity.value = 0.2f;
            vig.smoothness.overrideState = true; vig.smoothness.value = 0.45f;
            var chroma = Get<ChromaticAberration>(); chroma.intensity.overrideState = true; chroma.intensity.value = 0.06f;
            EditorUtility.SetDirty(prof);
            AssetDatabase.SaveAssets();
        }

        /// <summary>
        /// SSAO dùng nhiễu Interleaved Gradient (cố định theo pixel) thay vì Blue Noise
        /// (bị dịch ngẫu nhiên mỗi frame) để ảnh render tất định: cùng trạng thái mô phỏng → cùng ảnh (chế độ sync).
        /// </summary>
        public static void ConfigureRendererFeatures()
        {
            if (!(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset urp)) return;
            foreach (var data in urp.rendererDataList)
            {
                if (!data) continue;
                foreach (var f in data.rendererFeatures)
                {
                    if (!f || f.GetType().Name != "ScreenSpaceAmbientOcclusion") continue;
                    var so = new SerializedObject(f);
                    var method = so.FindProperty("m_Settings.AOMethod");
                    if (method == null) continue;
                    int ig = System.Array.IndexOf(method.enumNames, "InterleavedGradient");
                    if (ig < 0 || method.enumValueIndex == ig) continue;
                    method.enumValueIndex = ig;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(f);
                    Debug.Log($"[IntersectionBuilder] {data.name}: SSAO AOMethod = InterleavedGradient (tất định)");
                }
            }
            AssetDatabase.SaveAssets();
        }

        static void SetupCameraData(Camera cam)
        {
            var data = cam.GetUniversalAdditionalCameraData();
            data.renderPostProcessing = true;
            data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
            data.antialiasingQuality = AntialiasingQuality.High;
        }

        static void CreateMaterials()
        {
            if (!AssetDatabase.IsValidFolder(MatDir)) AssetDatabase.CreateFolder("Assets", "Materials");
            mats = new Dictionary<string, Material>
            {
                ["Asphalt"] = Textured(Mat("Asphalt", Color.white, 0.15f), "Asphalt", GenAsphalt, 6f),
                ["MarkingWhite"] = Mat("MarkingWhite", new Color(0.95f, 0.95f, 0.95f), 0.3f),
                ["MarkingYellow"] = Mat("MarkingYellow", new Color(0.95f, 0.75f, 0.1f), 0.3f),
                ["Sidewalk"] = Textured(Mat("Sidewalk", Color.white, 0.1f), "Sidewalk", GenPaving, 2f),
                ["Curb"] = Mat("Curb", new Color(0.72f, 0.72f, 0.7f), 0.1f),
                ["TreeTrunk"] = Textured(Mat("TreeTrunk", Color.white, 0.05f), "Bark", GenBark, 1f),
                ["TreeLeaves"] = Textured(Mat("TreeLeaves", new Color(0.85f, 1f, 0.85f), 0.05f), "Leaves", GenLeaves, 1f),
                ["TreeLeaves2"] = Textured(Mat("TreeLeaves2", new Color(1.1f, 1.05f, 0.75f), 0.05f), "Leaves", GenLeaves, 1f),
                ["Soil"] = Mat("Soil", new Color(0.22f, 0.17f, 0.12f), 0.02f),
                ["Building0"] = Facade(Mat("Building0", new Color(0.95f, 0.9f, 0.78f), 0.25f)),
                ["Building1"] = Facade(Mat("Building1", new Color(0.8f, 0.85f, 0.9f), 0.25f)),
                ["Building2"] = Facade(Mat("Building2", new Color(0.95f, 0.78f, 0.68f), 0.25f)),
                ["Building3"] = Facade(Mat("Building3", new Color(1f, 1f, 0.97f), 0.25f)),
                ["Shopfront"] = NightEmission(Textured(Mat("Shopfront", Color.white, 0.5f), "Shopfront", GenShopfront, GroundH), "ShopfrontLights", GenShopfrontLights, 512),
                ["SignRed"] = Mat("SignRed", new Color(0.8f, 0.1f, 0.1f), 0.5f),
                ["SignBlue"] = Mat("SignBlue", new Color(0.1f, 0.3f, 0.75f), 0.5f),
                ["SignYellow"] = Mat("SignYellow", new Color(0.95f, 0.75f, 0.1f), 0.5f),
                ["SignGreen"] = Mat("SignGreen", new Color(0.1f, 0.55f, 0.3f), 0.5f),
                ["StreetLamp"] = Emissive(Mat("StreetLamp", new Color(0.9f, 0.9f, 0.85f), 0.8f), Color.black),
                ["HeadlightGlow"] = Emissive(Mat("HeadlightGlow", new Color(0.85f, 0.85f, 0.8f), 0.9f), Color.black),
                ["TaillightGlow"] = Emissive(Mat("TaillightGlow", new Color(0.3f, 0.02f, 0.02f), 0.9f), Color.black),
                ["Roof"] = Mat("Roof", new Color(0.35f, 0.33f, 0.32f), 0.1f),
                ["Grass"] = Mat("Grass", new Color(0.25f, 0.42f, 0.2f), 0.05f),
                ["Pole"] = Mat("Pole", new Color(0.3f, 0.32f, 0.33f), 0.5f),
                ["LightHousing"] = Mat("LightHousing", new Color(0.08f, 0.08f, 0.08f), 0.4f),
                ["VehiclePaint"] = Mat("VehiclePaint", Color.white, 0.82f, 0.55f),
                ["VehicleGlass"] = Mat("VehicleGlass", new Color(0.04f, 0.05f, 0.06f), 0.95f, 0.3f),
                ["VehicleTire"] = Mat("VehicleTire", new Color(0.05f, 0.05f, 0.05f), 0.12f),
                ["VehicleRim"] = Mat("VehicleRim", new Color(0.6f, 0.6f, 0.62f), 0.7f, 1f),
                ["VehicleTrim"] = Mat("VehicleTrim", new Color(0.07f, 0.07f, 0.07f), 0.3f),
                ["VehicleHeadlight"] = Emissive(Mat("VehicleHeadlight", new Color(0.95f, 0.95f, 0.9f), 0.9f), new Color(1f, 0.97f, 0.9f) * 0.6f),
                ["VehicleTaillight"] = Emissive(Mat("VehicleTaillight", new Color(0.6f, 0.02f, 0.02f), 0.9f), new Color(1f, 0.05f, 0.02f) * 0.8f),
                ["Cloth"] = Mat("Cloth", Color.white, 0.08f),
                ["Helmet"] = Mat("Helmet", Color.white, 0.6f),
                ["Cargo"] = Mat("Cargo", Color.white, 0.2f),
                ["LampRed"] = Lamp("LampRed", new Color(1f, 0.05f, 0.05f)),
                ["LampYellow"] = Lamp("LampYellow", new Color(1f, 0.7f, 0.05f)),
                ["LampGreen"] = Lamp("LampGreen", new Color(0.05f, 1f, 0.3f)),
                ["Rain"] = RainMaterial(),
            };
            // Texture PBR thật (Poly Haven) nếu đã tải; không có thì giữ texture procedural ở trên
            bool pbr = PropBuilder.ApplySurface(mats["Asphalt"], "asphalt_02", 4f, 1f, 0.15f, 0.58f);
            pbr &= PropBuilder.ApplySurface(mats["Sidewalk"], "large_floor_tiles_02", 2.5f, 1f, 0.12f);
            pbr &= PropBuilder.ApplySurface(mats["Curb"], "concrete_floor_02", 2f, 1f, 0.1f);
            for (int i = 0; i < 4; i++) pbr &= PropBuilder.ApplyWallDetail(mats["Building" + i], "painted_plaster_wall", 2f);
            if (!pbr) Debug.LogWarning("[IntersectionBuilder] Thiếu một số texture Poly Haven, phần đó dùng texture procedural");
            AssetDatabase.SaveAssets();
        }

        static Material Mat(string name, Color c, float smooth, float metallic)
        {
            var m = Mat(name, c, smooth);
            m.SetFloat("_Metallic", metallic);
            EditorUtility.SetDirty(m);
            return m;
        }

        static Material Emissive(Material m, Color emission)
        {
            m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            m.SetColor("_EmissionColor", emission);
            EditorUtility.SetDirty(m);
            return m;
        }

        static Material Mat(string name, Color c, float smooth)
        {
            string path = $"{MatDir}/{name}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!m)
            {
                m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
                AssetDatabase.CreateAsset(m, path);
            }
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", smooth);
            EditorUtility.SetDirty(m);
            return m;
        }

        // Đèn: màu tối làm nền, emission để TrafficLight (giai đoạn 2) bật/tắt.
        static Material Lamp(string name, Color c)
        {
            var m = Mat(name, c * 0.25f, 0.8f);
            m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            m.SetColor("_EmissionColor", Color.black);
            EditorUtility.SetDirty(m);
            return m;
        }

        // ---------- geometry helpers ----------
        static GameObject Box(string name, Transform parent, Vector3 center, Vector3 size, string mat, bool collider = false)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = center;
            go.transform.localScale = size;
            go.GetComponent<Renderer>().sharedMaterial = mats[mat];
            if (!collider) Object.DestroyImmediate(go.GetComponent<Collider>());
            return go;
        }

        static Transform Group(string name, Transform parent)
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            return t;
        }

        // Box nằm dọc theo nhánh: along = khoảng cách từ tâm theo dir, lateral = lệch theo trục vuông góc.
        static Vector3 ArmPoint(Vector3 dir, float along, float lateral, float y)
        {
            var side = new Vector3(dir.z, 0f, -dir.x); // phải của hướng "đi ra"
            return dir * along + side * lateral + Vector3.up * y;
        }

        static Vector3 ArmSize(Vector3 dir, float lengthAlong, float widthLateral, float height)
        {
            bool alongZ = Mathf.Abs(dir.z) > 0.5f;
            return alongZ ? new Vector3(widthLateral, height, lengthAlong) : new Vector3(lengthAlong, height, widthLateral);
        }

        // Mặt phẳng nằm ngang, UV theo mét thế giới (material tự tile).
        static GameObject Quad(string name, Transform parent, float x0, float x1, float z0, float z1, float y, string mat)
        {
            var m = new Mesh { name = name };
            m.vertices = new[] { new Vector3(x0, y, z0), new Vector3(x0, y, z1), new Vector3(x1, y, z1), new Vector3(x1, y, z0) };
            m.uv = new[] { new Vector2(x0, z0), new Vector2(x0, z1), new Vector2(x1, z1), new Vector2(x1, z0) };
            m.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            m.RecalculateNormals(); m.RecalculateBounds();
            return MeshObject(name, parent, m, mat);
        }

        static GameObject MeshObject(string name, Transform parent, Mesh m, params string[] matNames)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = m;
            var mr = go.AddComponent<MeshRenderer>();
            var arr = new Material[matNames.Length];
            for (int i = 0; i < arr.Length; i++) arr[i] = mats[matNames[i]];
            mr.sharedMaterials = arr;
            go.AddComponent<MeshCollider>().sharedMesh = m;
            return go;
        }

        // Dải vỉa hè giữa đường bó vỉa (curb) và mép trong (inner): mặt trên + mặt đứng bó vỉa.
        static void StripMesh(string name, Transform parent, List<Vector2> curb, List<Vector2> inner, float h, string topMat, string curbMat)
        {
            var v = new List<Vector3>(); var uv = new List<Vector2>();
            var top = new List<int>(); var side = new List<int>();
            void Tri(List<int> list, int a, int b, int c, Vector3 want)
            {
                var n = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
                if (Vector3.Dot(n, want) >= 0) { list.Add(a); list.Add(b); list.Add(c); }
                else { list.Add(a); list.Add(c); list.Add(b); }
            }
            int Add(Vector3 p, Vector2 t) { v.Add(p); uv.Add(t); return v.Count - 1; }
            for (int i = 0; i < curb.Count - 1; i++)
            {
                Vector2 c0 = curb[i], c1 = curb[i + 1], i0 = inner[i], i1 = inner[i + 1];
                int a = Add(new Vector3(c0.x, h, c0.y), c0), b = Add(new Vector3(c1.x, h, c1.y), c1);
                int cc = Add(new Vector3(i1.x, h, i1.y), i1), d = Add(new Vector3(i0.x, h, i0.y), i0);
                Tri(top, a, b, cc, Vector3.up); Tri(top, a, cc, d, Vector3.up);
                // mặt đứng hướng ra đường
                var outward = new Vector3((c0 - i0).x + (c1 - i1).x, 0, (c0 - i0).y + (c1 - i1).y);
                float len = (c1 - c0).magnitude;
                int e = Add(new Vector3(c0.x, -0.05f, c0.y), new Vector2(0, 0)), f = Add(new Vector3(c1.x, -0.05f, c1.y), new Vector2(len, 0));
                int g = Add(new Vector3(c1.x, h, c1.y), new Vector2(len, h)), k = Add(new Vector3(c0.x, h, c0.y), new Vector2(0, h));
                Tri(side, e, f, g, outward); Tri(side, e, g, k, outward);
            }
            var m = new Mesh { name = name };
            m.indexFormat = IndexFormat.UInt32;
            m.SetVertices(v); m.SetUVs(0, uv);
            m.subMeshCount = 2;
            m.SetTriangles(top, 0); m.SetTriangles(side, 1);
            m.RecalculateNormals(); m.RecalculateBounds();
            MeshObject(name, parent, m, topMat, curbMat);
        }

        // ---------- procedural textures ----------
        const string TexDir = "Assets/Materials/Textures";

        static Texture2D LoadOrGen(string texName, System.Func<int, Texture2D> gen, int size, bool alpha = false)
        {
            if (!AssetDatabase.IsValidFolder(TexDir)) AssetDatabase.CreateFolder(MatDir, "Textures");
            string path = $"{TexDir}/{texName}.png";
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (tex) return tex;
            var t = gen(size);
            System.IO.File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.wrapMode = alpha ? TextureWrapMode.Clamp : TextureWrapMode.Repeat;
            imp.anisoLevel = alpha ? 1 : 8;
            imp.alphaIsTransparency = alpha;
            imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static Material Textured(Material m, string texName, System.Func<int, Texture2D> gen, float metersPerTile)
        {
            var tex = LoadOrGen(texName, gen, 512);
            m.SetTexture("_BaseMap", tex);
            m.SetTextureScale("_BaseMap", Vector2.one / metersPerTile);
            EditorUtility.SetDirty(m);
            return m;
        }

        static Texture2D GenAsphalt(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            var r = new System.Random(7);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                // perlin tuần hoàn đơn giản: trộn 2 tần số + hạt đá
                float u = x / (float)n, v = y / (float)n;
                float p = TileNoise(u, v, 4) * 0.5f + TileNoise(u, v, 16) * 0.3f;
                float g = 0.17f + p * 0.06f + ((float)r.NextDouble() - 0.5f) * 0.07f;
                if (r.NextDouble() < 0.004) g += 0.12f;
                t.SetPixel(x, y, new Color(g, g, g * 1.03f));
            }
            t.Apply();
            return t;
        }

        static Texture2D GenPaving(int n)
        {
            // gạch lát 0.4 m, ô texture = 2 m → 5x5 viên
            var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            var r = new System.Random(3);
            int tiles = 5; float cell = n / (float)tiles;
            var shade = new float[tiles, tiles];
            for (int i = 0; i < tiles; i++) for (int j = 0; j < tiles; j++) shade[i, j] = (float)r.NextDouble() * 0.06f;
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                int ti = (int)(x / cell), tj = (int)(y / cell);
                float fx = x - ti * cell, fy = y - tj * cell;
                bool grout = fx < 3 || fy < 3;
                float g = grout ? 0.42f : 0.66f + shade[ti, tj] + ((float)r.NextDouble() - 0.5f) * 0.05f;
                t.SetPixel(x, y, new Color(g, g * 0.97f, g * 0.92f));
            }
            t.Apply();
            return t;
        }

        // ---------- ngày/đêm, thời tiết ----------
        const int FacadeCells = 4; // texture mặt tiền = 4x4 ô cửa sổ để cửa sổ sáng đèn ban đêm không giống hệt nhau

        /// <summary>Mặt tiền 4x4 tầng + emission map cửa sổ sáng đèn (emission tắt; WorldLighting bật ban đêm trên bản sao runtime).</summary>
        static Material Facade(Material m)
        {
            m.SetTexture("_BaseMap", LoadOrGen("Facade4", GenFacade4, 1024));
            m.SetTextureScale("_BaseMap", Vector2.one / (FloorH * FacadeCells));
            return NightEmission(m, "FacadeLights", GenFacadeLights, 1024);
        }

        static Material NightEmission(Material m, string texName, System.Func<int, Texture2D> gen, int size)
        {
            m.SetTexture("_EmissionMap", LoadOrGen(texName, gen, size));
            m.EnableKeyword("_EMISSION");
            m.globalIlluminationFlags = MaterialGlobalIlluminationFlags.None;
            m.SetColor("_EmissionColor", Color.black);
            EditorUtility.SetDirty(m);
            return m;
        }

        static bool InWindow(float u, float v) => u > 0.2f && u < 0.8f && v > 0.3f && v < 0.85f;

        static Texture2D GenFacade4(int n)
        {
            var cell = GenFacade(n / FacadeCells);
            var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            int c = n / FacadeCells;
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
                t.SetPixel(x, y, cell.GetPixel(x % c, y % c));
            t.Apply();
            Object.DestroyImmediate(cell);
            return t;
        }

        // Cửa sổ sáng đèn ngẫu nhiên (~45%), màu ấm/trắng/mờ khác nhau; còn lại đen.
        static Texture2D GenFacadeLights(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            var r = new System.Random(21);
            int c = n / FacadeCells;
            var colors = new Color[FacadeCells, FacadeCells];
            for (int i = 0; i < FacadeCells; i++)
            for (int j = 0; j < FacadeCells; j++)
            {
                double p = r.NextDouble();
                colors[i, j] = p < 0.55 ? Color.black
                    : p < 0.8 ? new Color(1f, 0.82f, 0.55f)
                    : p < 0.93 ? new Color(0.85f, 0.9f, 1f)
                    : new Color(0.45f, 0.38f, 0.3f);
            }
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = (x % c) / (float)c, v = (y % c) / (float)c;
                var col = Color.black;
                if (InWindow(u, v) && !(u > 0.49f && u < 0.51f)) col = colors[x / c, y / c] * (0.8f + 0.2f * v);
                t.SetPixel(x, y, col);
            }
            t.Apply();
            return t;
        }

        // Tầng trệt ban đêm: nửa cửa kính sáng đèn, cửa cuốn tối.
        static Texture2D GenShopfrontLights(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = x / (float)n, v = y / (float)n;
                bool glass = u > 0.06f && u < 0.5f && v > 0.05f && v < 0.68f && (int)(u * n) % 64 >= 2;
                t.SetPixel(x, y, glass ? new Color(1f, 0.88f, 0.7f) * (0.25f + 0.15f * v) : Color.black);
            }
            t.Apply();
            return t;
        }

        // Vệt mưa: trắng, alpha mờ dần về hai đầu.
        static Texture2D GenRainStreak(int n)
        {
            var t = new Texture2D(n / 4, n, TextureFormat.RGBA32, false);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n / 4; x++)
            {
                float u = (x + 0.5f) / (n / 4f) * 2f - 1f, v = (y + 0.5f) / n * 2f - 1f;
                float a = Mathf.Clamp01(1f - u * u) * Mathf.Clamp01(1f - Mathf.Pow(Mathf.Abs(v), 3f));
                t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
            t.Apply();
            return t;
        }

        static Material RainMaterial()
        {
            string path = $"{MatDir}/Rain.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!m)
            {
                m = new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit"));
                AssetDatabase.CreateAsset(m, path);
            }
            m.SetTexture("_BaseMap", LoadOrGen("RainStreak", GenRainStreak, 64, true));
            m.SetColor("_BaseColor", Color.white);
            m.SetFloat("_Surface", 1f);
            m.SetFloat("_Blend", 0f);
            m.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            m.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            m.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            m.SetFloat("_ZWrite", 0f);
            m.SetOverrideTag("RenderType", "Transparent");
            m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            m.renderQueue = (int)RenderQueue.Transparent;
            EditorUtility.SetDirty(m);
            return m;
        }

        static void BuildWorld(IntersectionConfig c, Transform root)
        {
            var go = new GameObject("World");
            go.transform.SetParent(root, false);
            var tod = go.AddComponent<TimeOfDay>();
            var weather = go.AddComponent<Weather>();
            weather.rainMaterial = mats["Rain"];
            float reach = c.StopLineDistance + 45f;
            weather.rainArea = new Vector2(reach * 2f, reach * 2f);
            weather.focus = new List<Transform>();
            foreach (var cap in root.GetComponentsInChildren<TrafficSim.CameraSystem.CameraCapture>(true)) weather.focus.Add(cap.transform);
            var wl = go.AddComponent<WorldLighting>();
            wl.timeOfDay = tod;
            wl.weather = weather;
            wl.spawner = root.GetComponentInChildren<VehicleSpawner>();
            wl.sun = sunLight;
            if (hdriSky != null)
            {
                wl.baseAmbientSH = hdriSky.clearSH;
                wl.overcastAmbientSH = hdriSky.overcastSH;
                wl.clearReflection = hdriSky.clear;
                wl.overcastReflection = hdriSky.overcast;
            }
            else wl.baseAmbientSH = WorldLighting.SaveAmbient(RenderSettings.ambientProbe);
            wl.streetLights = new List<Light>(streetLights);
            wl.streetLampHeads = new List<Renderer>(streetLampHeads);
            wl.windowMaterials = new List<Material> { mats["Building0"], mats["Building1"], mats["Building2"], mats["Building3"], mats["Shopfront"] };
            wl.wetSurfaces = new List<WetSurface>
            {
                new WetSurface { material = mats["Asphalt"], wetSmoothness = 0.82f, wetDarken = 0.55f },
                new WetSurface { material = mats["MarkingWhite"], wetSmoothness = 0.8f, wetDarken = 0.85f },
                new WetSurface { material = mats["MarkingYellow"], wetSmoothness = 0.8f, wetDarken = 0.85f },
                new WetSurface { material = mats["Sidewalk"], wetSmoothness = 0.6f, wetDarken = 0.72f },
                new WetSurface { material = mats["Curb"], wetSmoothness = 0.6f, wetDarken = 0.75f },
            };
            wl.headlightGlow = mats["HeadlightGlow"];
            wl.taillightGlow = mats["TaillightGlow"];

            var srv = root.GetComponentInChildren<TrafficSim.Server.SimServer>();
            if (srv) { srv.timeOfDay = tod; srv.weather = weather; srv.lighting = wl; }
            Debug.Log($"[IntersectionBuilder] World: {streetLights.Count} đèn đường, {wl.windowMaterials.Count} material cửa sổ");
        }

        // Một ô = 1 tầng (FloorH x FloorH): tường sáng, cửa sổ kính xanh xám có khung và bệ.
        static Texture2D GenFacade(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            var r = new System.Random(11);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = x / (float)n, v = y / (float)n;
                Color c = new Color(0.92f, 0.92f, 0.9f) * (0.96f + (float)r.NextDouble() * 0.04f);
                bool win = u > 0.2f && u < 0.8f && v > 0.3f && v < 0.85f;
                bool frame = u > 0.18f && u < 0.82f && v > 0.28f && v < 0.87f;
                bool sill = u > 0.15f && u < 0.85f && v > 0.24f && v < 0.28f;
                bool slab = v < 0.04f;
                if (win) { float g = 0.18f + v * 0.12f; c = new Color(g * 0.8f, g * 0.95f, g * 1.15f); if (u > 0.49f && u < 0.51f) c = new Color(0.3f, 0.3f, 0.3f); }
                else if (frame) c = new Color(0.3f, 0.3f, 0.32f);
                else if (sill || slab) c = new Color(0.75f, 0.75f, 0.73f);
                t.SetPixel(x, y, c);
            }
            t.Apply();
            return t;
        }

        // Tầng trệt: cửa kính/cửa cuốn, chân tường.
        static Texture2D GenShopfront(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = x / (float)n, v = y / (float)n;
                Color c = new Color(0.35f, 0.33f, 0.32f);                          // cột/tường
                bool opening = u > 0.06f && u < 0.94f && v > 0.05f && v < 0.68f;
                if (opening)
                {
                    bool shutter = u > 0.5f;
                    if (shutter) { float s = ((int)(v * n) % 6 < 2) ? 0.55f : 0.65f; c = new Color(s, s, s * 1.02f); }
                    else { c = new Color(0.12f, 0.15f, 0.17f) + new Color(0.08f, 0.07f, 0.05f) * v; if ((int)(u * n) % 64 < 2) c = new Color(0.2f, 0.2f, 0.2f); }
                }
                else if (v < 0.05f) c = new Color(0.5f, 0.5f, 0.48f);
                t.SetPixel(x, y, c);
            }
            t.Apply();
            return t;
        }

        static Texture2D GenBark(int n)
        {
            var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            var r = new System.Random(5);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = x / (float)n, v = y / (float)n;
                float streak = TileNoise(u, v, 3) * 0.4f + Mathf.PerlinNoise(u * 40f, v * 3f) * 0.6f;
                float g = 0.18f + streak * 0.16f + ((float)r.NextDouble() - 0.5f) * 0.04f;
                t.SetPixel(x, y, new Color(g * 1.25f, g * 1.0f, g * 0.78f));
            }
            t.Apply();
            return t;
        }

        static Texture2D GenLeaves(int n)
        {
            // cụm lá: nền xanh đậm, đốm sáng/tối theo nhiễu nhiều tần số
            var t = new Texture2D(n, n, TextureFormat.RGB24, true);
            var r = new System.Random(9);
            for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float u = x / (float)n, v = y / (float)n;
                float clump = TileNoise(u, v, 6) * 0.55f + TileNoise(u, v, 24) * 0.45f;
                float g = 0.12f + clump * 0.28f + ((float)r.NextDouble() - 0.5f) * 0.08f;
                if (r.NextDouble() < 0.02) g += 0.12f;
                t.SetPixel(x, y, new Color(g * 0.62f, g * 1.15f, g * 0.45f));
            }
            t.Apply();
            return t;
        }

        static float TileNoise(float u, float v, int freq)
        {
            // trộn 4 góc để liền mạch khi lặp
            float a = Mathf.PerlinNoise(u * freq, v * freq), b = Mathf.PerlinNoise((u - 1) * freq, v * freq);
            float c = Mathf.PerlinNoise(u * freq, (v - 1) * freq), d = Mathf.PerlinNoise((u - 1) * freq, (v - 1) * freq);
            return Mathf.Lerp(Mathf.Lerp(a, b, u), Mathf.Lerp(c, d, u), v);
        }

        // ---------- build steps ----------
        static void BuildGround(IntersectionConfig c, Transform root)
        {
            float s = (c.BoxHalf + c.armLength + c.sidewalkWidth) * 2f + 40f;
            Quad("Ground", root, -s / 2, s / 2, -s / 2, s / 2, -0.02f, "Grass");
        }

        static void BuildRoads(IntersectionConfig c, Transform root)
        {
            var g = Group("Road", root);
            float b = c.BoxHalf, far = b + c.armLength;
            Quad("Junction", g, -b, b, -b, b, 0f, "Asphalt");
            foreach (var (n, d) in Arms)
            {
                var p0 = ArmPoint(d, b, -c.HalfIn, 0);
                var p1 = ArmPoint(d, far, c.HalfOut, 0);
                Quad($"Arm_{n}", g, Mathf.Min(p0.x, p1.x), Mathf.Max(p0.x, p1.x), Mathf.Min(p0.z, p1.z), Mathf.Max(p0.z, p1.z), 0f, "Asphalt");
            }
        }

        static void BuildMarkings(IntersectionConfig c, Transform root)
        {
            var g = Group("Markings", root);
            float y = c.markingHeight * 0.5f;
            float h = c.markingHeight;
            float far = c.BoxHalf + c.armLength;
            foreach (var (n, d) in Arms)
            {
                var arm = Group($"Markings_{n}", g);
                float stop = c.StopLineDistance;
                float cw0 = c.CrosswalkStart;

                // Vạch tim đường: vàng, liền từ vạch dừng ra ngoài
                Box("CenterLine", arm, ArmPoint(d, (stop + far) * 0.5f, 0, y), ArmSize(d, far - stop, c.markingWidth, h), "MarkingYellow");

                // Vạch dừng ngang các làn vào
                Box("StopLineMarking", arm, ArmPoint(d, stop + c.stopLineWidth * 0.5f, -c.HalfIn * 0.5f, y),
                    ArmSize(d, c.stopLineWidth, c.HalfIn, h), "MarkingWhite");

                // Vạch người đi bộ (zebra) ngang toàn bộ mặt đường
                int k = 0;
                for (float lat = -c.HalfIn + c.crosswalkStripe; lat < c.HalfOut - c.crosswalkStripe * 0.5f; lat += c.crosswalkStripe * 2f, k++)
                    Box($"Crosswalk_{k}", arm, ArmPoint(d, cw0 + c.crosswalkWidth * 0.5f, lat, y),
                        ArmSize(d, c.crosswalkWidth, c.crosswalkStripe, h), "MarkingWhite");

                // Vạch mép đường
                Box("EdgeIn", arm, ArmPoint(d, (stop + far) * 0.5f, -c.HalfIn + 0.3f, y), ArmSize(d, far - stop, c.markingWidth, h), "MarkingWhite");
                Box("EdgeOut", arm, ArmPoint(d, (cw0 + c.crosswalkWidth + far) * 0.5f, c.HalfOut - 0.3f, y),
                    ArmSize(d, far - cw0 - c.crosswalkWidth, c.markingWidth, h), "MarkingWhite");

                // Vạch phân làn cùng chiều: liền gần vạch dừng (15 m), sau đó đứt
                for (int i = 1; i < c.lanesIn; i++)
                {
                    float lat = -i * c.laneWidth;
                    Box($"LaneIn_{i}_Solid", arm, ArmPoint(d, stop + 7.5f, lat, y), ArmSize(d, 15f, c.markingWidth, h), "MarkingWhite");
                    Dashes(c, arm, d, $"LaneIn_{i}", lat, stop + 15f, far, y);
                }
                for (int i = 0; i < c.lanesIn; i++)
                {
                    string kinds = c.lanesIn == 1 ? "LSR" : i == 0 ? "LS" : i == c.lanesIn - 1 ? "SR" : "S";
                    float lat = -(i + 0.5f) * c.laneWidth;
                    foreach (float off in new[] { 4f, 22f })
                        Arrow(arm, ArmPoint(d, stop + off + 4.6f, lat, y + 0.002f), -d, kinds, 0f);
                }
                for (int i = 1; i < c.lanesOut; i++)
                    Dashes(c, arm, d, $"LaneOut_{i}", i * c.laneWidth, cw0 + c.crosswalkWidth, far, y);

                // Marker vị trí vạch dừng (giai đoạn 2 gắn component StopLine). Hướng = chiều xe đi vào.
                var stopT = new GameObject($"StopLine_{n}").transform;
                stopT.SetParent(root, false);
                stopT.position = ArmPoint(d, stop, -c.HalfIn * 0.5f, 0);
                stopT.rotation = Quaternion.LookRotation(-d, Vector3.up);
                var sl = stopT.gameObject.AddComponent<StopLine>();
                sl.approach = (Approach)System.Enum.Parse(typeof(Approach), n);
                sl.controller = controller;
            }
        }

        static void Dashes(IntersectionConfig c, Transform parent, Vector3 d, string name, float lateral, float from, float to, float y)
        {
            int k = 0;
            for (float a = from + c.dashGap * 0.5f; a + c.dashLength <= to; a += c.dashLength + c.dashGap, k++)
                Box($"{name}_{k}", parent, ArmPoint(d, a + c.dashLength * 0.5f, lateral, y),
                    ArmSize(d, c.dashLength, c.markingWidth, c.markingHeight), "MarkingWhite");
        }

        // Mép đường của nhánh đi qua góc phần tư (sx, sz).
        static float EdgeX(IntersectionConfig c, int sx, int sz)
        {
            float dz = sz > 0 ? 1f : -1f;               // nhánh N (dz=+1) hoặc S (dz=-1); side = (dz,0,0)
            return sx * dz > 0 ? c.HalfOut : c.HalfIn;
        }
        static float EdgeZ(IntersectionConfig c, int sx, int sz)
        {
            float dx = sx > 0 ? 1f : -1f;               // nhánh E hoặc W; side = (0,0,-dx)
            return sz * -dx > 0 ? c.HalfOut : c.HalfIn;
        }

        static void BuildSidewalks(IntersectionConfig c, Transform root)
        {
            var g = Group("Sidewalks", root);
            float far = c.BoxHalf + c.armLength, R = c.cornerRadius, w = c.sidewalkWidth;
            for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                float ex = EdgeX(c, sx, sz), ez = EdgeZ(c, sx, sz);
                var curb = new List<Vector2> { new Vector2(ex, far) };
                var inner = new List<Vector2> { new Vector2(ex + w, far) };
                const int seg = 16;
                float rIn = Mathf.Max(R - w, 0.05f);
                for (int i = 0; i <= seg; i++)
                {
                    float t = Mathf.Lerp(180f, 270f, i / (float)seg) * Mathf.Deg2Rad;
                    var cen = new Vector2(ex + R, ez + R);
                    curb.Add(cen + new Vector2(Mathf.Cos(t), Mathf.Sin(t)) * R);
                    inner.Add(cen + new Vector2(Mathf.Cos(t), Mathf.Sin(t)) * rIn);
                }
                curb.Add(new Vector2(far, ez));
                inner.Add(new Vector2(far, ez + w));
                for (int i = 0; i < curb.Count; i++)
                {
                    curb[i] = new Vector2(curb[i].x * sx, curb[i].y * sz);
                    inner[i] = new Vector2(inner[i].x * sx, inner[i].y * sz);
                }
                string q = $"{(sz > 0 ? "N" : "S")}{(sx > 0 ? "E" : "W")}";
                StripMesh($"Sidewalk_{q}", g, curb, inner, c.sidewalkHeight, "Sidewalk", "Curb");
            }
        }

        static void BuildScenery(IntersectionConfig c, Transform root)
        {
            var g = Group("Scenery", root);
            var rng = new System.Random(c.sceneSeed);
            float far = c.BoxHalf + c.armLength, w = c.sidewalkWidth;
            float Rand(float a, float b) => a + (float)rng.NextDouble() * (b - a);

            for (int sx = -1; sx <= 1; sx += 2)
            for (int sz = -1; sz <= 1; sz += 2)
            {
                float ex = EdgeX(c, sx, sz), ez = EdgeZ(c, sx, sz);
                float lotX = ex + w + 1f, lotZ = ez + w + 1f;
                string q = $"{(sz > 0 ? "N" : "S")}{(sx > 0 ? "E" : "W")}";
                var qg = Group($"Block_{q}", g);

                if (c.buildings)
                {
                    // Dãy nhà mặt phố dọc nhánh N/S (cạnh x = lotX)
                    float depthA = 12f;
                    for (float z = lotZ + c.cornerRadius * 0.5f; z < far - 4f;)
                    {
                        float bw = Rand(5f, 10f), bh = Rand(6f, 22f);
                        Building(qg, rng, new Vector3(sx * (lotX + depthA * 0.5f), 0, sz * (z + bw * 0.5f)), new Vector3(depthA, bh, bw - 0.3f), new Vector3(-sx, 0, 0));
                        z += bw;
                    }
                    // Dãy nhà dọc nhánh E/W (cạnh z = lotZ), bắt đầu sau dãy kia
                    for (float x = lotX + depthA + 0.5f; x < far - 4f;)
                    {
                        float bw = Rand(5f, 10f), bh = Rand(6f, 22f);
                        Building(qg, rng, new Vector3(sx * (x + bw * 0.5f), 0, sz * (lotZ + depthA * 0.5f)), new Vector3(bw - 0.3f, bh, depthA), new Vector3(0, 0, -sz));
                        x += bw;
                    }
                }

                for (float a = c.StopLineDistance + 12f; a < far - 2f; a += 30f)
                {
                    StreetLight(qg, new Vector3(sx * (ex + 0.5f), c.sidewalkHeight, sz * a), new Vector3(-sx, 0, 0));
                    StreetLight(qg, new Vector3(sx * a, c.sidewalkHeight, sz * (ez + 0.5f)), new Vector3(0, 0, -sz));
                }

                if (c.trees)
                {
                    float start = c.StopLineDistance + 6f;
                    for (float a = start; a < far - 2f; a += c.treeSpacing)
                    {
                        Tree(qg, new Vector3(sx * (ex + w - 1.0f), c.sidewalkHeight, sz * a), rng);
                        Tree(qg, new Vector3(sx * a, c.sidewalkHeight, sz * (ez + w - 1.0f)), rng);
                    }
                }

                if (c.props) PlaceProps(c, qg, sx, sz, ex, ez, far);
            }
        }

        /// <summary>
        /// Vật dụng vỉa hè (prefab Poly Haven): chậu cây / bồn cây sát mặt tiền giữa các gốc cây,
        /// thùng rác sát mép đường. RNG riêng theo góc phố để không đổi bố cục nhà cửa.
        /// </summary>
        static void PlaceProps(IntersectionConfig c, Transform parent, int sx, int sz, float ex, float ez, float far)
        {
            var can = PropBuilder.Get("metal_trash_can");
            var pot = PropBuilder.Get("potted_plant_02");
            var planter = PropBuilder.Get("planter_box_01");
            var rng = new System.Random(c.sceneSeed * 7919 + sx * 31 + sz * 17 + 5);
            var g = Group("Props", parent);
            float w = c.sidewalkWidth, y = c.sidewalkHeight;

            // along: vị trí dọc nhánh; lateral: khoảng cách từ mép đường vào vỉa hè; alongX: nhánh E/W (dọc trục X)
            void Put(GameObject prefab, bool alongX, float along, float lateral, float yawExtra)
            {
                if (!prefab) return;
                var pos = alongX ? new Vector3(sx * along, y, sz * (ez + lateral)) : new Vector3(sx * (ex + lateral), y, sz * along);
                var roadDir = alongX ? Vector3.right : Vector3.forward;
                var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, g);
                go.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(roadDir, Vector3.up) * Quaternion.Euler(0f, 90f + yawExtra, 0f));
            }

            float treeStart = c.StopLineDistance + 6f;
            foreach (bool alongX in new[] { false, true })
            {
                // giữa hai gốc cây, sát mặt tiền
                for (float a = treeStart + c.treeSpacing * 0.5f; a < far - 3f; a += c.treeSpacing)
                {
                    double p = rng.NextDouble();
                    if (p < 0.35) Put(pot, alongX, a + (float)(rng.NextDouble() - 0.5) * 2f, w - 0.45f, (float)rng.NextDouble() * 360f);
                    else if (p < 0.55) Put(planter, alongX, a, w - 0.35f, 0f);
                }
                // thùng rác sát mép đường, tránh cột đèn (cột đèn ở StopLine + 12 + 30k)
                for (float a = c.StopLineDistance + 27f; a < far - 6f; a += 30f)
                    Put(can, alongX, a, 0.8f, 0f);
            }
        }

        /// <summary>Cửa cuốn thật trên mặt tiền tầng trệt, mỗi ô 4 m (khớp ô cửa của texture Shopfront), đóng ngẫu nhiên.</summary>
        static void AddShutters(Transform building, Vector3 size, Vector3 street, IntersectionConfig c)
        {
            var prefab = PropBuilder.Get("rollershutter_door");
            if (!prefab) return;
            // mặt tiền theo thứ tự góc của BoxMesh: u chạy từ góc a tới góc b
            float hx = size.x / 2, hz = size.z / 2;
            Vector3 a, b;
            if (street.z < -0.5f) { a = new Vector3(-hx, 0, -hz); b = new Vector3(hx, 0, -hz); }
            else if (street.x > 0.5f) { a = new Vector3(hx, 0, -hz); b = new Vector3(hx, 0, hz); }
            else if (street.z > 0.5f) { a = new Vector3(hx, 0, hz); b = new Vector3(-hx, 0, hz); }
            else { a = new Vector3(-hx, 0, hz); b = new Vector3(-hx, 0, -hz); }
            float len = (b - a).magnitude;
            var dir = (b - a) / len;
            var p = building.position;
            var rng = new System.Random(c.sceneSeed * 131 + Mathf.RoundToInt(p.x * 10f) * 7 + Mathf.RoundToInt(p.z * 10f));
            // ô cửa trên texture: u ∈ [0.06, 0.94] x 4 m, v ∈ [0.05, 0.68] x 4 m.
            // Một tấm cửa cuốn gốc 1.08 x 2.40 x 0.30 m → ghép 3 tấm cạnh nhau cho mỗi ô.
            const int panels = 3;
            float openW = GroundH * 0.88f, panelW = openW / panels;
            var scale = new Vector3(panelW / 1.08f, GroundH * 0.63f / 2.40f, 1f);
            for (int k = 0; (k + 1) * GroundH <= len + 0.01f; k++)
            {
                if (rng.NextDouble() >= c.shutterClosedRatio) continue;
                for (int j = 0; j < panels; j++)
                {
                    float u = k * GroundH + GroundH * 0.06f + panelW * (j + 0.5f);
                    var go = (GameObject)PrefabUtility.InstantiatePrefab(prefab, building);
                    go.name = "Shutter";
                    go.transform.localPosition = a + dir * u + street * 0.17f + Vector3.up * (GroundH * 0.05f);
                    go.transform.localRotation = Quaternion.LookRotation(street, Vector3.up);
                    go.transform.localScale = scale;
                }
            }
        }

        const float FloorH = 3.5f, GroundH = 4f;
        static readonly string[] SignMats = { "SignRed", "SignBlue", "SignYellow", "SignGreen" };

        // Nhà phố: tầng trệt cửa hàng + bảng hiệu, các tầng trên có cửa sổ. street = hướng ra mặt đường.
        static void Building(Transform parent, System.Random rng, Vector3 basePos, Vector3 size, Vector3 street)
        {
            var b = new GameObject("Building").transform;
            b.SetParent(parent, false);
            b.position = basePos;
            MeshObject("Ground", b, BoxMesh(Vector3.zero, new Vector3(size.x, GroundH, size.z), 0f), "Shopfront");
            float upper = Mathf.Max(FloorH, Mathf.Round((size.y - GroundH) / FloorH) * FloorH);
            MeshObject("Upper", b, BoxMesh(Vector3.up * GroundH, new Vector3(size.x, upper, size.z), 0f), "Building" + rng.Next(4));
            Box("Roof", b, new Vector3(0, GroundH + upper + 0.15f, 0), new Vector3(size.x + 0.2f, 0.3f, size.z + 0.2f), "Roof");

            // Bảng hiệu phía trên cửa hàng
            float frontHalf = Mathf.Abs(Vector3.Dot(size * 0.5f, street));
            float width = Mathf.Abs(Vector3.Dot(size, new Vector3(street.z, 0, street.x))) - 0.6f;
            var signSize = Mathf.Abs(street.x) > 0.5f ? new Vector3(0.15f, 1.1f, width) : new Vector3(width, 1.1f, 0.15f);
            Box("Sign", b, street * (frontHalf + 0.1f) + Vector3.up * (GroundH - 0.7f), signSize, SignMats[rng.Next(SignMats.Length)]);
            // Mái hiên
            var awn = Mathf.Abs(street.x) > 0.5f ? new Vector3(1.2f, 0.08f, width) : new Vector3(width, 0.08f, 1.2f);
            Box("Awning", b, street * (frontHalf + 0.6f) + Vector3.up * (GroundH - 1.4f), awn, "Roof");
            if (cfgForShutters != null && cfgForShutters.shutters) AddShutters(b, size, street, cfgForShutters);
        }

        static IntersectionConfig cfgForShutters;

        // Hộp với UV theo mét: u chạy quanh chu vi, v = độ cao từ đáy hộp (để cửa sổ thẳng tầng).
        static Mesh BoxMesh(Vector3 baseCenter, Vector3 size, float vOffset)
        {
            float hx = size.x / 2, hz = size.z / 2, h = size.y;
            var c = new[] { new Vector3(-hx, 0, -hz), new Vector3(hx, 0, -hz), new Vector3(hx, 0, hz), new Vector3(-hx, 0, hz) };
            var v = new List<Vector3>(); var uv = new List<Vector2>(); var t = new List<int>();
            for (int i = 0; i < 4; i++)
            {
                Vector3 a = c[i], b = c[(i + 1) % 4];
                float len = (b - a).magnitude;
                int k = v.Count;
                v.Add(baseCenter + a); v.Add(baseCenter + b); v.Add(baseCenter + b + Vector3.up * h); v.Add(baseCenter + a + Vector3.up * h);
                uv.Add(new Vector2(0, vOffset)); uv.Add(new Vector2(len, vOffset)); uv.Add(new Vector2(len, vOffset + h)); uv.Add(new Vector2(0, vOffset + h));
                // các mặt quay ra ngoài (thứ tự góc ngược chiều kim đồng hồ nhìn từ trên)
                t.AddRange(new[] { k, k + 2, k + 1, k, k + 3, k + 2 });
            }
            var m = new Mesh { name = "BuildingBox" };
            m.SetVertices(v); m.SetUVs(0, uv); m.SetTriangles(t, 0);
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }

        /// <param name="arm">Độ dài cần vươn ra (m)</param>
        /// <param name="tilt">Góc nghiêng chùm sáng về phía trước so với thẳng đứng (độ)</param>
        static void StreetLight(Transform parent, Vector3 pos, Vector3 towardRoad, float arm = 2.2f, float tilt = 0f, float range = 26f, string name = "StreetLight")
        {
            var t = new GameObject(name).transform;
            t.SetParent(parent, false);
            t.position = pos;
            t.rotation = Quaternion.LookRotation(towardRoad, Vector3.up);
            Box("Pole", t, new Vector3(0, 4.5f, 0), new Vector3(0.16f, 9f, 0.16f), "Pole", true);
            Box("Arm", t, new Vector3(0, 8.9f, arm * 0.5f), new Vector3(0.08f, 0.08f, arm), "Pole");
            var head = Box("Lamp", t, new Vector3(0, 8.8f, arm), new Vector3(0.35f, 0.15f, 0.7f), "StreetLamp");
            streetLampHeads.Add(head.GetComponent<Renderer>());
            // Nguồn sáng: spot chiếu thẳng xuống, tắt ban ngày (WorldLighting bật ban đêm)
            var lg = new GameObject("LampLight");
            lg.transform.SetParent(t, false);
            lg.transform.localPosition = new Vector3(0, 8.65f, arm);
            lg.transform.localRotation = Quaternion.Euler(90f - tilt, 0f, 0f);
            var l = lg.AddComponent<Light>();
            l.type = LightType.Spot;
            l.spotAngle = 130f;
            l.innerSpotAngle = 70f;
            l.range = range;
            l.intensity = 0f;
            l.shadows = LightShadows.None;
            l.enabled = false;
            streetLights.Add(l);
        }

        // Mũi tên chỉ hướng trên mặt đường. kinds: chuỗi gồm 'L','S','R'. Local: z = hướng xe chạy.
        static void Arrow(Transform parent, Vector3 pos, Vector3 travel, string kinds, float h)
        {
            var tris = new List<Vector2>();
            void Rect(float x0, float x1, float z0, float z1)
            { tris.AddRange(new[] { new Vector2(x0, z0), new Vector2(x0, z1), new Vector2(x1, z1), new Vector2(x0, z0), new Vector2(x1, z1), new Vector2(x1, z0) }); }
            bool straight = kinds.Contains("S");
            Rect(-0.15f, 0.15f, 0f, straight ? 3.2f : 2.0f);
            if (straight) tris.AddRange(new[] { new Vector2(-0.45f, 3.2f), new Vector2(0.45f, 3.2f), new Vector2(0f, 4.6f) });
            foreach (char k in kinds)
            {
                if (k == 'S') continue;
                float s = k == 'R' ? 1f : -1f;
                Rect(Mathf.Min(0, s * 0.9f), Mathf.Max(0, s * 0.9f), 1.7f, 2.0f);
                tris.AddRange(new[] { new Vector2(s * 0.9f, 1.4f), new Vector2(s * 0.9f, 2.3f), new Vector2(s * 1.6f, 1.85f) });
            }
            var v = new List<Vector3>(); var idx = new List<int>();
            for (int i = 0; i < tris.Count; i += 3)
            {
                var a = new Vector3(tris[i].x, h, tris[i].y); var b = new Vector3(tris[i + 1].x, h, tris[i + 1].y); var c = new Vector3(tris[i + 2].x, h, tris[i + 2].y);
                int k = v.Count; v.Add(a); v.Add(b); v.Add(c);
                if (Vector3.Cross(b - a, c - a).y >= 0) idx.AddRange(new[] { k, k + 1, k + 2 }); else idx.AddRange(new[] { k, k + 2, k + 1 });
            }
            var m = new Mesh { name = "Arrow_" + kinds };
            m.SetVertices(v); m.SetTriangles(idx, 0); m.RecalculateNormals(); m.RecalculateBounds();
            var go = new GameObject("Arrow_" + kinds);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            go.transform.rotation = Quaternion.LookRotation(travel, Vector3.up);
            go.AddComponent<MeshFilter>().sharedMesh = m;
            go.AddComponent<MeshRenderer>().sharedMaterial = mats["MarkingWhite"];
        }

        // ---------- cây procedural ----------
        const string TreeDir = "Assets/Meshes/Trees";
        const int TreeVariants = 4;
        static Mesh[] treeMeshes;

        static void CreateTreeMeshes(int seed)
        {
            if (!AssetDatabase.IsValidFolder("Assets/Meshes")) AssetDatabase.CreateFolder("Assets", "Meshes");
            if (!AssetDatabase.IsValidFolder(TreeDir)) AssetDatabase.CreateFolder("Assets/Meshes", "Trees");
            treeMeshes = new Mesh[TreeVariants];
            for (int i = 0; i < TreeVariants; i++)
            {
                string path = $"{TreeDir}/Tree_{i}.asset";
                AssetDatabase.DeleteAsset(path);
                var m = GenTree(new System.Random(seed * 31 + i));
                m.name = $"Tree_{i}";
                AssetDatabase.CreateAsset(m, path);
                treeMeshes[i] = m;
            }
            AssetDatabase.SaveAssets();
        }

        static void Tree(Transform parent, Vector3 pos, System.Random rng)
        {
            var t = new GameObject("Tree").transform;
            t.SetParent(parent, false);
            t.position = pos;
            // ô đất gốc cây
            Box("Pit", t, new Vector3(0, 0.005f, 0), new Vector3(1.3f, 0.01f, 1.3f), "Soil");
            var go = new GameObject("Mesh");
            go.transform.SetParent(t, false);
            go.transform.localRotation = Quaternion.Euler(0, (float)rng.NextDouble() * 360f, 0);
            go.transform.localScale = Vector3.one * (0.85f + (float)rng.NextDouble() * 0.35f);
            go.AddComponent<MeshFilter>().sharedMesh = treeMeshes[rng.Next(TreeVariants)];
            go.AddComponent<MeshRenderer>().sharedMaterials = new[] { mats["TreeTrunk"], mats[rng.NextDouble() < 0.6 ? "TreeLeaves" : "TreeLeaves2"] };
        }

        static Mesh GenTree(System.Random r)
        {
            float R(float a, float b) => a + (float)r.NextDouble() * (b - a);
            var v = new List<Vector3>(); var uv = new List<Vector2>();
            var bark = new List<int>(); var leaf = new List<int>();

            void Tri(List<int> list, int a, int b, int c, Vector3 want)
            {
                var n = Vector3.Cross(v[b] - v[a], v[c] - v[a]);
                if (Vector3.Dot(n, want) >= 0) list.AddRange(new[] { a, b, c }); else list.AddRange(new[] { a, c, b });
            }

            void Tube(Vector3 a, Vector3 b, float r0, float r1, int sides)
            {
                var dir = (b - a).normalized;
                var u = Vector3.Cross(dir, Mathf.Abs(dir.y) > 0.9f ? Vector3.right : Vector3.up).normalized;
                var w = Vector3.Cross(dir, u);
                float len = (b - a).magnitude;
                int k0 = v.Count;
                for (int i = 0; i <= sides; i++)
                {
                    float ang = i / (float)sides * Mathf.PI * 2f;
                    var off = u * Mathf.Cos(ang) + w * Mathf.Sin(ang);
                    v.Add(a + off * r0); uv.Add(new Vector2(i / (float)sides * 2f, 0));
                    v.Add(b + off * r1); uv.Add(new Vector2(i / (float)sides * 2f, len));
                }
                for (int i = 0; i < sides; i++)
                {
                    int a0 = k0 + i * 2, b0 = a0 + 1, a1 = a0 + 2, b1 = a0 + 3;
                    var mid = (v[a0] + v[a1] + v[b0] + v[b1]) * 0.25f;
                    var outward = mid - Vector3.Lerp(a, b, 0.5f);
                    Tri(bark, a0, a1, b1, outward); Tri(bark, a0, b1, b0, outward);
                }
            }

            void Blob(Vector3 c, float rad)
            {
                const int lat = 9, lon = 14;
                float ox = R(0, 100), oz = R(0, 100);
                int k0 = v.Count;
                for (int i = 0; i <= lat; i++)
                for (int j = 0; j <= lon; j++)
                {
                    float th = i / (float)lat * Mathf.PI, ph = j / (float)lon * Mathf.PI * 2f;
                    var d = new Vector3(Mathf.Sin(th) * Mathf.Cos(ph), Mathf.Cos(th), Mathf.Sin(th) * Mathf.Sin(ph));
                    float noise = Mathf.PerlinNoise(d.x * 1.8f + ox + d.y, d.z * 1.8f + oz - d.y * 0.7f);
                    float f = 1f + (noise - 0.5f) * 0.6f;
                    var p = d * rad * f;
                    if (p.y < 0) p.y *= 0.55f;           // đáy tán dẹt
                    v.Add(c + p);
                    uv.Add(new Vector2(j / (float)lon * 4f, i / (float)lat * 2.5f));
                }
                for (int i = 0; i < lat; i++)
                for (int j = 0; j < lon; j++)
                {
                    int a = k0 + i * (lon + 1) + j, b = a + 1, cc = a + lon + 1, dd = cc + 1;
                    var outward = (v[a] + v[dd]) * 0.5f - c;
                    Tri(leaf, a, cc, dd, outward); Tri(leaf, a, dd, b, outward);
                }
            }

            float trunkH = R(3.0f, 4.2f);
            var top = new Vector3(R(-0.3f, 0.3f), trunkH, R(-0.3f, 0.3f));
            Tube(Vector3.down * 0.1f, top, 0.24f, 0.15f, 9);

            int nb = r.Next(3, 6);
            float spread = R(1.6f, 2.4f);
            for (int i = 0; i < nb; i++)
            {
                float ang = (i / (float)nb + R(-0.08f, 0.08f)) * Mathf.PI * 2f;
                var start = Vector3.Lerp(Vector3.zero, top, R(0.75f, 0.95f));
                var dir = new Vector3(Mathf.Cos(ang), 0, Mathf.Sin(ang));
                var end = start + dir * spread * R(0.7f, 1.1f) + Vector3.up * R(1.2f, 2.0f);
                Tube(start, end, 0.11f, 0.05f, 6);
                Blob(end + Vector3.up * 0.5f, R(1.3f, 1.8f));
            }
            Blob(top + Vector3.up * R(1.8f, 2.4f), R(1.7f, 2.2f));
            for (int i = 0; i < 2; i++)   // cụm phụ cho tán không đều
                Blob(top + new Vector3(R(-1.5f, 1.5f), R(2.2f, 3.2f), R(-1.5f, 1.5f)), R(1.0f, 1.4f));

            var m = new Mesh { indexFormat = IndexFormat.UInt32 };
            m.SetVertices(v); m.SetUVs(0, uv);
            m.subMeshCount = 2;
            m.SetTriangles(bark, 0); m.SetTriangles(leaf, 1);
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }

        static void BuildPolesAndCameras(IntersectionConfig c, Transform root)
        {
            var g = Group("TrafficLights", root);
            var cams = Group("Cameras", root);
            foreach (var (n, d) in Arms)
            {
                // Cột ở vỉa hè bên phải của xe đi vào, ngay sau vạch dừng
                var basePos = ArmPoint(d, c.StopLineDistance, -c.HalfIn - c.sidewalkWidth * 0.5f, 0);
                var pole = new GameObject($"TrafficLight_{n}").transform;
                pole.SetParent(g, false);
                pole.position = basePos;
                pole.rotation = Quaternion.LookRotation(d, Vector3.up); // mặt đèn quay về phía xe đi tới (ra ngoài nhánh)

                float topY = Mathf.Max(c.poleHeight, c.cameraHeight);
                Box("Pole", pole, new Vector3(0, topY * 0.5f, 0), new Vector3(0.2f, topY, 0.2f), "Pole", true);

                // Cần vươn ra trên làn đi vào. Local right của cột = side(d), cột ở lateral âm nên mặt đường ở local +x
                float reach = c.sidewalkWidth * 0.5f + c.HalfIn * 0.5f;
                Box("Arm", pole, new Vector3(reach * 0.5f, c.poleHeight, 0), new Vector3(reach, 0.12f, 0.12f), "Pole");

                var head = new GameObject("Head").transform;
                head.SetParent(pole, false);
                head.localPosition = new Vector3(reach, c.poleHeight - 0.6f, 0);
                Box("Housing", head, Vector3.zero, new Vector3(0.4f, 1.1f, 0.3f), "LightHousing");
                // Đèn chiếu sáng giao lộ gắn chung cột: cần dài vươn về phía tâm, chùm sáng nghiêng vào giữa ngã tư
                var toCenter = -new Vector3(basePos.x, 0f, basePos.z).normalized;
                StreetLight(g, basePos, toCenter, 4.5f, 35f, 38f, $"JunctionLight_{n}");

                var tl = pole.gameObject.AddComponent<TrafficLight>();
                tl.approach = (Approach)System.Enum.Parse(typeof(Approach), n);
                tl.controller = controller;
                tl.redLamp = Lamp("Red", head, 0.32f, "LampRed");
                tl.yellowLamp = Lamp("Yellow", head, 0f, "LampYellow");
                tl.greenLamp = Lamp("Green", head, -0.32f, "LampGreen");

                // Camera: cần thứ hai ở đỉnh cột vươn ra tới tim đường, camera nhìn dọc nhánh về phía xe đi tới
                // (thấy vạch dừng, hàng chờ ở làn vào và cả làn ra).
                float camReach = c.sidewalkWidth * 0.5f + c.HalfIn + c.cameraLateral;
                Box("CameraArm", pole, new Vector3(camReach * 0.5f, c.cameraHeight + 0.15f, 0), new Vector3(camReach, 0.1f, 0.1f), "Pole");
                var cam = new GameObject($"Cam_{n}");
                cam.transform.SetParent(cams, false);
                cam.transform.position = ArmPoint(d, c.StopLineDistance - c.cameraSetback, c.cameraLateral, c.cameraHeight);
                cam.transform.rotation = Quaternion.LookRotation(d, Vector3.up) * Quaternion.Euler(c.cameraPitch, 0, 0);
                Box("CameraBody", cam.transform, new Vector3(0, 0, -0.2f), new Vector3(0.18f, 0.18f, 0.4f), "LightHousing");
                if (c.cameraSetback > 0.01f) // cần đỡ từ cần đèn chìa vào phía ngã tư
                    Box("CameraBoom", cams, ArmPoint(d, c.StopLineDistance - c.cameraSetback * 0.5f, c.cameraLateral, c.cameraHeight + 0.15f),
                        ArmSize(d, c.cameraSetback, 0.1f, 0.1f), "Pole").name = $"CameraBoom_{n}";
                var camera = cam.AddComponent<Camera>();
                camera.fieldOfView = c.cameraFov;
                camera.nearClipPlane = 0.3f;
                camera.farClipPlane = 300f;
                SetupCameraData(camera);
                camera.enabled = false; // CameraCapture render theo yêu cầu vào RenderTexture
                var cap = cam.AddComponent<CameraCapture>();
                cap.width = c.captureWidth;
                cap.height = c.captureHeight;
                cap.jpegQuality = c.jpegQuality;
            }
        }

        static Renderer Lamp(string name, Transform head, float y, string mat)
        {
            var go = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            go.name = name;
            go.transform.SetParent(head, false);
            go.transform.localPosition = new Vector3(0, y, 0.16f);
            go.transform.localScale = Vector3.one * 0.26f;
            var r = go.GetComponent<Renderer>();
            r.sharedMaterial = mats[mat];
            Object.DestroyImmediate(go.GetComponent<Collider>());
            return r;
        }

        static void BuildTraffic(IntersectionConfig c, Transform root)
        {
            var go = new GameObject("Traffic");
            go.transform.SetParent(root, false);
            var lm = go.AddComponent<LaneManager>();
            lm.config = c;
            var sp = go.AddComponent<VehicleSpawner>();
            sp.lanes = lm;
            sp.controller = controller;
            // Metrics (queue, thời gian chờ, throughput) + overlay debug
            var met = go.AddComponent<TrafficMetrics>();
            met.spawner = sp;
            met.controller = controller;
            var ov = go.AddComponent<TrafficOverlay>();
            ov.metrics = met;
            ov.controller = controller;
            // Model 3D thật (nếu đã chạy TrafficSim/Build Vehicle Prefabs)
            var prefixes = new Dictionary<VehicleKind, string>
            {
                [VehicleKind.Car] = "Car_", [VehicleKind.SUV] = "SUV_", [VehicleKind.Bus] = "Bus_",
                [VehicleKind.Truck] = "Truck_", [VehicleKind.Motorbike] = "Motorbike_",
            };
            sp.vehicleTypes = VehicleType.Defaults();
            foreach (var t in sp.vehicleTypes)
            {
                var list = VehiclePrefabBuilder.PrefabsFor(prefixes[t.kind], out var size);
                if (list.Count == 0) continue;
                t.prefabs = list.ToArray();
                // kích thước va chạm theo model thật; bề rộng bỏ phần gương chiếu hậu
                t.length = size.x;
                t.width = t.kind == VehicleKind.Motorbike ? Mathf.Min(size.y, 0.8f) : size.y * 0.9f;
                t.height = size.z;
                Debug.Log($"[IntersectionBuilder] {t.name}: {list.Count} model, L={t.length:F2} W={t.width:F2} H={t.height:F2}");
                if (t.kind == VehicleKind.Motorbike)
                {
                    // biến thể màu áo người lái / thân xe (TrafficSim/Build Motorbike Variants), cộng với màu mũ có sẵn
                    var sets = new List<MaterialVariantSet>(t.materialVariants ?? new MaterialVariantSet[0]);
                    sets.AddRange(MotorbikeVariantBuilder.Load());
                    t.materialVariants = sets.ToArray();
                    Debug.Log($"[IntersectionBuilder] {t.name}: {sets.Count} bộ biến thể vật liệu");
                }
            }
            sp.materials = new VehicleMaterials
            {
                paint = mats["VehiclePaint"], glass = mats["VehicleGlass"], tire = mats["VehicleTire"], rim = mats["VehicleRim"],
                trim = mats["VehicleTrim"], headlight = mats["VehicleHeadlight"], taillight = mats["VehicleTaillight"],
                cloth = mats["Cloth"], helmet = mats["Helmet"], cargo = mats["Cargo"],
            };
        }

        static void BuildServer(IntersectionConfig c, Transform root)
        {
            var go = new GameObject("SimServer");
            go.transform.SetParent(root, false);
            var srv = go.AddComponent<SimServer>();
            srv.port = c.serverPort;
            srv.width = c.captureWidth;
            srv.height = c.captureHeight;
            srv.controller = controller;
            srv.spawner = root.GetComponentInChildren<VehicleSpawner>();
            srv.metrics = root.GetComponentInChildren<TrafficMetrics>();
            srv.cameras = new List<CameraCapture>(root.GetComponentsInChildren<CameraCapture>(true));
        }

        static void AddSceneToBuild()
        {
            var list = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);
            list.RemoveAll(s => s.path == ScenePath);
            list.Insert(0, new EditorBuildSettingsScene(ScenePath, true));
            EditorBuildSettings.scenes = list.ToArray();
        }
    }
}
