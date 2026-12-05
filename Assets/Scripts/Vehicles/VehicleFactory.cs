using System.Collections.Generic;
using UnityEngine;

namespace TrafficSim.Vehicles
{
    /// <summary>Bộ vật liệu dùng cho xe (gán từ IntersectionBuilder).</summary>
    [System.Serializable]
    public class VehicleMaterials
    {
        [Tooltip("Sơn xe (kim loại, bóng) – màu đặt qua MaterialPropertyBlock")] public Material paint;
        public Material glass, tire, rim, trim, headlight, taillight;
        [Tooltip("Vải quần áo (mờ)")] public Material cloth;
        [Tooltip("Mũ bảo hiểm (nhựa bóng vừa)")] public Material helmet;
        [Tooltip("Thùng hàng xe tải (mờ)")] public Material cargo;
    }

    /// <summary>
    /// Dựng hình xe thủ tục: thân xe là mesh đùn từ biên dạng nhìn ngang (mui, kính lái, cốp),
    /// nóc thu hẹp, cửa kính riêng; bánh có lốp + la-zăng; xe máy có người lái đầy đủ tay chân.
    /// Mesh được cache theo loại xe.
    /// </summary>
    public static class VehicleFactory
    {
        static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        static readonly Dictionary<string, Mesh> cache = new Dictionary<string, Mesh>();
        static Mesh cubeMesh, cylMesh, sphereMesh, capsuleMesh;

        // ---------- biên dạng thân xe ----------
        class Profile
        {
            public Vector2[] pts;              // (z, y), đi từ đuôi dưới → nóc → đầu dưới
            public (int, int)[] glassSegs;     // các cạnh biên dạng là kính (kính lái, kính hậu)
            public Vector2[] sideWindow;       // đa giác cửa sổ hông (z, y)
            public float beltY, topTaper = 0.85f;
        }

        static Profile GetProfile(VehicleType t)
        {
            float L = t.length, H = t.height, hl = L / 2;
            switch (t.kind)
            {
                case VehicleKind.SUV:
                    return new Profile
                    {
                        pts = new[] { new Vector2(-hl, 0.42f), new Vector2(-hl, 1.05f), new Vector2(-hl + 0.15f, H), new Vector2(hl - 1.65f, H),
                                      new Vector2(hl - 0.95f, 1.12f), new Vector2(hl - 0.15f, 1.0f), new Vector2(hl, 0.82f), new Vector2(hl, 0.42f) },
                        glassSegs = new[] { (1, 2), (3, 4) },
                        sideWindow = new[] { new Vector2(-hl + 0.3f, 1.12f), new Vector2(-hl + 0.3f, H - 0.08f), new Vector2(hl - 1.7f, H - 0.08f), new Vector2(hl - 1.05f, 1.14f) },
                        beltY = 1.08f, topTaper = 0.9f,
                    };
                case VehicleKind.Bus:
                    return new Profile
                    {
                        pts = new[] { new Vector2(-hl, 0.35f), new Vector2(-hl, H - 0.12f), new Vector2(-hl + 0.12f, H), new Vector2(hl - 0.25f, H),
                                      new Vector2(hl, H - 0.3f), new Vector2(hl, 0.35f) },
                        glassSegs = new (int, int)[0],
                        sideWindow = new[] { new Vector2(-hl + 0.5f, 1.55f), new Vector2(-hl + 0.5f, H - 0.35f), new Vector2(hl - 0.6f, H - 0.35f), new Vector2(hl - 0.6f, 1.55f) },
                        beltY = H, topTaper = 0.97f,
                    };
                case VehicleKind.Truck: // chỉ cabin, nằm ở đầu xe
                {
                    float cz = hl - 2.2f, ch = H - 0.15f;
                    return new Profile
                    {
                        pts = new[] { new Vector2(cz, 0.6f), new Vector2(cz, ch - 0.1f), new Vector2(cz + 0.1f, ch), new Vector2(hl - 0.3f, ch),
                                      new Vector2(hl, ch - 0.5f), new Vector2(hl, 0.6f) },
                        glassSegs = new (int, int)[0],
                        sideWindow = new[] { new Vector2(hl - 1.25f, 1.75f), new Vector2(hl - 1.25f, ch - 0.35f), new Vector2(hl - 0.45f, ch - 0.35f), new Vector2(hl - 0.2f, 1.75f) },
                        beltY = ch, topTaper = 0.96f,
                    };
                }
                default: // sedan
                    return new Profile
                    {
                        pts = new[] { new Vector2(-hl, 0.32f), new Vector2(-hl, 0.8f), new Vector2(-hl + 0.15f, 0.92f), new Vector2(-hl + 0.95f, 0.96f),
                                      new Vector2(-hl + 1.55f, H), new Vector2(hl - 1.95f, H), new Vector2(hl - 1.2f, 0.98f),
                                      new Vector2(hl - 0.25f, 0.84f), new Vector2(hl, 0.7f), new Vector2(hl, 0.32f) },
                        glassSegs = new[] { (3, 4), (5, 6) },
                        sideWindow = new[] { new Vector2(-hl + 1.05f, 1.0f), new Vector2(-hl + 1.6f, H - 0.06f), new Vector2(hl - 2.0f, H - 0.06f), new Vector2(hl - 1.32f, 1.0f) },
                        beltY = 0.97f, topTaper = 0.84f,
                    };
            }
        }

