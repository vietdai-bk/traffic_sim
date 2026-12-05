using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TrafficSim.EditorTools
{
    /// <summary>
    /// Asset thật từ Poly Haven (CC0) trong Assets/ThirdParty/PolyHaven:
    /// - Prop (FBX + texture): tạo material URP Lit (base, normal, mask metallic/smoothness, alpha) và prefab gốc ở tâm đáy.
    /// - Texture PBR (mặt đường, vỉa hè, bó vỉa, vữa tường): ApplySurface / ApplyWallDetail cho material của IntersectionBuilder.
    /// Thiếu file thì trả null / false để IntersectionBuilder dùng hình procedural như cũ.
    /// Tải asset: script python trong lịch sử dự án (api.polyhaven.com/files/&lt;id&gt;), FBX 1k, texture 2k.
    /// </summary>
    public static class PropBuilder
    {
        public const string Root = "Assets/ThirdParty/PolyHaven";
        const string PrefabDir = "Assets/Prefabs/Props";
        const string MatDir = "Assets/Materials/Props";
        const string GenDir = "Assets/ThirdParty/PolyHaven/Generated";

        /// <summary>Prop: id Poly Haven, chỉ giữ renderer dùng các material này (null = tất cả).</summary>
        static readonly Dictionary<string, string[]> Keep = new Dictionary<string, string[]>
        {
            ["metal_trash_can"] = new[] { "metal_trash_can" },          // bỏ bản rỉ sét đặt cạnh
            ["potted_plant_02"] = null,
            ["planter_box_01"] = null,
            ["rollershutter_door"] = new[] { "rollershutter_door" },    // bỏ lớp graffiti
        };

        /// <summary>Bỏ các phần có tên chứa chuỗi này (vd. nắp thùng rác dựng cạnh thân thùng trong file gốc).</summary>
        static readonly Dictionary<string, string[]> Drop = new Dictionary<string, string[]>
        {
            ["metal_trash_can"] = new[] { "_lid" },
        };

        [MenuItem("TrafficSim/Build Props (Poly Haven)")]
        public static void BuildAllMenu()
        {
            foreach (var id in Keep.Keys) Get(id, true);
            AssetDatabase.SaveAssets();
        }

        /// <summary>Prefab của prop (tạo nếu chưa có hoặc rebuild = true). null nếu thiếu FBX.</summary>
        public static GameObject Get(string id, bool rebuild = false)
        {
            string prefabPath = $"{PrefabDir}/{id}.prefab";
            if (!rebuild)
            {
                var existing = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
                if (existing) return existing;
            }
            string fbx = $"{Root}/Models/{id}/{id}_1k.fbx";
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbx);
            if (!model) return null;
            Ensure(PrefabDir); Ensure(MatDir); Ensure(GenDir);

            var inst = (GameObject)PrefabUtility.InstantiatePrefab(model);
            PrefabUtility.UnpackPrefabInstance(inst, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
            Keep.TryGetValue(id, out var keep);
            Drop.TryGetValue(id, out var drop);
            var matCache = new Dictionary<string, Material>();
            foreach (var r in inst.GetComponentsInChildren<Renderer>(true))
            {
                var mats = r.sharedMaterials;
                bool used = keep == null;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (!mats[i]) continue;
                    string name = mats[i].name;
                    if (keep != null && System.Array.IndexOf(keep, name) >= 0) used = true;
                    if (!matCache.TryGetValue(name, out var m)) matCache[name] = m = BuildMaterial(id, name);
                    if (m) mats[i] = m;
                }
                if (drop != null) foreach (var d in drop) if (r.name.Contains(d)) used = false;
                if (!used) { Object.DestroyImmediate(r.gameObject); continue; }
                r.sharedMaterials = mats;
                r.shadowCastingMode = ShadowCastingMode.On;
            }

            // gốc prefab = tâm đáy của bounds
            var rs = inst.GetComponentsInChildren<Renderer>();
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            var root = new GameObject(id);
            inst.transform.SetParent(root.transform, true);
            inst.transform.position -= new Vector3(b.center.x, b.min.y, b.center.z);
            var prefab = PrefabUtility.SaveAsPrefabAsset(root, prefabPath);
            Object.DestroyImmediate(root);
            Debug.Log($"[PropBuilder] {id}: {rs.Length} renderer, size {b.size:F2}, {matCache.Count} material → {prefabPath}");
            return prefab;
        }

        // ---------- material ----------

        static Material BuildMaterial(string id, string matName)
        {
            string dir = $"{Root}/Models/{id}/textures";
            var diff = FindTex(dir, matName, "diff");
            if (!diff) return null;
            var nor = FindTex(dir, matName, "nor_gl");
            var rough = FindTex(dir, matName, "rough");
            var metal = FindTex(dir, matName, "metal");
            var alpha = FindTex(dir, matName, "alpha");
            if (nor) SetImport(nor, TextureImporterType.NormalMap, false, false);
            SetImport(diff, TextureImporterType.Default, true, alpha != null);
            if (rough) SetImport(rough, TextureImporterType.Default, false, true);
            if (metal) SetImport(metal, TextureImporterType.Default, false, true);
            if (alpha) SetImport(alpha, TextureImporterType.Default, false, true);
            diff = Reload(diff); rough = Reload(rough); metal = Reload(metal); alpha = Reload(alpha); nor = Reload(nor);

            string path = $"{MatDir}/{matName}.mat";
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!m) { m = new Material(Shader.Find("Universal Render Pipeline/Lit")); AssetDatabase.CreateAsset(m, path); }
            m.SetColor("_BaseColor", Color.white);
            m.SetTexture("_BaseMap", alpha ? CombineAlpha(diff, alpha, matName) : diff);
            if (nor) { m.SetTexture("_BumpMap", nor); m.SetFloat("_BumpScale", 1f); m.EnableKeyword("_NORMALMAP"); }
            if (rough || metal)
            {
                m.SetTexture("_MetallicGlossMap", MaskMap(metal, rough, matName));
                m.EnableKeyword("_METALLICSPECGLOSSMAP");
                m.SetFloat("_Smoothness", 1f); // nhân với alpha của mask
                m.SetFloat("_Metallic", 1f);
            }
            else { m.SetFloat("_Smoothness", 0.3f); m.SetFloat("_Metallic", 0f); }
            if (alpha)
            {
                m.SetFloat("_AlphaClip", 1f); m.SetFloat("_Cutoff", 0.5f); m.EnableKeyword("_ALPHATEST_ON");
                m.SetFloat("_Cull", (float)CullMode.Off);
                m.renderQueue = (int)RenderQueue.AlphaTest;
                m.SetOverrideTag("RenderType", "TransparentCutout");
            }
            EditorUtility.SetDirty(m);
            return m;
        }

        static Texture2D FindTex(string dir, string matName, string kind)
        {
            foreach (var ext in new[] { "jpg", "png", "exr" })
            {
                var t = AssetDatabase.LoadAssetAtPath<Texture2D>($"{dir}/{matName}_{kind}_1k.{ext}");
                if (t) return t;
            }
            return null;
        }

        static Texture2D Reload(Texture2D t) => t ? AssetDatabase.LoadAssetAtPath<Texture2D>(AssetDatabase.GetAssetPath(t)) : null;

        static void SetImport(Texture2D t, TextureImporterType type, bool srgb, bool readable)
        {
            var imp = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GetAssetPath(t));
            if (imp.textureType == type && imp.sRGBTexture == srgb && imp.isReadable == readable) return;
            imp.textureType = type;
            if (type != TextureImporterType.NormalMap) imp.sRGBTexture = srgb;
            imp.isReadable = readable;
            imp.SaveAndReimport();
        }

        /// <summary>URP Lit mask: R = metallic, A = smoothness (1 - roughness).</summary>
        static Texture2D MaskMap(Texture2D metal, Texture2D rough, string name)
        {
            var src = rough ? rough : metal;
            int w = src.width, h = src.height;
            var mp = metal ? Resample(metal, w, h) : null;
            var rp = rough ? Resample(rough, w, h) : null;
            var o = new Color[w * h];
            for (int i = 0; i < o.Length; i++)
                o[i] = new Color(mp != null ? mp[i].r : 0f, 1f, 0f, rp != null ? 1f - rp[i].r : 0.3f);
            return WritePng(o, w, h, $"{GenDir}/{name}_mask.png", false);
        }

        static Texture2D CombineAlpha(Texture2D diff, Texture2D alpha, string name)
        {
            int w = diff.width, h = diff.height;
            var d = diff.GetPixels();
            var a = Resample(alpha, w, h);
            for (int i = 0; i < d.Length; i++) d[i].a = a[i].r;
            return WritePng(d, w, h, $"{GenDir}/{name}_basealpha.png", true);
        }

        static Color[] Resample(Texture2D t, int w, int h)
        {
            if (t.width == w && t.height == h) return t.GetPixels();
            var o = new Color[w * h];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    o[y * w + x] = t.GetPixelBilinear((x + 0.5f) / w, (y + 0.5f) / h);
            return o;
        }

        static Texture2D WritePng(Color[] px, int w, int h, string path, bool srgb)
        {
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false, !srgb);
            t.SetPixels(px);
            t.Apply();
            File.WriteAllBytes(path, t.EncodeToPNG());
            Object.DestroyImmediate(t);
            AssetDatabase.ImportAsset(path);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.sRGBTexture = srgb;
            imp.alphaSource = TextureImporterAlphaSource.FromInput;
            imp.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        // ---------- texture bề mặt ----------

        static Texture2D SurfTex(string id, string kind) =>
            AssetDatabase.LoadAssetAtPath<Texture2D>($"{Root}/Textures/{id}/{id}_{kind}_2k.jpg");

        /// <summary>
        /// Gán texture PBR (màu, normal, AO) cho material bề mặt, lặp mỗi `meters` mét (UV của mặt đường tính theo mét).
        /// Độ bóng để hằng số (không dùng roughness map) vì WorldLighting chỉnh _Smoothness khi mặt đường ướt.
        /// </summary>
        public static bool ApplySurface(Material m, string id, float meters, float normalScale = 1f, float smoothness = 0.15f, float tint = 1f)
        {
            var diff = SurfTex(id, "diff");
            if (!diff) return false;
            var nor = SurfTex(id, "nor_gl");
            var ao = SurfTex(id, "ao");
            if (nor) SetImport(nor, TextureImporterType.NormalMap, false, false);
            if (ao) SetImport(ao, TextureImporterType.Default, false, false);
            var scale = Vector2.one / meters;
            m.SetTexture("_BaseMap", diff);
            m.SetTextureScale("_BaseMap", scale);
            m.SetColor("_BaseColor", new Color(tint, tint, tint, 1f));
            if (nor) { m.SetTexture("_BumpMap", Reload(nor)); m.SetFloat("_BumpScale", normalScale); m.EnableKeyword("_NORMALMAP"); }
            if (ao) { m.SetTexture("_OcclusionMap", Reload(ao)); m.SetFloat("_OcclusionStrength", 1f); m.EnableKeyword("_OCCLUSIONMAP"); }
            m.SetTexture("_MetallicGlossMap", null);
            m.DisableKeyword("_METALLICSPECGLOSSMAP");
            m.SetFloat("_Smoothness", smoothness);
            m.SetFloat("_Metallic", 0f);
            EditorUtility.SetDirty(m);
            return true;
        }

        /// <summary>
        /// Lớp vữa trát (detail map URP Lit) chồng lên texture mặt tiền: albedo xám quanh 0.5 nhân x2 + normal chi tiết,
        /// lặp mỗi `meters` mét. Giữ nguyên base map (cửa sổ) và emission map (cửa sổ sáng đèn ban đêm).
        /// </summary>
        public static bool ApplyWallDetail(Material m, string id, float meters, float normalScale = 0.8f)
        {
            var diff = SurfTex(id, "diff");
            if (!diff) return false;
            var nor = SurfTex(id, "nor_gl");
            if (nor) SetImport(nor, TextureImporterType.NormalMap, false, false);
            m.SetTexture("_DetailAlbedoMap", GrayDetail(diff, id));
            m.SetTextureScale("_DetailAlbedoMap", Vector2.one / meters);
            m.SetFloat("_DetailAlbedoMapScale", 1f);
            if (nor) { m.SetTexture("_DetailNormalMap", Reload(nor)); m.SetFloat("_DetailNormalMapScale", normalScale); }
            m.EnableKeyword("_DETAIL_MULX2");
            EditorUtility.SetDirty(m);
            return true;
        }

        /// <summary>Albedo chi tiết: ảnh xám, trung bình 0.5 (sRGB) để nhân x2 không làm đổi độ sáng chung.</summary>
        static Texture2D GrayDetail(Texture2D diff, string id)
        {
            string path = $"{GenDir}/{id}_detail.png";
            var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (existing) return existing;
            Ensure(GenDir);
            SetImport(diff, TextureImporterType.Default, true, true);
            diff = Reload(diff);
            int w = 1024, h = 1024;
            var px = Resample(diff, w, h);
            double sum = 0;
            for (int i = 0; i < px.Length; i++) { float g = px[i].grayscale; px[i] = new Color(g, g, g, 1f); sum += g; }
            float k = 0.5f / Mathf.Max(1e-3f, (float)(sum / px.Length));
            for (int i = 0; i < px.Length; i++) { float g = Mathf.Clamp01(0.5f + (px[i].r * k - 0.5f) * 0.7f); px[i] = new Color(g, g, g, 1f); }
            var t = WritePng(px, w, h, path, true);
            var imp = (TextureImporter)AssetImporter.GetAtPath(path);
            imp.wrapMode = TextureWrapMode.Repeat;
            imp.SaveAndReimport();
            SetImport(diff, TextureImporterType.Default, true, false);
            return AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        }

        static void Ensure(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            Ensure(Path.GetDirectoryName(path).Replace('\\', '/'));
            AssetDatabase.CreateFolder(Path.GetDirectoryName(path).Replace('\\', '/'), Path.GetFileName(path));
        }
    }
}
