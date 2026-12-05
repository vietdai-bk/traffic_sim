using System.Collections.Generic;
using TrafficSim.Vehicles;
using UnityEngine;

namespace TrafficSim.CameraSystem
{
    /// <summary>
    /// Hộp bao 2D của xe trong ảnh camera (pixel, gốc trên-trái), dùng làm nhãn YOLO.
    /// Chiếu các đỉnh mesh của xe lên ảnh nên hộp ôm sát thân xe, rồi cắt theo khung ảnh.
    /// Hộp là toàn bộ thân xe kể cả phần bị xe khác che; `visible` (tỷ lệ đỉnh không bị khối hộp
    /// của xe khác chắn tia từ camera) chỉ dùng để lọc. Tính hộp chỉ từ đỉnh thấy được từng làm hộp
    /// xe buýt / xe tải co lại, vì mặt thùng lớn có rất ít đỉnh.
    /// Chưa xét vật tĩnh che khuất (cây, cột đèn, nhà).
    /// Gọi ngay sau CameraCapture.Render(), khi trạng thái cảnh vẫn đúng như lúc render.
    /// </summary>
    public static class BoxLabeler
    {
        public struct Box
        {
            public int id;
            public VehicleKind kind;
            public float x1, y1, x2, y2;
            public float visible;   // tỷ lệ đỉnh trong khung hình không bị xe khác che (0..1)
            public float inFrame;   // tỷ lệ đỉnh nằm trong khung hình (thấp = xe bị cắt ở mép ảnh)
        }

        const int MaxSamplesPerMesh = 200;
        // Thu nhỏ khối che một chút để đỉnh sát mép xe bên cạnh không bị tính là bị che.
        const float OccluderShrink = 0.92f;

        static readonly Dictionary<Mesh, Vector3[]> meshSamples = new Dictionary<Mesh, Vector3[]>();
        static readonly List<Renderer> renderers = new List<Renderer>();

        struct Occluder
        {
            public Vehicle vehicle;
            public Vector3 center, half;
            public float xMin, xMax, yMin, yMax;
        }

        static readonly List<Occluder> occluders = new List<Occluder>();
        static readonly List<int> candidates = new List<int>();

        public static List<Box> Compute(CameraCapture capture, IReadOnlyList<Vehicle> vehicles)
        {
            var result = new List<Box>();
            var cam = capture.Cam;
            var rt = capture.Target;
            if (!cam || !rt) return result;
            // Gán RT để aspect và viewport của phép chiếu khớp đúng ảnh đã render.
            var prev = cam.targetTexture;
            cam.targetTexture = rt;
            try
            {
                int w = rt.width, h = rt.height;
                Vector3 eye = cam.transform.position;
                BuildOccluders(cam, vehicles);
                for (int vi = 0; vi < vehicles.Count; vi++)
                {
                    var occ = occluders[vi];
                    // Khối hộp nằm ngoài khung hình thì bỏ qua sớm.
                    if (occ.xMax < 0f || occ.xMin > 1f || occ.yMax < 0f || occ.yMin > 1f) continue;
                    candidates.Clear();
                    for (int k = 0; k < occluders.Count; k++)
                    {
                        if (k == vi) continue;
                        var o = occluders[k];
                        if (o.xMax < occ.xMin || o.xMin > occ.xMax || o.yMax < occ.yMin || o.yMin > occ.yMax) continue;
                        candidates.Add(k);
                    }

                    var v = occluders[vi].vehicle;
                    int total = 0, inside = 0, seen = 0;
                    float x1 = float.PositiveInfinity, y1 = float.PositiveInfinity;
                    float x2 = float.NegativeInfinity, y2 = float.NegativeInfinity;
                    v.GetComponentsInChildren(false, renderers);
                    foreach (var r in renderers)
                    {
                        if (!r.enabled) continue;
                        Mesh mesh = r is SkinnedMeshRenderer smr ? smr.sharedMesh
                            : r is MeshRenderer ? r.GetComponent<MeshFilter>()?.sharedMesh : null;
                        var local = Samples(mesh);
                        if (local == null) continue;
                        var m = r.transform.localToWorldMatrix;
                        foreach (var lp in local)
                        {
                            var wp = m.MultiplyPoint3x4(lp);
                            var vp = cam.WorldToViewportPoint(wp);
                            total++;
                            // Đỉnh sau camera chiếu ra sai phía; xe đi ngay dưới cột hiếm khi gặp.
                            if (vp.z <= cam.nearClipPlane) continue;
                            if (vp.x < x1) x1 = vp.x;
                            if (vp.x > x2) x2 = vp.x;
                            if (vp.y < y1) y1 = vp.y;
                            if (vp.y > y2) y2 = vp.y;
                            if (vp.x < 0f || vp.x > 1f || vp.y < 0f || vp.y > 1f) continue;
                            inside++;
                            if (!Occluded(eye, wp, candidates)) seen++;
                        }
                    }
                    if (seen == 0) continue;
                    x1 = Mathf.Clamp01(x1); x2 = Mathf.Clamp01(x2); y1 = Mathf.Clamp01(y1); y2 = Mathf.Clamp01(y2);
                    result.Add(new Box
                    {
                        id = v.id, kind = v.type.kind,
                        // viewport y hướng lên, ảnh y hướng xuống
                        x1 = x1 * w, x2 = x2 * w, y1 = (1f - y2) * h, y2 = (1f - y1) * h,
                        visible = (float)seen / inside, inFrame = (float)inside / total,
                    });
                }
            }
            finally { cam.targetTexture = prev; }
            return result;
        }