        public static GameObject Build(VehicleType t, Color color, VehicleMaterials m, Transform parent, System.Random rng)
        {
            if (t.prefabs != null && t.prefabs.Length > 0)
            {
                var prefab = t.prefabs[rng.Next(t.prefabs.Length)];
                if (prefab)
                {
                    var inst = Object.Instantiate(prefab, parent, false);
                    inst.name = t.name;
                    ApplyPaint(inst, t, color);
                    ApplyVariants(inst, t, rng);
                    return inst;
                }
            }
            EnsurePrims();
            var root = new GameObject(t.name);
            root.transform.SetParent(parent, false);
            var paint = new MaterialPropertyBlock();
            paint.SetColor(BaseColorId, color);

            if (t.kind == VehicleKind.Motorbike) { BuildMotorbike(root, t, color, m, rng); return root; }

            float L = t.length, W = t.width, H = t.height, hl = L / 2;
            var prof = GetProfile(t);
            string key = $"{t.kind}_{L:F2}_{W:F2}_{H:F2}";
            if (!cache.TryGetValue(key + "_body", out var body))
            {
                body = ExtrudeProfile(prof, W);
                cache[key + "_body"] = body;
                cache[key + "_glass"] = GlassMesh(prof, W, t.kind);
            }
            Add(root, body, m.paint, Vector3.zero, Quaternion.identity, Vector3.one, paint);
            Add(root, cache[key + "_glass"], m.glass, Vector3.zero, Quaternion.identity, Vector3.one);

            // bánh xe
            float r = t.kind == VehicleKind.Bus || t.kind == VehicleKind.Truck ? 0.5f : t.kind == VehicleKind.SUV ? 0.38f : 0.32f;
            float over = t.kind == VehicleKind.Bus ? 2.4f : t.kind == VehicleKind.Truck ? 1.3f : 0.85f;
            float tw = r > 0.45f ? 0.3f : 0.22f;
            foreach (float sz in new[] { -1f, 1f })
            foreach (float sx in new[] { -1f, 1f })
            {
                // hốc bánh tối trên hông xe, lốp nhô ra ngoài mép thân một chút
                Add(root, cubeMesh, m.trim, new Vector3(sx * (W / 2 + 0.004f), r * 0.95f, sz * (hl - over)), Quaternion.identity, new Vector3(0.01f, r * 2.1f, r * 2.35f));
                Wheel(root, m, new Vector3(sx * (W / 2 - tw / 2 + 0.03f), r, sz * (hl - over)), r, tw);
            }

            // đèn
            float lightY = t.kind == VehicleKind.Bus ? 0.8f : t.kind == VehicleKind.Truck ? 0.9f : prof.pts[prof.pts.Length - 2].y - 0.12f;
            float rearY = t.kind == VehicleKind.Bus ? 0.9f : t.kind == VehicleKind.Truck ? 1.0f : prof.pts[1].y - 0.1f;
            foreach (float sx in new[] { -1f, 1f })
            {
                Add(root, cubeMesh, m.headlight, new Vector3(sx * (W / 2 - 0.3f), lightY, hl + 0.005f), Quaternion.identity, new Vector3(0.35f, 0.12f, 0.02f));
                Add(root, cubeMesh, m.taillight, new Vector3(sx * (W / 2 - 0.25f), rearY, -hl - 0.005f), Quaternion.identity, new Vector3(0.3f, 0.12f, 0.02f));
            }
            // cản trước/sau nhựa đen
            Add(root, cubeMesh, m.trim, new Vector3(0, 0.38f, hl - 0.02f), Quaternion.identity, new Vector3(W * 0.98f, 0.18f, 0.08f));
            Add(root, cubeMesh, m.trim, new Vector3(0, 0.38f, -hl + 0.02f), Quaternion.identity, new Vector3(W * 0.98f, 0.18f, 0.08f));

            if (t.kind == VehicleKind.Truck)
            {
                float cargoLen = L - 2.35f;
                var cargoCol = new MaterialPropertyBlock(); cargoCol.SetColor(BaseColorId, new Color(0.82f, 0.82f, 0.8f));
                Add(root, cubeMesh, m.cargo, new Vector3(0, 0.95f + (H - 0.95f) / 2, -hl + cargoLen / 2), Quaternion.identity, new Vector3(W, H - 0.95f, cargoLen), cargoCol);
                Add(root, cubeMesh, m.trim, new Vector3(0, 0.75f, -hl + cargoLen / 2), Quaternion.identity, new Vector3(W * 0.7f, 0.3f, cargoLen));
            }
            if (t.kind == VehicleKind.Car || t.kind == VehicleKind.SUV)
            {
                // gương chiếu hậu
                float mz = hl - (t.kind == VehicleKind.SUV ? 1.0f : 1.25f);
                foreach (float sx in new[] { -1f, 1f })
                    Add(root, cubeMesh, m.trim, new Vector3(sx * (W / 2 + 0.08f), prof.beltY + 0.08f, mz), Quaternion.identity, new Vector3(0.14f, 0.12f, 0.08f));
            }
            return root;
        }

