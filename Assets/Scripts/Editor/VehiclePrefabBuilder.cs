using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace TrafficSim.EditorTools
{
    /// <summary>
    /// Tạo prefab xe từ các FBX trong Assets/Models/Vehicles (export từ Blender, có empty "Front" ở đầu xe):
    /// xoay để đầu xe hướng +Z, đặt gốc ở tâm đáy, bỏ collider. Menu: TrafficSim/Build Vehicle Prefabs.
    /// Tên file quyết định loại xe: Car_*, SUV_*, Bus_*, Truck_*, Motorbike_*.
    /// </summary>
    public static class VehiclePrefabBuilder
    {
        public const string ModelDir = "Assets/Models/Vehicles";
        public const string PrefabDir = "Assets/Prefabs/Vehicles";

        [MenuItem("TrafficSim/Build Vehicle Prefabs")]
        public static void BuildAll()
        {
            if (!AssetDatabase.IsValidFolder("Assets/Prefabs")) AssetDatabase.CreateFolder("Assets", "Prefabs");
            if (!AssetDatabase.IsValidFolder(PrefabDir)) AssetDatabase.CreateFolder("Assets/Prefabs", "Vehicles");
            int n = 0;
            foreach (var guid in AssetDatabase.FindAssets("t:Model", new[] { ModelDir }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                ConfigureImporter(path);
                if (Build(path)) n++;
            }
            AssetDatabase.SaveAssets();
            Debug.Log($"[VehiclePrefabBuilder] Built {n} vehicle prefabs in {PrefabDir}");
        }

        static void ConfigureImporter(string path)
        {
            var imp = (ModelImporter)AssetImporter.GetAtPath(path);
            bool dirty = false;
            if (imp.importAnimation) { imp.importAnimation = false; dirty = true; }
            if (imp.importCameras || imp.importLights) { imp.importCameras = false; imp.importLights = false; dirty = true; }
            if (imp.materialImportMode != ModelImporterMaterialImportMode.ImportViaMaterialDescription)
            { imp.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription; dirty = true; }
            if (imp.addCollider) { imp.addCollider = false; dirty = true; }
            // BoxLabeler đọc đỉnh mesh để tính hộp bao sát thân xe cho nhãn YOLO.
            if (!imp.isReadable) { imp.isReadable = true; dirty = true; }
            if (dirty) imp.SaveAndReimport();
        }

        // Khớp đúng tên, hoặc tên kèm hậu tố Blender ".001" (nhiều xe trong cùng file .blend không trùng tên được)
        static Transform FindDeep(Transform t, string name)
        {
            if (t.name == name || (t.name.StartsWith(name + ".") && int.TryParse(t.name.Substring(name.Length + 1), out _))) return t;
            foreach (Transform c in t) { var r = FindDeep(c, name); if (r) return r; }
            return null;
        }

        static Bounds WorldBounds(GameObject go)
        {
            var rs = go.GetComponentsInChildren<Renderer>();
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            return b;
        }

        static bool Build(string fbxPath)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(fbxPath);
            if (!model) return false;
            string name = Path.GetFileNameWithoutExtension(fbxPath);
            var root = new GameObject(name);
            var inst = (GameObject)PrefabUtility.InstantiatePrefab(model);
            inst.transform.SetParent(root.transform, false);

            var b = WorldBounds(inst);
            var front = FindDeep(inst.transform, "Front");
            if (front)
            {
                var dir = front.position - b.center; dir.y = 0f;
                // chỉ xoay quanh trục đứng (FromToRotation với góc 180° có thể lật ngược xe)
                if (dir.sqrMagnitude > 1e-4f)
                    inst.transform.rotation = Quaternion.AngleAxis(Vector3.SignedAngle(dir, Vector3.forward, Vector3.up), Vector3.up) * inst.transform.rotation;
            }
            else Debug.LogWarning($"[VehiclePrefabBuilder] {name}: không có empty 'Front', giữ nguyên hướng");

            b = WorldBounds(inst);
            inst.transform.position -= new Vector3(b.center.x, b.min.y, b.center.z);
            foreach (var col in inst.GetComponentsInChildren<Collider>()) Object.DestroyImmediate(col);

            // Kính: vật liệu import từ FBX mất độ trong → thay bằng kính tối phản chiếu của project
            var glass = AssetDatabase.LoadAssetAtPath<Material>("Assets/Materials/VehicleGlass.mat");
            if (glass)
                foreach (var r in inst.GetComponentsInChildren<Renderer>())
                {
                    var mats = r.sharedMaterials;
                    bool changed = false;
                    for (int i = 0; i < mats.Length; i++)
                        if (mats[i] && mats[i].name.ToLower().Contains("glass")) { mats[i] = glass; changed = true; }
                    if (changed) r.sharedMaterials = mats;
                }

            b = WorldBounds(inst);
            string outPath = $"{PrefabDir}/{name}.prefab";
            PrefabUtility.SaveAsPrefabAsset(root, outPath);
            Object.DestroyImmediate(root);
            Debug.Log($"[VehiclePrefabBuilder] {name}: size L={b.size.z:F2} W={b.size.x:F2} H={b.size.y:F2} → {outPath}");
            return true;
        }

        /// <summary>Prefab theo tiền tố tên (Car_, SUV_, ...), kèm kích thước lớn nhất (dài, rộng, cao).</summary>
        public static List<GameObject> PrefabsFor(string prefix, out Vector3 maxSize)
        {
            var list = new List<GameObject>();
            maxSize = Vector3.zero;
            if (!AssetDatabase.IsValidFolder(PrefabDir)) return list;
            foreach (var guid in AssetDatabase.FindAssets("t:Prefab", new[] { PrefabDir }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (!Path.GetFileName(path).StartsWith(prefix)) continue;
                var p = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                var rs = p.GetComponentsInChildren<Renderer>();
                if (rs.Length == 0) continue;
                // bounds trong không gian prefab (root ở gốc)
                var b = new Bounds();
                bool init = false;
                foreach (var r in rs)
                {
                    var mf = r.GetComponent<MeshFilter>();
                    if (!mf || !mf.sharedMesh) continue;
                    var mb = mf.sharedMesh.bounds;
                    var m = r.transform.localToWorldMatrix;
                    for (int i = 0; i < 8; i++)
                    {
                        var c = m.MultiplyPoint3x4(mb.center + Vector3.Scale(mb.extents, new Vector3((i & 1) * 2 - 1, (i & 2) - 1, (i & 4) / 2 - 1)));
                        if (!init) { b = new Bounds(c, Vector3.zero); init = true; } else b.Encapsulate(c);
                    }
                }
                list.Add(p);
                maxSize = Vector3.Max(maxSize, new Vector3(b.size.z, b.size.x, b.size.y));
            }
            return list;
        }
    }
}