        static void BuildOccluders(Camera cam, IReadOnlyList<Vehicle> vehicles)
        {
            occluders.Clear();
            foreach (var v in vehicles)
            {
                float height = v.type.height;
                var o = new Occluder
                {
                    vehicle = v,
                    center = v.pos + Vector3.up * (height * 0.5f),
                    half = new Vector3(v.Width, height, v.Length) * 0.5f,
                    xMin = float.PositiveInfinity, yMin = float.PositiveInfinity,
                    xMax = float.NegativeInfinity, yMax = float.NegativeInfinity,
                };
                for (int k = 0; k < 8; k++)
                {
                    var corner = o.center +
                        v.rgt * (((k & 1) == 0 ? -1 : 1) * o.half.x) +
                        Vector3.up * (((k & 2) == 0 ? -1 : 1) * o.half.y) +
                        v.fwd * (((k & 4) == 0 ? -1 : 1) * o.half.z);
                    var vp = cam.WorldToViewportPoint(corner);
                    // Góc nằm sau camera chiếu ra sai phía: coi như phủ cả khung hình.
                    if (vp.z <= 0f) { o.xMin = o.yMin = float.NegativeInfinity; o.xMax = o.yMax = float.PositiveInfinity; continue; }
                    o.xMin = Mathf.Min(o.xMin, vp.x); o.xMax = Mathf.Max(o.xMax, vp.x);
                    o.yMin = Mathf.Min(o.yMin, vp.y); o.yMax = Mathf.Max(o.yMax, vp.y);
                }
                occluders.Add(o);
            }
        }

        // Tia eye → p có cắt khối hộp (đã thu nhỏ) của xe khác trước khi tới p không (slab test trong hệ trục của xe).
        static bool Occluded(Vector3 eye, Vector3 p, List<int> list)
        {
            Vector3 d = p - eye;
            foreach (int k in list)
            {
                var o = occluders[k];
                var v = o.vehicle;
                Vector3 rel = eye - o.center;
                float tEnter = 0f, tExit = 0.999f;
                if (!Slab(Vector3.Dot(rel, v.rgt), Vector3.Dot(d, v.rgt), o.half.x * OccluderShrink, ref tEnter, ref tExit)) continue;
                if (!Slab(rel.y, d.y, o.half.y * OccluderShrink, ref tEnter, ref tExit)) continue;
                if (!Slab(Vector3.Dot(rel, v.fwd), Vector3.Dot(d, v.fwd), o.half.z * OccluderShrink, ref tEnter, ref tExit)) continue;
                return true;
            }
            return false;
        }

        static bool Slab(float origin, float dir, float half, ref float tEnter, ref float tExit)
        {
            if (Mathf.Abs(dir) < 1e-6f) return Mathf.Abs(origin) <= half;
            float t0 = (-half - origin) / dir, t1 = (half - origin) / dir;
            if (t0 > t1) (t0, t1) = (t1, t0);
            tEnter = Mathf.Max(tEnter, t0);
            tExit = Mathf.Min(tExit, t1);
            return tEnter <= tExit;
        }

        // Hướng để giữ đỉnh xa nhất: các vector (i,j,k), i,j,k ∈ {-2..2}, khác 0 (~100 hướng sau khi bỏ trùng).
        static Vector3[] extremeDirs;

        // Đỉnh mẫu = đỉnh xa nhất theo mỗi hướng (giữ đúng đường bao khi chiếu từ góc bất kỳ)
        // + tối đa MaxSamplesPerMesh đỉnh lấy đều (để ước lượng tỷ lệ bị che).
        // Mesh phải bật Read/Write, xem VehiclePrefabBuilder.
        static Vector3[] Samples(Mesh mesh)
        {
            if (!mesh) return null;
            if (meshSamples.TryGetValue(mesh, out var cached)) return cached;
            Vector3[] result = null;
            if (mesh.isReadable)
            {
                var verts = mesh.vertices;
                if (extremeDirs == null)
                {
                    var dirs = new List<Vector3>();
                    for (int i = -2; i <= 2; i++)
                    for (int j = -2; j <= 2; j++)
                    for (int k = -2; k <= 2; k++)
                    {
                        if (i == 0 && j == 0 && k == 0) continue;
                        var d = new Vector3(i, j, k).normalized;
                        if (!dirs.Exists(e => Vector3.Dot(e, d) > 0.9999f)) dirs.Add(d);
                    }
                    extremeDirs = dirs.ToArray();
                }
                var picked = new HashSet<int>();
                foreach (var d in extremeDirs)
                {
                    int best = -1; float bestDot = float.NegativeInfinity;
                    for (int i = 0; i < verts.Length; i++)
                    {
                        float dot = Vector3.Dot(verts[i], d);
                        if (dot > bestDot) { bestDot = dot; best = i; }
                    }
                    if (best >= 0) picked.Add(best);
                }
                int stride = Mathf.Max(1, Mathf.CeilToInt(verts.Length / (float)MaxSamplesPerMesh));
                for (int i = 0; i < verts.Length; i += stride) picked.Add(i);
                result = new Vector3[picked.Count];
                int n = 0;
                foreach (int i in picked) result[n++] = verts[i];
            }
            else
            {
                // Mesh không đọc được: dùng 8 góc bounds (hộp lỏng hơn nhưng vẫn đúng chỗ).
                var b = mesh.bounds;
                result = new Vector3[8];
                for (int k = 0; k < 8; k++)
                    result[k] = b.center + Vector3.Scale(b.extents,
                        new Vector3((k & 1) == 0 ? -1 : 1, (k & 2) == 0 ? -1 : 1, (k & 4) == 0 ? -1 : 1));
            }
            meshSamples[mesh] = result;
            return result;
        }
    }
}