        // ---------- xe máy + người lái ----------
        static void BuildMotorbike(GameObject root, VehicleType t, Color color, VehicleMaterials m, System.Random rng)
        {
            float L = t.length, r = 0.28f;
            var paint = new MaterialPropertyBlock(); paint.SetColor(BaseColorId, color);
            Wheel(root, m, new Vector3(0, r, L / 2 - r), r, 0.1f);
            Wheel(root, m, new Vector3(0, r, -L / 2 + r), r, 0.1f);
            // thân xe tay ga: sàn để chân, yếm trước, đuôi xe, yên
            Add(root, cubeMesh, m.trim, new Vector3(0, 0.38f, 0.05f), Quaternion.identity, new Vector3(0.32f, 0.1f, 0.6f));
            Add(root, cubeMesh, m.paint, new Vector3(0, 0.75f, L / 2 - 0.45f), Quaternion.Euler(-15, 0, 0), new Vector3(0.36f, 0.75f, 0.14f), paint);
            Add(root, cubeMesh, m.paint, new Vector3(0, 0.6f, -0.45f), Quaternion.identity, new Vector3(0.34f, 0.38f, 0.7f), paint);
            Add(root, cubeMesh, m.trim, new Vector3(0, 0.82f, -0.38f), Quaternion.identity, new Vector3(0.3f, 0.08f, 0.62f));
            Add(root, cubeMesh, m.trim, new Vector3(0, 1.08f, L / 2 - 0.42f), Quaternion.identity, new Vector3(0.62f, 0.04f, 0.04f));   // ghi-đông
            Add(root, cubeMesh, m.headlight, new Vector3(0, 1.0f, L / 2 - 0.36f), Quaternion.identity, new Vector3(0.14f, 0.08f, 0.04f));
            Add(root, cubeMesh, m.taillight, new Vector3(0, 0.72f, -L / 2 + 0.08f), Quaternion.identity, new Vector3(0.14f, 0.06f, 0.03f));

            // người lái (quần tối, áo màu ngẫu nhiên, mũ bảo hiểm màu ngẫu nhiên)
            Color shirt = Color.HSVToRGB((float)rng.NextDouble(), 0.25f + (float)rng.NextDouble() * 0.5f, 0.3f + (float)rng.NextDouble() * 0.6f);
            Color pants = Color.HSVToRGB(0.6f, (float)rng.NextDouble() * 0.3f, 0.12f + (float)rng.NextDouble() * 0.25f);
            Color helmet = Color.HSVToRGB((float)rng.NextDouble(), 0.3f + (float)rng.NextDouble() * 0.6f, 0.4f + (float)rng.NextDouble() * 0.6f);
            var shirtB = new MaterialPropertyBlock(); shirtB.SetColor(BaseColorId, shirt);
            var pantsB = new MaterialPropertyBlock(); pantsB.SetColor(BaseColorId, pants);
            var helmB = new MaterialPropertyBlock(); helmB.SetColor(BaseColorId, helmet);
            var skinB = new MaterialPropertyBlock(); skinB.SetColor(BaseColorId, new Color(0.78f, 0.6f, 0.47f));

            float hipY = 0.92f, hipZ = -0.25f;
            foreach (float sx in new[] { -1f, 1f })
            {
                // đùi: từ hông chéo về phía trước
                Limb(root, m.cloth, pantsB, new Vector3(sx * 0.12f, hipY, hipZ), new Vector3(sx * 0.14f, 0.85f, 0.2f), 0.15f);
                // cẳng chân: từ gối xuống sàn để chân
                Limb(root, m.cloth, pantsB, new Vector3(sx * 0.14f, 0.85f, 0.2f), new Vector3(sx * 0.13f, 0.45f, 0.15f), 0.12f);
                Add(root, cubeMesh, m.trim, new Vector3(sx * 0.13f, 0.47f, 0.2f), Quaternion.identity, new Vector3(0.1f, 0.07f, 0.22f));      // giày
            }
            // thân người hơi đổ về trước
            var shoulder = new Vector3(0, 1.45f, -0.12f);
            Limb(root, m.cloth, shirtB, new Vector3(0, hipY, hipZ), shoulder, 0.36f, 0.22f);
            foreach (float sx in new[] { -1f, 1f })
            {
                var sh = new Vector3(sx * 0.2f, 1.4f, -0.12f);
                var elbow = new Vector3(sx * 0.25f, 1.18f, 0.12f);
                var hand = new Vector3(sx * 0.27f, 1.1f, L / 2 - 0.44f);
                Limb(root, m.cloth, shirtB, sh, elbow, 0.1f);
                Limb(root, m.cloth, shirtB, elbow, hand, 0.09f);
                Add(root, sphereMesh, m.cloth, hand, Quaternion.identity, Vector3.one * 0.09f, skinB);
            }
            Add(root, cylMesh, m.cloth, new Vector3(0, 1.52f, -0.1f), Quaternion.identity, new Vector3(0.11f, 0.05f, 0.11f), skinB);   // cổ
            Add(root, sphereMesh, m.helmet, new Vector3(0, 1.68f, -0.08f), Quaternion.identity, new Vector3(0.27f, 0.28f, 0.3f), helmB);
            Add(root, sphereMesh, m.glass, new Vector3(0, 1.66f, 0.03f), Quaternion.identity, new Vector3(0.22f, 0.13f, 0.12f));       // kính mũ
        }

