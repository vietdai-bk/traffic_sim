using System.Collections.Generic;
using System.IO;
using TrafficSim.Vehicles;
using UnityEditor;
using UnityEngine;

namespace TrafficSim.EditorTools
{
    /// <summary>
    /// Sinh biến thể texture cho model xe máy (chỉ có 1 model) để người lái / xe không giống hệt nhau:
    /// - Người lái: đổi màu vùng áo (vùng xanh dương của texture gốc, tách sạch khỏi da / quần).
    /// - Thân xe: đổi màu vùng sơn xám trung tính, giữ lốp đen và chi tiết mạ sáng.
    /// Màu mũ bảo hiểm random lúc chạy (VehicleType.materialVariants, không cần texture).
    /// Menu: TrafficSim/Build Motorbike Variants. IntersectionBuilder gọi Load() để gán vào loại xe máy.
    /// </summary>
    public static class MotorbikeVariantBuilder
    {
        public const string PrefabPath = "Assets/Prefabs/Vehicles/Motorbike_HondaVario.prefab";
        public const string OutTexDir = "Assets/Models/Vehicles/Textures/Motorbike_HondaVario/Variants";
        public const string OutMatDir = "Assets/Materials/VehicleVariants";
        const string RiderPrefix = "MotorbikeRider_", BodyPrefix = "MotorbikeBody_";
        const int RiderTexSize = 2048;

        // Áo: (tên, màu). Màu áo gốc (xanh dương) vẫn là một lựa chọn.
        static readonly (string name, Color c)[] Shirts =
        {
            ("White", new Color(0.92f, 0.92f, 0.9f)), ("Black", new Color(0.1f, 0.1f, 0.11f)), ("Red", new Color(0.75f, 0.12f, 0.12f)),
            ("Yellow", new Color(0.92f, 0.78f, 0.2f)), ("Green", new Color(0.2f, 0.5f, 0.25f)), ("Gray", new Color(0.5f, 0.5f, 0.52f)),
            ("Navy", new Color(0.1f, 0.14f, 0.32f)), ("Orange", new Color(0.92f, 0.45f, 0.12f)), ("Pink", new Color(0.92f, 0.55f, 0.7f)),
            ("SkyBlue", new Color(0.55f, 0.75f, 0.92f)), ("Maroon", new Color(0.4f, 0.1f, 0.12f)),
        };
        // Thân xe: màu sơn phổ biến của xe tay ga. Màu gốc (xám đen) vẫn là một lựa chọn.
        static readonly (string name, Color c)[] Bodies =
        {
            ("Red", new Color(0.75f, 0.08f, 0.08f)), ("White", new Color(0.95f, 0.95f, 0.95f)), ("Blue", new Color(0.1f, 0.25f, 0.6f)),
            ("Black", new Color(0.12f, 0.12f, 0.12f)), ("Silver", new Color(0.62f, 0.64f, 0.66f)),
        };

        [MenuItem("TrafficSim/Build Motorbike Variants")]
        public static void Build()
        {
            if (!FindSourceMaterials(out var riderMat, out var bodyMat)) return;
            EnsureFolder(OutTexDir);
            EnsureFolder(OutMatDir);

            var riderSrc = LoadFull(riderMat.GetTexture("_BaseMap"), RiderTexSize, out int rw);
            foreach (var (name, c) in Shirts)
                MakeVariant(riderMat, RecolorShirt(riderSrc, c), rw, RiderPrefix + name);

            var bodySrc = LoadFull(bodyMat.GetTexture("_BaseMap"), 0, out int bw);
            foreach (var (name, c) in Bodies)
                MakeVariant(bodyMat, RecolorBody(bodySrc, c), bw, BodyPrefix + name);

            AssetDatabase.SaveAssets();
            Debug.Log($"[MotorbikeVariantBuilder] {Shirts.Length} biến thể người lái, {Bodies.Length} biến thể thân xe → {OutMatDir}");
        }

        /// <summary>Bộ biến thể cho loại xe máy: vật liệu gốc + các vật liệu đã sinh, theo đúng tên slot của prefab.</summary>
        public static List<MaterialVariantSet> Load()
        {
            var list = new List<MaterialVariantSet>();
            if (!FindSourceMaterials(out var riderMat, out var bodyMat, quiet: true)) return list;
            AddSet(list, riderMat, RiderPrefix);
            AddSet(list, bodyMat, BodyPrefix);
            return list;
        }

        static void AddSet(List<MaterialVariantSet> list, Material original, string prefix)
        {
            var opts = new List<Material> { original };
            if (AssetDatabase.IsValidFolder(OutMatDir))
                foreach (var guid in AssetDatabase.FindAssets(prefix + " t:Material", new[] { OutMatDir }))
                {
                    var m = AssetDatabase.LoadAssetAtPath<Material>(AssetDatabase.GUIDToAssetPath(guid));
                    if (m && m.name.StartsWith(prefix)) opts.Add(m);
                }
            if (opts.Count > 1) list.Add(new MaterialVariantSet { materialName = original.name, options = opts.ToArray() });
        }

