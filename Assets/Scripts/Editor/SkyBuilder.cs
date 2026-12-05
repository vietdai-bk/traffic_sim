using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace TrafficSim.EditorTools
{
    /// <summary>
    /// Chuẩn bị bầu trời HDRI cho WorldLighting:
    /// - đọc HDRI gốc (Assets/Textures/HDRI/Source/*.hdr, Poly Haven, CC0);
    /// - xóa mặt trời trong ảnh (ghìm điểm sáng vượt phân vị cao) vì đĩa mặt trời do shader tự vẽ theo giờ;
    /// - chuẩn hóa để trung bình bầu trời phía trên = TargetSky; ghi EXR rồi import thành cubemap (có convolution cho phản chiếu);
    /// - chiếu ảnh lên SH bậc 2 làm ánh sáng môi trường (chuẩn hóa để hướng lên có độ sáng TargetAmbientUp).
    /// Kết quả dùng trong IntersectionBuilder (skybox, phản chiếu mặc định, WorldLighting.baseAmbientSH / overcastAmbientSH).
    /// </summary>
    public static class SkyBuilder
    {
        public const string Dir = "Assets/Textures/HDRI";
        public const string ClearName = "kloofendal_48d_partly_cloudy_puresky";
        public const string OvercastName = "kloofendal_overcast_puresky";
        const string MaterialPath = "Assets/Materials/SkyHDRI.mat";
        const float TargetSky = 1.0f;          // độ sáng trung bình bầu trời phía trên sau chuẩn hóa
        const float TargetAmbientUp = 0.22f;   // độ sáng ánh sáng môi trường hướng lên (gần bằng bầu trời procedural cũ)
        const float SunPercentile = 0.997f;

        public class Result
        {
            public Material sky;
            public Cubemap clear, overcast;
            public float[] clearSH, overcastSH;
        }

        /// <summary>null nếu thiếu file HDRI gốc (khi đó dùng bầu trời procedural).</summary>
        public static Result Ensure()
        {
            var r = new Result();
            r.clear = Process(ClearName, float.PositiveInfinity, out r.clearSH);
            // ảnh âm u có quầng sáng mặt trời rộng: ghìm mạnh hơn (tối đa 2x trung vị) để trời mưa không bị chói trắng
            r.overcast = Process(OvercastName, 2f, out r.overcastSH);
            if (!r.clear || !r.overcast) return null;

            var shader = Shader.Find("TrafficSim/SkyHDRI");
            if (!shader) { Debug.LogError("[SkyBuilder] Không tìm thấy shader TrafficSim/SkyHDRI"); return null; }
            var m = AssetDatabase.LoadAssetAtPath<Material>(MaterialPath);
            if (!m) { m = new Material(shader); AssetDatabase.CreateAsset(m, MaterialPath); }
            m.shader = shader;
            m.SetTexture("_CubeClear", r.clear);
            m.SetTexture("_CubeOvercast", r.overcast);
            EditorUtility.SetDirty(m);
            r.sky = m;
            return r;
        }

        /// <param name="maxOverMedian">Ngưỡng ghìm tối đa = trung vị x hệ số này (∞ = chỉ theo phân vị)</param>
        static Cubemap Process(string name, float maxOverMedian, out float[] sh)
        {
            sh = null;
            string src = $"{Dir}/Source/{name}_2k.hdr";
            string dst = $"{Dir}/{name}_sky.exr";
            if (!File.Exists(src))
            {
                Debug.LogWarning($"[SkyBuilder] Thiếu {src} — tải từ https://polyhaven.com/a/{name} (2k .hdr)");
                return null;
            }
            // HDRI gốc: đọc được, không nén, không mip (chỉ dùng trong Editor, không vào bản build)
            var imp = (TextureImporter)AssetImporter.GetAtPath(src);
            if (!imp.isReadable || imp.textureCompression != TextureImporterCompression.Uncompressed || imp.mipmapEnabled || imp.textureShape != TextureImporterShape.Texture2D)
            {
                imp.textureShape = TextureImporterShape.Texture2D;
                imp.isReadable = true;
                imp.textureCompression = TextureImporterCompression.Uncompressed;
                imp.mipmapEnabled = false;
                imp.maxTextureSize = 2048;
                imp.SaveAndReimport();
            }
            var tex = AssetDatabase.LoadAssetAtPath<Texture2D>(src);
            int W = tex.width, H = tex.height;
            var px = tex.GetPixels();

            // phân vị độ sáng nửa trên để tìm ngưỡng xóa mặt trời
            var lums = new List<float>(W * H / 2);
            for (int y = H / 2; y < H; y++)
                for (int x = 0; x < W; x++) lums.Add(Lum(px[y * W + x]));
            lums.Sort();
            float p50 = lums[lums.Count / 2];
            float cap = Mathf.Max(lums[(int)(lums.Count * SunPercentile)], p50 * 3f);
            cap = Mathf.Max(p50 * 1.2f, Mathf.Min(cap, p50 * maxOverMedian));
            int clamped = 0;
            for (int i = 0; i < px.Length; i++)
            {
                float l = Lum(px[i]);
                if (l > cap) { px[i] *= cap / l; px[i].a = 1f; clamped++; }
            }
            double sum = 0; int n = 0;
            for (int y = H / 2; y < H; y++)
                for (int x = 0; x < W; x++) { sum += Lum(px[y * W + x]); n++; }
            float scale = TargetSky / Mathf.Max(1e-4f, (float)(sum / n));
            for (int i = 0; i < px.Length; i++) { var c = px[i] * scale; c.a = 1f; px[i] = c; }

            sh = ProjectSH(px, W, H);

            if (!File.Exists(dst))
            {
                var outTex = new Texture2D(W, H, TextureFormat.RGBAFloat, false, true);
                outTex.SetPixels(px);
                outTex.Apply();
                File.WriteAllBytes(dst, outTex.EncodeToEXR(Texture2D.EXRFlags.CompressZIP));
                Object.DestroyImmediate(outTex);
                AssetDatabase.ImportAsset(dst);
                var ci = (TextureImporter)AssetImporter.GetAtPath(dst);
                ci.textureShape = TextureImporterShape.TextureCube;
                ci.generateCubemap = TextureImporterGenerateCubemap.AutoCubemap;
                var st = new TextureImporterSettings();
                ci.ReadTextureSettings(st);
                st.cubemapConvolution = TextureImporterCubemapConvolution.Specular; // mip mờ dần cho phản chiếu bề mặt nhám
                ci.SetTextureSettings(st);
                ci.mipmapEnabled = true;
                ci.maxTextureSize = 2048;
                ci.textureCompression = TextureImporterCompression.CompressedHQ;
                ci.SaveAndReimport();
                Debug.Log($"[SkyBuilder] {name}: {W}x{H}, xóa mặt trời {clamped} px (ngưỡng {cap:F2}, trung vị {p50:F2}), scale {scale:F3} → {dst}");
            }
            return AssetDatabase.LoadAssetAtPath<Cubemap>(dst);
        }

        static float Lum(Color c) => 0.2126f * c.r + 0.7152f * c.g + 0.0722f * c.b;

        /// <summary>Ảnh equirect → SH bậc 2 (dạng ánh sáng môi trường của Unity), chuẩn hóa theo TargetAmbientUp.</summary>
        static float[] ProjectSH(Color[] px, int W, int H)
        {
            // AddDirectionalLight nhận hướng tới nguồn sáng hay ngược lại? Thử một lần để chắc chắn.
            var test = new SphericalHarmonicsL2();
            test.AddDirectionalLight(Vector3.up, Color.white, 1f);
            float sign = Eval(test, Vector3.up).grayscale >= Eval(test, Vector3.down).grayscale ? 1f : -1f;

            const int step = 8;
            int w = W / step, h = H / step;
            var sh = new SphericalHarmonicsL2();
            var unit = new SphericalHarmonicsL2(); // môi trường trắng đều, để chuẩn hóa
            for (int y = 0; y < h; y++)
            {
                float v = (y + 0.5f) / h;                    // 0 = đáy ảnh (hướng xuống), 1 = đỉnh
                float el = (v - 0.5f) * Mathf.PI;
                float cosEl = Mathf.Cos(el);
                float dOmega = (2f * Mathf.PI / w) * (Mathf.PI / h) * cosEl;
                for (int x = 0; x < w; x++)
                {
                    float az = ((x + 0.5f) / w) * 2f * Mathf.PI;
                    var dir = new Vector3(Mathf.Sin(az) * cosEl, Mathf.Sin(el), Mathf.Cos(az) * cosEl) * sign;
                    var c = px[(y * step) * W + x * step];
                    sh.AddDirectionalLight(dir, c, dOmega);
                    unit.AddDirectionalLight(dir, Color.white, dOmega);
                }
            }
            float u = Eval(unit, Vector3.up).grayscale;
            sh *= 1f / Mathf.Max(1e-6f, u);
            float up = Lum(Eval(sh, Vector3.up));
            sh *= TargetAmbientUp / Mathf.Max(1e-6f, up);
            return World.WorldLighting.SaveAmbient(sh);
        }

        static Color Eval(SphericalHarmonicsL2 sh, Vector3 dir)
        {
            var res = new Color[1];
            sh.Evaluate(new[] { dir }, res);
            return res[0];
        }
    }
}