        // khối hộp nối 2 điểm (tay, chân, thân)
        static void Limb(GameObject root, Material mat, MaterialPropertyBlock mpb, Vector3 a, Vector3 b, float w, float d = -1f)
        {
            var dir = b - a;
            var rot = Quaternion.LookRotation(dir.normalized, Vector3.up) * Quaternion.Euler(90, 0, 0);
            // capsule cao 2 đơn vị (gồm 2 bán cầu) → scale.y = nửa chiều dài
            Add(root, capsuleMesh, mat, (a + b) * 0.5f, rot, new Vector3(w, (dir.magnitude + w) * 0.5f, d > 0 ? d : w), mpb);
        }

        static void Wheel(GameObject root, VehicleMaterials m, Vector3 pos, float r, float width = 0.24f)
        {
            var rot = Quaternion.Euler(0, 0, 90);
            Add(root, cylMesh, m.tire, pos, rot, new Vector3(r * 2, width / 2, r * 2));
            Add(root, cylMesh, m.rim, pos, rot, new Vector3(r * 1.2f, width / 2 + 0.008f, r * 1.2f));
        }

        static void Add(GameObject root, Mesh mesh, Material mat, Vector3 pos, Quaternion rot, Vector3 scale, MaterialPropertyBlock mpb = null)
        {
            var go = new GameObject(mesh.name);
            go.transform.SetParent(root.transform, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot;
            go.transform.localScale = scale;
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = mat;
            if (mpb != null) r.SetPropertyBlock(mpb);
        }

        /// <summary>
        /// Tô một màu duy nhất lên mọi sub-mesh sơn của prefab (model gốc có thể chia thân xe thành
        /// nhiều vật liệu sơn khác màu, ví dụ xe buýt nửa xanh nửa trắng).
        /// </summary>
        static void ApplyPaint(GameObject inst, VehicleType t, Color color)
        {
            var keys = t.paintMaterialKeywords != null && t.paintMaterialKeywords.Length > 0 ? t.paintMaterialKeywords : VehicleType.DefaultPaintKeywords;
            var mpb = new MaterialPropertyBlock();
            foreach (var r in inst.GetComponentsInChildren<Renderer>())
            {
                var mats = r.sharedMaterials;
                for (int i = 0; i < mats.Length; i++)
                {
                    if (!mats[i] || !IsPaint(mats[i].name, keys)) continue;
                    r.GetPropertyBlock(mpb, i);
                    mpb.SetColor(BaseColorId, color);
                    r.SetPropertyBlock(mpb, i);
                }
            }
        }

        /// <summary>Mỗi slot vật liệu có biến thể: chọn ngẫu nhiên một vật liệu thay thế hoặc một màu (cùng lựa chọn cho mọi renderer của xe).</summary>
        static void ApplyVariants(GameObject inst, VehicleType t, System.Random rng)
        {
            if (t.materialVariants == null || t.materialVariants.Length == 0) return;
            var renderers = inst.GetComponentsInChildren<Renderer>();
            var mpb = new MaterialPropertyBlock();
            foreach (var set in t.materialVariants)
            {
                if (set == null || string.IsNullOrEmpty(set.materialName)) continue;
                bool useMat = set.options != null && set.options.Length > 0;
                if (!useMat && (set.colors == null || set.colors.Length == 0)) continue;
                int pick = rng.Next(useMat ? set.options.Length : set.colors.Length);
                foreach (var r in renderers)
                {
                    var mats = r.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < mats.Length; i++)
                    {
                        if (!mats[i] || mats[i].name != set.materialName) continue;
                        if (useMat) { if (set.options[pick]) { mats[i] = set.options[pick]; changed = true; } }
                        else
                        {
                            r.GetPropertyBlock(mpb, i);
                            mpb.SetColor(BaseColorId, set.colors[pick]);
                            r.SetPropertyBlock(mpb, i);
                        }
                    }
                    if (changed) r.sharedMaterials = mats;
                }
            }
        }