        // Slot người lái: vật liệu có texture mà vùng xanh dương (áo) chiếm phần đáng kể; slot thân xe: vật liệu có texture còn lại.
        static bool FindSourceMaterials(out Material rider, out Material body, bool quiet = false)
        {
            rider = body = null;
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(PrefabPath);
            if (!prefab) { if (!quiet) Debug.LogError($"[MotorbikeVariantBuilder] Không thấy {PrefabPath} (chạy TrafficSim/Build Vehicle Prefabs trước)"); return false; }
            foreach (var r in prefab.GetComponentsInChildren<Renderer>())
                foreach (var m in r.sharedMaterials)
                {
                    if (!m || !m.HasProperty("_BaseMap") || !m.GetTexture("_BaseMap")) continue;
                    if (m.name.StartsWith("tripo_material")) rider = m;
                    else if (m.name == "material") body = m;
                }
            if (!rider || !body) { if (!quiet) Debug.LogError("[MotorbikeVariantBuilder] Không tìm thấy vật liệu người lái / thân xe trong prefab"); return false; }
            return true;
        }

        // Đọc texture gốc từ file (không phụ thuộc kích thước import), thu nhỏ theo hệ số nguyên nếu lớn hơn maxSize.
        static Color[] LoadFull(Texture tex, int maxSize, out int size)
        {
            var path = AssetDatabase.GetAssetPath(tex);
            var t = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            t.LoadImage(File.ReadAllBytes(path));
            int w = t.width, f = maxSize > 0 && w > maxSize ? w / maxSize : 1;
            var src = t.GetPixels();
            Object.DestroyImmediate(t);
            size = w / f;
            if (f == 1) return src;
            var dst = new Color[size * size];
            float inv = 1f / (f * f);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    Color acc = Color.clear;
                    for (int dy = 0; dy < f; dy++)
                        for (int dx = 0; dx < f; dx++)
                            acc += src[(y * f + dy) * w + x * f + dx];
                    dst[y * size + x] = acc * inv;
                }
            return dst;
        }

        // Áo: vùng hue xanh dương (190°–240°), đủ bão hòa. Giữ biến thiên sáng tối của nếp vải, thay hue / độ bão hòa / độ sáng trung bình.
        static Color[] RecolorShirt(Color[] src, Color target)
        {
            const float refS = 0.60f, refV = 0.46f;
            Color.RGBToHSV(target, out float th, out float ts, out float tv);
            var dst = new Color[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                var c = src[i];
                Color.RGBToHSV(c, out float h, out float s, out float v);
                float hd = h * 360f;
                float w = Smooth(185f, 195f, hd) * (1f - Smooth(235f, 245f, hd)) * Smooth(0.2f, 0.3f, s);
                if (w <= 0f) { dst[i] = c; continue; }
                var n = Color.HSVToRGB(th, Mathf.Clamp01(ts * s / refS), Mathf.Clamp01(v * tv / refV));
                dst[i] = Color.Lerp(c, n, w);
            }
            return dst;
        }

        // Thân xe: vùng xám trung tính (độ bão hòa thấp, độ sáng vừa); lốp (tối) và chi tiết mạ (sáng) giữ nguyên.
        static Color[] RecolorBody(Color[] src, Color target)
        {
            const float refV = 0.35f;
            var dst = new Color[src.Length];
            for (int i = 0; i < src.Length; i++)
            {
                var c = src[i];
                Color.RGBToHSV(c, out _, out float s, out float v);
                float w = Smooth(0.16f, 0.22f, v) * (1f - Smooth(0.62f, 0.68f, v)) * (1f - Smooth(0.15f, 0.2f, s));
                if (w <= 0f) { dst[i] = c; continue; }
                float k = v / refV;
                var n = new Color(Mathf.Clamp01(target.r * k), Mathf.Clamp01(target.g * k), Mathf.Clamp01(target.b * k), c.a);
                dst[i] = Color.Lerp(c, n, w);
            }
            return dst;
        }

        static float Smooth(float a, float b, float x) => Mathf.Clamp01((x - a) / (b - a));

        static void MakeVariant(Material original, Color[] pixels, int size, string name)
        {
            var tex = new Texture2D(size, size, TextureFormat.RGB24, false);
            tex.SetPixels(pixels);
            tex.Apply();
            string texPath = $"{OutTexDir}/{name}.jpg";
            File.WriteAllBytes(texPath, tex.EncodeToJPG(90));
            Object.DestroyImmediate(tex);
            AssetDatabase.ImportAsset(texPath);
            var imp = (TextureImporter)AssetImporter.GetAtPath(texPath);
            imp.sRGBTexture = true;
            imp.maxTextureSize = size;
            imp.SaveAndReimport();

            string matPath = $"{OutMatDir}/{name}.mat";
            var mat = AssetDatabase.LoadAssetAtPath<Material>(matPath);
            if (!mat) { mat = new Material(original); AssetDatabase.CreateAsset(mat, matPath); }
            else mat.CopyPropertiesFromMaterial(original);
            var loaded = AssetDatabase.LoadAssetAtPath<Texture2D>(texPath);
            mat.SetTexture("_BaseMap", loaded);
            if (mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", loaded);
            mat.name = name;
            EditorUtility.SetDirty(mat);
        }

        static void EnsureFolder(string path)
        {
            if (AssetDatabase.IsValidFolder(path)) return;
            var parent = Path.GetDirectoryName(path).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(path));
        }
    }
}
