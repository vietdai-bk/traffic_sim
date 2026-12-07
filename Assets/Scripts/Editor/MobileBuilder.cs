using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TrafficSim.CameraSystem;
using TrafficSim.Server;
using TrafficSim.Traffic;
using TrafficSim.Vehicles;
using TrafficSim.World;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace TrafficSim.EditorTools
{
    /// <summary>
    /// Bản Android cho máy yếu (mốc: Oppo A5s, PowerVR GE8320). Sinh scene IntersectionMobile.unity từ Intersection.unity:
    /// xe được nướng màu vào đỉnh rồi giảm lưới (một draw call mỗi xe), cảnh tĩnh gộp theo material và theo nhánh,
    /// bỏ bóng đổ, post-processing, đèn phụ và các prop nặng. Scene gốc và bản desktop không bị đổi.
    /// Menu: TrafficSim/Build Mobile Scene, TrafficSim/Build Android. Dòng lệnh: -executeMethod TrafficSim.EditorTools.MobileBuilder.BuildCli
    /// </summary>
    public static class MobileBuilder
    {
        const string SourceScene = "Assets/Scenes/Intersection.unity";
        const string MobileScene = "Assets/Scenes/IntersectionMobile.unity";
        const string Dir = "Assets/Mobile";
        const string PipelinePath = "Assets/Settings/Mobile_RPAsset.asset";
        public const string Output = "Builds/Android/TrafficSim.apk";

        // Ngân sách cho máy yếu
        const int CaptureWidth = 640, CaptureHeight = 360, CaptureFps = 15, MaxVehicles = 40;
        const float SpawnRate = 0.18f;
        const int CarTris = 2500, BigTris = 2500, BikeTris = 1600, TreeTris = 450, LampTris = 80;
        const int BikeVariants = 5;
        static readonly string[] DroppedProps = { "potted_plant", "planter_box", "metal_trash_can" };

        // Vespa dùng SkinnedMeshRenderer, Scoopy gồm nhiều mảnh rời nên vỡ khi giảm lưới
        static readonly string[] DroppedVehicles = { "Motorbike_Vespa", "Motorbike_Scoopy" };

        static Shader shader;
        static readonly Dictionary<Material, Material> matMap = new Dictionary<Material, Material>();
        static readonly Dictionary<Texture, Color[]> texCache = new Dictionary<Texture, Color[]>();
        const int SampleSize = 256;

        // ---------- build ----------

        [MenuItem("TrafficSim/Build Android")]
        public static void BuildMenu() => Build(Output);

        public static void BuildCli() => EditorApplication.Exit(Build(Output) ? 0 : 1);

        public static bool Build(string output)
        {
            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android))
            {
                Debug.LogError("[MobileBuilder] Thiếu module Android Build Support (cài qua Unity Hub rồi mở lại Editor).");
                return false;
            }
            if (!BuildScene()) return false;
            var android = NamedBuildTarget.Android;
            PlayerSettings.SetApplicationIdentifier(android, "com.trafficsim.app");
            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.SetManagedStrippingLevel(android, ManagedStrippingLevel.Low);
            // Cả 32 và 64 bit: nhiều máy chip 64 bit giá rẻ cài Android 32 bit
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARMv7 | AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel25;
            PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.Activity;
            PlayerSettings.Android.forceInternetPermission = true;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.OpenGLES3 });
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            EditorUserBuildSettings.androidBuildSubtarget = MobileTextureSubtarget.ETC2;
            EditorUserBuildSettings.buildAppBundle = false;
            AssetDatabase.SaveAssets();

            var previous = EditorUserBuildSettings.activeBuildTarget;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));
            if (File.Exists(output)) File.Delete(output);
            var s = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { MobileScene }, locationPathName = output,
                target = BuildTarget.Android, targetGroup = BuildTargetGroup.Android,
            }).summary;
            bool ok = s.result == BuildResult.Succeeded && File.Exists(output);
            if (ok) Debug.Log($"[MobileBuilder] Build OK: {Path.GetFullPath(output)} — {new FileInfo(output).Length / (1024 * 1024)} MB, {s.totalTime.TotalSeconds:F0}s");
            else Debug.LogError($"[MobileBuilder] Build {s.result}: {s.totalErrors} lỗi. Xem Console/Editor.log.");
            if (!Application.isBatchMode && previous != BuildTarget.Android)
                EditorUserBuildSettings.SwitchActiveBuildTarget(BuildPipeline.GetBuildTargetGroup(previous), previous);
            return ok;
        }

        // ---------- scene ----------

        [MenuItem("TrafficSim/Build Mobile Scene")]
        public static void BuildSceneMenu() => BuildScene();

        public static bool BuildScene()
        {
            if (!Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) return false;
            shader = AssetDatabase.LoadAssetAtPath<Shader>("Assets/Shaders/MobileLit.shader");
            matMap.Clear(); texCache.Clear();
            if (AssetDatabase.IsValidFolder(Dir)) AssetDatabase.DeleteAsset(Dir);
            AssetDatabase.CreateFolder("Assets", "Mobile");
            AssetDatabase.DeleteAsset(MobileScene);
            if (!AssetDatabase.CopyAsset(SourceScene, MobileScene)) { Debug.LogError($"[MobileBuilder] Không copy được {SourceScene}"); return false; }
            var scene = EditorSceneManager.OpenScene(MobileScene);
            try
            {
                ConfigurePipeline();
                ConfigureScene();
                int vehTris = ConvertVehicles(Object.FindFirstObjectByType<VehicleSpawner>());
                var (chunks, tris) = CombineStatic();
                EditorSceneManager.SaveScene(scene);
                AssetDatabase.SaveAssets();
                Debug.Log($"[MobileBuilder] Scene mobile: cảnh tĩnh {tris} tam giác trong {chunks} mesh, xe nặng nhất {vehTris} tam giác");
            }
            finally { EditorSceneManager.OpenScene(SourceScene); }
            return true;
        }

        static void ConfigurePipeline()
        {
            var so = new SerializedObject(AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(PipelinePath));
            void Int(string n, int v) { var p = so.FindProperty(n); if (p.propertyType == SerializedPropertyType.Boolean) p.boolValue = v != 0; else p.intValue = v; }
            Int("m_SupportsHDR", 0); Int("m_MSAA", 2);
            Int("m_MainLightShadowsSupported", 0); Int("m_AdditionalLightsRenderingMode", 0);
            Int("m_SupportsLightCookies", 0); Int("m_SupportsLightLayers", 0);
            so.FindProperty("m_RenderScale").floatValue = 1f; // áp cả cho camera stream, nên giảm độ phân giải màn hình bằng ScreenView
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static void ConfigureScene()
        {
            foreach (var cam in Object.FindObjectsByType<Camera>(FindObjectsSortMode.None))
            {
                var d = cam.GetUniversalAdditionalCameraData();
                d.renderPostProcessing = false;
                d.antialiasing = AntialiasingMode.None;
                d.renderShadows = false;
            }
            foreach (var v in Object.FindObjectsByType<Volume>(FindObjectsSortMode.None)) Object.DestroyImmediate(v.gameObject);
            foreach (var c in Object.FindObjectsByType<CameraCapture>(FindObjectsSortMode.None))
            {
                c.antiAliasing = 2; c.streamMaxFps = CaptureFps; c.staggerStream = true; c.maxInFlight = 3; c.jpegQuality = 75;
            }
            var server = Object.FindFirstObjectByType<SimServer>();
            server.width = CaptureWidth; server.height = CaptureHeight;

            var spawner = Object.FindFirstObjectByType<VehicleSpawner>();
            spawner.maxVehicles = MaxVehicles;
            foreach (Approach a in new[] { Approach.N, Approach.S, Approach.E, Approach.W }) spawner.spawnRate.Set(a, SpawnRate);
            spawner.materials = new VehicleMaterials(); // chỉ dùng khi không có prefab; bỏ để khỏi kéo theo shader URP Lit

            Object.FindFirstObjectByType<TrafficOverlay>().visible = false;
            var weather = Object.FindFirstObjectByType<Weather>();
            weather.maxDrops = 1200; weather.focusDrops = 250;

            // Đèn đường chỉ còn bóng phát sáng (pipeline tắt đèn phụ) nên đêm bù bằng ánh sáng môi trường
            var world = Object.FindFirstObjectByType<WorldLighting>();
            world.skyDayExposure = 0.7f; // không có HDR/tonemapping: sáng hơn thì kênh xanh lá bão hòa, trời ám xanh
            world.vehicleLights = false;
            world.headlightGlow = world.taillightGlow = null;
            foreach (var l in world.streetLights) if (l) Object.DestroyImmediate(l);
            world.streetLights.Clear();
            world.nightAmbient = new Color(0.16f, 0.18f, 0.24f);
            world.sun.shadows = LightShadows.None;
            world.clearReflection = world.overcastReflection = null;

            // Cubemap HDRI không nén được trên Android (ETC2): dùng bầu trời procedural
            var sky = new Material(Shader.Find("Skybox/Procedural"));
            sky.SetFloat("_SunSize", 0.04f);
            sky.SetColor("_GroundColor", new Color(0.62f, 0.67f, 0.72f));
            AssetDatabase.CreateAsset(sky, $"{Dir}/Sky.mat");
            RenderSettings.skybox = sky;
            RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
            RenderSettings.customReflectionTexture = null;
        }

        // ---------- cảnh tĩnh ----------

        class Geo
        {
            public readonly List<Vector3> pos = new List<Vector3>(), nrm = new List<Vector3>();
            public readonly List<Vector2> uv = new List<Vector2>();
            public readonly List<Color> col = new List<Color>();
            public readonly List<int> idx = new List<int>();

            public Mesh ToMesh(string name)
            {
                var m = new Mesh { name = name, indexFormat = pos.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
                m.SetVertices(pos); m.SetNormals(nrm);
                if (uv.Count > 0) m.SetUVs(0, uv);
                m.SetColors(col.ConvertAll(c => (Color32)c));
                m.SetTriangles(idx, 0);
                m.RecalculateBounds();
                return m;
            }
        }

        static (int chunks, int tris) CombineStatic()
        {
            var world = Object.FindFirstObjectByType<WorldLighting>();
            // Đèn đổi màu từng cái qua property block nên phải để riêng
            var keep = new HashSet<Renderer>(world.streetLampHeads);
            foreach (var t in Object.FindObjectsByType<TrafficLight>(FindObjectsSortMode.None)) { keep.Add(t.redLamp); keep.Add(t.yellowLamp); keep.Add(t.greenLamp); }

            var groups = new Dictionary<(Material, int), Geo>();
            var remove = new List<MeshRenderer>();
            var lods = new Dictionary<Mesh, Mesh>();
            var white = Color.white;
            Mesh lamp = null;
            foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.InstanceID))
            {
                var mf = r.GetComponent<MeshFilter>();
                if (!mf || !mf.sharedMesh) continue;
                r.shadowCastingMode = ShadowCastingMode.Off;
                if (keep.Contains(r))
                {
                    r.sharedMaterials = r.sharedMaterials.Select(Mobile).ToArray();
                    if (mf.sharedMesh.name != "Sphere") continue;
                    if (!lamp) { lamp = Simplify(mf.sharedMesh, LampTris); AssetDatabase.CreateAsset(lamp, $"{Dir}/Lamp.asset"); }
                    mf.sharedMesh = lamp;
                    continue;
                }
                remove.Add(r);
                var src = mf.sharedMesh;
                if (DroppedProps.Any(src.name.StartsWith)) continue;
                if (!lods.TryGetValue(src, out var mesh))
                    lods[src] = mesh = src.name.StartsWith("Tree_") ? Simplify(src, TreeTris) : src.name.StartsWith("rollershutter") ? Flatten(src) : src;

                var m = r.transform.localToWorldMatrix;
                var nm = m.inverse.transpose;
                bool flip = m.determinant < 0f;
                var c = r.bounds.center;
                int arm = Mathf.Abs(c.x) < 20f && Mathf.Abs(c.z) < 20f ? 4 : Mathf.Abs(c.x) > Mathf.Abs(c.z) ? (c.x > 0 ? 0 : 1) : (c.z > 0 ? 2 : 3);
                var v = mesh.vertices; var n = mesh.normals; var uv = mesh.uv;
                var mats = r.sharedMaterials;
                for (int sub = 0; sub < mesh.subMeshCount; sub++)
                {
                    var mat = mats[Mathf.Min(sub, mats.Length - 1)];
                    if (!mat) continue;
                    var key = (Mobile(mat), arm);
                    if (!groups.TryGetValue(key, out var g)) groups[key] = g = new Geo();
                    var remap = new Dictionary<int, int>();
                    var tri = mesh.GetTriangles(sub);
                    for (int i = 0; i < tri.Length; i++)
                    {
                        int vi = tri[flip ? i - i % 3 + 2 - i % 3 : i];
                        if (!remap.TryGetValue(vi, out int ni))
                        {
                            remap[vi] = ni = g.pos.Count;
                            g.pos.Add(m.MultiplyPoint3x4(v[vi]));
                            g.nrm.Add(nm.MultiplyVector(n[vi]).normalized);
                            g.uv.Add(uv.Length > 0 ? uv[vi] : Vector2.zero);
                            g.col.Add(white);
                        }
                        g.idx.Add(ni);
                    }
                }
            }
            foreach (var r in remove) { Object.DestroyImmediate(r.GetComponent<MeshFilter>()); Object.DestroyImmediate(r); }

            foreach (var w in world.wetSurfaces) if (w.material) w.material = Mobile(w.material);
            world.windowMaterials = world.windowMaterials.ConvertAll(Mobile);

            var root = new GameObject("StaticCombined").transform;
            int tris = 0;
            foreach (var kv in groups)
            {
                var mesh = kv.Value.ToMesh($"{kv.Key.Item1.name}_{kv.Key.Item2}");
                AssetDatabase.CreateAsset(mesh, $"{Dir}/Static_{mesh.name}.asset");
                var go = new GameObject(mesh.name);
                go.transform.SetParent(root, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                var r = go.AddComponent<MeshRenderer>();
                r.sharedMaterial = kv.Key.Item1;
                r.shadowCastingMode = ShadowCastingMode.Off;
                tris += kv.Value.idx.Count / 3;
            }
            return (groups.Count, tris);
        }

        static Material Mobile(Material src)
        {
            if (!src) return null;
            if (matMap.TryGetValue(src, out var m)) return m;
            m = new Material(shader) { name = src.name, enableInstancing = true };
            m.SetColor("_BaseColor", src.HasProperty("_BaseColor") ? src.GetColor("_BaseColor") : Color.white);
            foreach (var prop in new[] { "_BaseMap", "_EmissionMap" })
            {
                if (!src.HasProperty(prop) || !src.GetTexture(prop)) continue;
                m.SetTexture(prop, src.GetTexture(prop));
                LimitAndroidTexture(src.GetTexture(prop));
            }
            if (src.HasProperty("_BaseMap")) { m.SetTextureScale("_BaseMap", src.GetTextureScale("_BaseMap")); m.SetTextureOffset("_BaseMap", src.GetTextureOffset("_BaseMap")); }
            AssetDatabase.CreateAsset(m, $"{Dir}/{src.name}.mat");
            return matMap[src] = m;
        }

        static void LimitAndroidTexture(Texture t)
        {
            if (!(AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(t)) is TextureImporter ti)) return;
            var s = ti.GetPlatformTextureSettings("Android");
            if (s.overridden && s.maxTextureSize == 512) return;
            s.overridden = true; s.maxTextureSize = 512; s.format = TextureImporterFormat.Automatic;
            ti.SetPlatformTextureSettings(s);
            ti.SaveAndReimport();
        }

        // ---------- giảm lưới ----------

        /// <summary>Lấy mức Mesh LOD đầu tiên có tổng số tam giác không quá target (hoặc mức thấp nhất có được).</summary>
        static Mesh Simplify(Mesh src, int target)
        {
            var m = Object.Instantiate(src);
            m.name = src.name;
            MeshLodUtility.GenerateMeshLods(m, 0, -1);
            int level = 0;
            for (; level < m.lodCount - 1; level++)
            {
                long n = 0;
                for (int s = 0; s < m.subMeshCount; s++) n += m.GetLod(s, level).indexCount / 3;
                if (n <= target) break;
            }
            var subs = new List<int[]>();
            for (int s = 0; s < m.subMeshCount; s++)
            {
                var range = m.GetLod(s, level);
                subs.Add(m.GetIndices(s, level, true));
                if (subs[s].Length != range.indexCount) throw new InvalidOperationException($"LOD {level} của {src.name}: {subs[s].Length} != {range.indexCount}");
            }
            var o = new Mesh { name = src.name, indexFormat = m.indexFormat, vertices = m.vertices, normals = m.normals, uv = m.uv, colors = m.colors, subMeshCount = subs.Count };
            for (int s = 0; s < subs.Count; s++) o.SetTriangles(subs[s], s);
            o.Optimize();
            Object.DestroyImmediate(m);
            return o;
        }

        /// <summary>Thay vật gần phẳng (cửa cuốn) bằng một tấm chữ nhật hai mặt; UV lấy từ đỉnh gần bốn góc nhất.</summary>
        static Mesh Flatten(Mesh src)
        {
            var b = src.bounds; var v = src.vertices; var n = src.normals; var uv = src.uv;
            int thin = b.size.x < b.size.y && b.size.x < b.size.z ? 0 : b.size.y < b.size.z ? 1 : 2;
            int u = (thin + 1) % 3, w = (thin + 2) % 3;
            var g = new Geo();
            foreach (float side in new[] { -1f, 1f })
            {
                int c0 = g.pos.Count;
                foreach (var (su, sw) in new[] { (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) })
                {
                    var p = b.center; p[thin] += side * b.extents[thin]; p[u] += su * b.extents[u]; p[w] += sw * b.extents[w];
                    int best = 0; float d = float.MaxValue;
                    for (int i = 0; i < v.Length; i++)
                    {
                        if (Mathf.Abs(n[i][thin]) < 0.5f) continue;
                        float di = (v[i] - p).sqrMagnitude;
                        if (di < d) { d = di; best = i; }
                    }
                    var nn = Vector3.zero; nn[thin] = side;
                    g.pos.Add(p); g.nrm.Add(nn); g.uv.Add(uv[best]); g.col.Add(Color.white);
                }
                g.idx.AddRange(side > 0 ? new[] { c0, c0 + 1, c0 + 2, c0, c0 + 2, c0 + 3 } : new[] { c0, c0 + 2, c0 + 1, c0, c0 + 3, c0 + 2 });
            }
            return g.ToMesh(src.name);
        }

        // ---------- xe ----------

        static int ConvertVehicles(VehicleSpawner spawner)
        {
            int worst = 0;
            // Tên phải chứa "paint" thì VehicleFactory mới tô màu xe; xe máy đã nướng sẵn màu nên không chứa
            var paint = NewVehicleMaterial("MobileVehiclePaint");
            var baked = NewVehicleMaterial("MobileVehicle");
            var rng = new System.Random(7);
            foreach (var t in spawner.vehicleTypes)
            {
                bool bike = t.kind == VehicleKind.Motorbike;
                int target = bike ? BikeTris : t.kind == VehicleKind.Bus || t.kind == VehicleKind.Truck ? BigTris : CarTris;
                var keys = t.paintMaterialKeywords != null && t.paintMaterialKeywords.Length > 0 ? t.paintMaterialKeywords : VehicleType.DefaultPaintKeywords;
                var list = new List<GameObject>();
                foreach (var prefab in t.prefabs.Where(p => p && !DroppedVehicles.Any(p.name.Contains)))
                    for (int k = 0; k < (bike ? BikeVariants : 1); k++)
                    {
                        var mesh = BakeVehicle(prefab, t, keys, target, bike, rng);
                        mesh.name = $"{prefab.name}_{k}";
                        AssetDatabase.CreateAsset(mesh, $"{Dir}/Vehicle_{mesh.name}.asset");
                        worst = Mathf.Max(worst, (int)mesh.GetIndexCount(0) / 3);
                        var go = new GameObject(mesh.name);
                        go.AddComponent<MeshFilter>().sharedMesh = mesh;
                        var r = go.AddComponent<MeshRenderer>();
                        r.sharedMaterial = bike ? baked : paint;
                        r.shadowCastingMode = ShadowCastingMode.Off;
                        list.Add(PrefabUtility.SaveAsPrefabAsset(go, $"{Dir}/{mesh.name}.prefab"));
                        Object.DestroyImmediate(go);
                    }
                t.prefabs = list.ToArray();
                t.materialVariants = new MaterialVariantSet[0];
            }
            EditorUtility.SetDirty(spawner);
            return worst;
        }

        static Material NewVehicleMaterial(string name)
        {
            var m = new Material(shader) { name = name, enableInstancing = true };
            AssetDatabase.CreateAsset(m, $"{Dir}/{name}.mat");
            return m;
        }

        /// <summary>Gộp cả xe thành một mesh: màu material/texture nướng vào đỉnh, bỏ phần khuất bên trong, hàn đỉnh rồi giảm lưới.</summary>
        static Mesh BakeVehicle(GameObject prefab, VehicleType t, string[] keys, int target, bool bike, System.Random rng)
        {
            var inst = Object.Instantiate(prefab);
            inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var full = new Geo();
            var picks = new Dictionary<MaterialVariantSet, int>();
            foreach (var r in inst.GetComponentsInChildren<MeshRenderer>())
            {
                var mesh = r.GetComponent<MeshFilter>().sharedMesh;
                var m = r.transform.localToWorldMatrix;
                var v = mesh.vertices; var uv = mesh.uv;
                var mats = r.sharedMaterials;
                for (int s = 0; s < mesh.subMeshCount; s++)
                {
                    var mat = mats[Mathf.Min(s, mats.Length - 1)];
                    var tint = mat.HasProperty("_BaseColor") ? mat.GetColor("_BaseColor") : Color.white;
                    bool isPaint = keys.Any(k => mat.name.ToLowerInvariant().Contains(k.ToLowerInvariant()));
                    var set = (t.materialVariants ?? new MaterialVariantSet[0]).FirstOrDefault(x => x.materialName == mat.name);
                    if (set != null)
                    {
                        bool useMat = set.options != null && set.options.Length > 0;
                        int count = useMat ? set.options.Length : set.colors.Length;
                        if (!picks.TryGetValue(set, out int p)) picks[set] = p = rng.Next(count);
                        if (useMat && set.options[p]) { mat = set.options[p]; tint = mat.GetColor("_BaseColor"); }
                        else if (!useMat) tint = set.colors[p];
                    }
                    if (mat.renderQueue > 2400 || mat.name.Contains("Glass")) tint = new Color(0.09f, 0.11f, 0.13f); // kính: khối tối đục
                    else if (isPaint) tint = bike ? t.colors[rng.Next(t.colors.Length)] : Color.white;
                    var tex = mat.HasProperty("_BaseMap") ? mat.GetTexture("_BaseMap") : null;
                    var px = tex && uv.Length > 0 && !(mat.renderQueue > 2400) ? Pixels(tex) : null;
                    foreach (int i in mesh.GetTriangles(s))
                    {
                        var c = tint;
                        if (px != null)
                        {
                            int x = Mathf.Min(SampleSize - 1, (int)(Mathf.Repeat(uv[i].x, 1f) * SampleSize)), y = Mathf.Min(SampleSize - 1, (int)(Mathf.Repeat(uv[i].y, 1f) * SampleSize));
                            c *= px[y * SampleSize + x];
                        }
                        c.a = isPaint && !bike ? 1f : 0f;
                        full.idx.Add(full.pos.Count);
                        full.pos.Add(m.MultiplyPoint3x4(v[i]));
                        full.col.Add(c);
                    }
                }
            }
            Object.DestroyImmediate(inst);

            var outer = Weld(full, VisibleTriangles(full));
            var temp = outer.ToMesh("temp");
            temp.RecalculateNormals();
            var low = Simplify(temp, target);
            var res = new Geo();
            // Tách đỉnh theo mặt (flat): ít tam giác thì cạnh xe rõ hơn pháp tuyến nội suy, màu không loang qua ranh giới
            var lv = low.vertices; var lc = low.colors; var tri = low.triangles;
            for (int i = 0; i < tri.Length; i += 3)
            {
                var n = Vector3.Cross(lv[tri[i + 1]] - lv[tri[i]], lv[tri[i + 2]] - lv[tri[i]]).normalized;
                for (int k = 0; k < 3; k++) { res.idx.Add(res.pos.Count); res.pos.Add(lv[tri[i + k]]); res.nrm.Add(n); res.col.Add(lc[tri[i + k]]); }
            }
            AddBlobShadow(res, t);
            return res.ToMesh(prefab.name);
        }

        /// <summary>Bóng giả: elip tối sát mặt đường, nằm ngay trong mesh xe nên không tốn draw call.</summary>
        static void AddBlobShadow(Geo g, VehicleType t)
        {
            const int n = 12;
            int c0 = g.pos.Count;
            var dark = new Color(0.16f, 0.16f, 0.17f, 0f);
            g.pos.Add(new Vector3(0, 0.04f, 0)); g.nrm.Add(Vector3.up); g.col.Add(dark);
            for (int i = 0; i < n; i++)
            {
                float a = i * Mathf.PI * 2f / n;
                // siêu elip: gần với hình chữ nhật của gầm xe hơn elip thường
                float x = Mathf.Sign(Mathf.Cos(a)) * Mathf.Sqrt(Mathf.Abs(Mathf.Cos(a))), z = Mathf.Sign(Mathf.Sin(a)) * Mathf.Sqrt(Mathf.Abs(Mathf.Sin(a)));
                g.pos.Add(new Vector3(x * t.width * 0.48f, 0.04f, z * t.length * 0.48f)); g.nrm.Add(Vector3.up); g.col.Add(dark);
            }
            for (int i = 0; i < n; i++) { g.idx.Add(c0); g.idx.Add(c0 + 1 + (i + 1) % n); g.idx.Add(c0 + 1 + i); }
        }

        /// <summary>Tam giác nhìn thấy được từ ngoài (bắn tia từ 26 hướng, không xét phía dưới gầm).</summary>
        static bool[] VisibleTriangles(Geo g)
        {
            var mesh = new Mesh { indexFormat = IndexFormat.UInt32 };
            mesh.SetVertices(g.pos); mesh.SetTriangles(g.idx, 0);
            var go = new GameObject("VisibilityProbe");
            // Scene đang mở không có collider nào gần chỗ này
            go.transform.position = new Vector3(0, 1000, 0);
            go.AddComponent<MeshCollider>().sharedMesh = mesh;
            Physics.SyncTransforms();
            var dirs = new List<Vector3>();
            for (int x = -1; x <= 1; x++) for (int y = 0; y <= 1; y++) for (int z = -1; z <= 1; z++) if (x != 0 || y != 0 || z != 0) dirs.Add(new Vector3(x, y * 0.7f, z).normalized);
            bool back = Physics.queriesHitBackfaces;
            Physics.queriesHitBackfaces = true;
            var vis = new bool[g.idx.Count / 3];
            for (int i = 0; i < vis.Length; i++)
            {
                var c = (g.pos[i * 3] + g.pos[i * 3 + 1] + g.pos[i * 3 + 2]) / 3f + go.transform.position;
                foreach (var d in dirs)
                    if (!Physics.Raycast(c + d * 20f, -d, 20f - 0.015f)) { vis[i] = true; break; }
            }
            Physics.queriesHitBackfaces = back;
            Object.DestroyImmediate(go);
            Object.DestroyImmediate(mesh);
            return vis;
        }

        static Geo Weld(Geo g, bool[] keep)
        {
            const float cell = 0.004f;
            var o = new Geo();
            var map = new Dictionary<Vector3Int, int>();
            for (int t = 0; t < keep.Length; t++)
            {
                if (!keep[t]) continue;
                var id = new int[3];
                for (int k = 0; k < 3; k++)
                {
                    var p = g.pos[t * 3 + k];
                    var key = Vector3Int.RoundToInt(p / cell);
                    if (!map.TryGetValue(key, out id[k])) { map[key] = id[k] = o.pos.Count; o.pos.Add(p); o.nrm.Add(Vector3.up); o.col.Add(g.col[t * 3 + k]); }
                }
                if (id[0] != id[1] && id[1] != id[2] && id[0] != id[2]) o.idx.AddRange(id);
            }
            return o;
        }

        /// <summary>Đọc texture (kể cả không bật Read/Write) thành mảng sRGB SampleSize².</summary>
        static Color[] Pixels(Texture tex)
        {
            if (texCache.TryGetValue(tex, out var px)) return px;
            var rt = RenderTexture.GetTemporary(SampleSize, SampleSize, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            Graphics.Blit(tex, rt);
            var prev = RenderTexture.active;
            RenderTexture.active = rt;
            var t = new Texture2D(SampleSize, SampleSize, TextureFormat.RGBA32, false);
            t.ReadPixels(new Rect(0, 0, SampleSize, SampleSize), 0, 0);
            t.Apply();
            RenderTexture.active = prev;
            RenderTexture.ReleaseTemporary(rt);
            px = t.GetPixels();
            Object.DestroyImmediate(t);
            return texCache[tex] = px;
        }
    }
}