        static bool IsPaint(string matName, string[] keys)
        {
            string n = matName.ToLowerInvariant();
            foreach (var k in keys)
                if (!string.IsNullOrEmpty(k) && n.Contains(k.ToLowerInvariant())) return true;
            return false;
        }

        static void EnsurePrims()
        {
            if (cubeMesh) return;
            cubeMesh = Prim(PrimitiveType.Cube);
            cylMesh = Prim(PrimitiveType.Cylinder);
            sphereMesh = Prim(PrimitiveType.Sphere);
            capsuleMesh = Prim(PrimitiveType.Capsule);
        }

        static Mesh Prim(PrimitiveType p)
        {
            var go = GameObject.CreatePrimitive(p);
            var mesh = go.GetComponent<MeshFilter>().sharedMesh;
            Object.Destroy(go);
            return mesh;
        }

        // ---------- mesh thân xe ----------
        static float HalfWidth(Profile p, float W, float y, float maxY)
        {
            if (y <= p.beltY || maxY <= p.beltY) return W / 2;
            return Mathf.Lerp(W / 2, W / 2 * p.topTaper, (y - p.beltY) / (maxY - p.beltY));
        }

        static Mesh ExtrudeProfile(Profile p, float W)
        {
            var v = new List<Vector3>(); var tris = new List<int>();
            float maxY = 0; foreach (var q in p.pts) maxY = Mathf.Max(maxY, q.y);
            var c = Vector2.zero; foreach (var q in p.pts) c += q; c /= p.pts.Length;
            int n = p.pts.Length;

            void Tri(int a, int b, int d, Vector3 want)
            {
                var nrm = Vector3.Cross(v[b] - v[a], v[d] - v[a]);
                if (Vector3.Dot(nrm, want) >= 0) tris.AddRange(new[] { a, b, d }); else tris.AddRange(new[] { a, d, b });
            }
            Vector3 P(Vector2 q, float side) => new Vector3(side * HalfWidth(p, W, q.y, maxY), q.y, q.x);

            // 2 mặt hông: tam giác quạt từ tâm
            foreach (float side in new[] { -1f, 1f })
            {
                int ci = v.Count; v.Add(new Vector3(side * W / 2, c.y, c.x));
                int s0 = v.Count; foreach (var q in p.pts) v.Add(P(q, side));
                for (int i = 0; i < n; i++) Tri(ci, s0 + i, s0 + (i + 1) % n, new Vector3(side, 0, 0));
            }
            // chu vi (nóc, mui, đáy, đầu, đuôi): mỗi cạnh một mặt phẳng riêng để có cạnh sắc
            for (int i = 0; i < n; i++)
            {
                var a = p.pts[i]; var b = p.pts[(i + 1) % n];
                int k = v.Count;
                v.Add(P(a, -1)); v.Add(P(a, 1)); v.Add(P(b, 1)); v.Add(P(b, -1));
                var mid = (a + b) * 0.5f;
                var outward = new Vector3(0, mid.y - c.y, mid.x - c.x);
                Tri(k, k + 1, k + 2, outward); Tri(k, k + 2, k + 3, outward);
            }
            var m = new Mesh { name = "Body" };
            m.SetVertices(v); m.SetTriangles(tris, 0);
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }

        static Mesh GlassMesh(Profile p, float W, VehicleKind kind)
        {
            var v = new List<Vector3>(); var tris = new List<int>();
            float maxY = 0; foreach (var q in p.pts) maxY = Mathf.Max(maxY, q.y);
            var c = Vector2.zero; foreach (var q in p.pts) c += q; c /= p.pts.Length;
            const float off = 0.012f;

            void Quad(Vector3 a, Vector3 b, Vector3 d, Vector3 e, Vector3 want)
            {
                int k = v.Count; v.Add(a); v.Add(b); v.Add(d); v.Add(e);
                var nrm = Vector3.Cross(b - a, d - a);
                if (Vector3.Dot(nrm, want) >= 0) tris.AddRange(new[] { k, k + 1, k + 2, k, k + 2, k + 3 });
                else tris.AddRange(new[] { k, k + 2, k + 1, k, k + 3, k + 2 });
            }

            // kính lái / kính hậu trên các cạnh của biên dạng
            foreach (var (i, j) in p.glassSegs)
            {
                var a = p.pts[i]; var b = p.pts[j];
                var mid = (a + b) * 0.5f;
                var dir = (b - a).normalized;
                var nrm2 = new Vector2(-dir.y, dir.x);
                if (Vector2.Dot(nrm2, mid - c) < 0) nrm2 = -nrm2;
                var a2 = a + dir * 0.06f + nrm2 * off; var b2 = b - dir * 0.06f + nrm2 * off;
                float ha = HalfWidth(p, W, a.y, maxY) - 0.1f, hb = HalfWidth(p, W, b.y, maxY) - 0.1f;
                Quad(new Vector3(-ha, a2.y, a2.x), new Vector3(ha, a2.y, a2.x), new Vector3(hb, b2.y, b2.x), new Vector3(-hb, b2.y, b2.x), new Vector3(0, nrm2.y, nrm2.x));
            }
            // cửa sổ hông (nằm trên mặt hông đã thu hẹp)
            if (p.sideWindow != null)
                foreach (float side in new[] { -1f, 1f })
                {
                    var w = p.sideWindow;
                    Vector3 Q(Vector2 q) => new Vector3(side * (HalfWidth(p, W, q.y, maxY) + off), q.y, q.x);
                    Quad(Q(w[0]), Q(w[1]), Q(w[2]), Q(w[3]), new Vector3(side, 0, 0));
                }
            // kính phía trước của xe buýt / cabin xe tải
            if (kind == VehicleKind.Bus || kind == VehicleKind.Truck)
            {
                float z = p.pts[p.pts.Length - 1].x + off;
                float y0 = kind == VehicleKind.Bus ? 1.1f : 1.75f, y1 = maxY - (kind == VehicleKind.Bus ? 0.4f : 0.6f);
                float hw = W / 2 - 0.15f;
                Quad(new Vector3(-hw, y0, z), new Vector3(hw, y0, z), new Vector3(hw, y1, z), new Vector3(-hw, y1, z), Vector3.forward);
                if (kind == VehicleKind.Bus)
                {
                    float zr = p.pts[0].x - off;
                    Quad(new Vector3(-hw, 1.7f, zr), new Vector3(hw, 1.7f, zr), new Vector3(hw, y1, zr), new Vector3(-hw, y1, zr), Vector3.back);
                }
            }
            var m = new Mesh { name = "Glass" };
            m.SetVertices(v); m.SetTriangles(tris, 0);
            m.RecalculateNormals(); m.RecalculateBounds();
            return m;
        }
    }
}
