using UnityEditor;
using UnityEngine;

namespace TrafficSim.EditorTools
{
    /// <summary>
    /// Cửa sổ xem trước 4 camera trên cột đèn (Cam_N/S/E/W) ở độ phân giải thật (mặc định 1280x720),
    /// kể cả khi camera đang disabled. Cập nhật liên tục, chạy được cả ngoài Play mode.
    /// Menu: TrafficSim/Camera Preview. Có nút lưu PNG.
    /// </summary>
    public class CameraPreviewWindow : EditorWindow
    {
        static readonly string[] Names = { "Cam_N", "Cam_S", "Cam_E", "Cam_W" };
        int width = 1280, height = 720;
        int single = -1; // -1 = lưới 2x2
        RenderTexture[] rts = new RenderTexture[4];
        // Mỗi lần cập nhật render lại 4 camera 720p, nên giới hạn tần suất: để không giới hạn thì Editor
        // tụt còn ~10 fps khi đông xe, kéo mô phỏng chậm theo (frame dài → nhiều bước con hơn).
        int fps = 10;
        double nextRepaint;

        [MenuItem("TrafficSim/Camera Preview")]
        static void Open() => GetWindow<CameraPreviewWindow>("Camera Preview");

        void OnEnable() => EditorApplication.update += Tick;
        void OnDisable()
        {
            EditorApplication.update -= Tick;
            foreach (var rt in rts) if (rt) DestroyImmediate(rt);
        }

        void Tick()
        {
            if (EditorApplication.timeSinceStartup < nextRepaint) return;
            nextRepaint = EditorApplication.timeSinceStartup + 1.0 / fps;
            Repaint();
        }

        RenderTexture Rt(int i)
        {
            var rt = rts[i];
            if (rt && rt.width == width && rt.height == height) return rt;
            if (rt) DestroyImmediate(rt);
            return rts[i] = new RenderTexture(width, height, 24) { antiAliasing = 4, name = "Preview_" + Names[i] };
        }

        static Camera Find(string n)
        {
            var go = GameObject.Find("Intersection/Cameras/" + n);
            return go ? go.GetComponent<Camera>() : null;
        }

        void OnGUI()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                width = EditorGUILayout.IntField("W", width, GUILayout.Width(120));
                height = EditorGUILayout.IntField("H", height, GUILayout.Width(120));
                fps = Mathf.Clamp(EditorGUILayout.IntField("FPS", fps, GUILayout.Width(120)), 1, 60);
                if (GUILayout.Button("2x2", EditorStyles.toolbarButton)) single = -1;
                for (int i = 0; i < 4; i++)
                    if (GUILayout.Toggle(single == i, Names[i], EditorStyles.toolbarButton) && single != i) single = i;
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("Select camera", EditorStyles.toolbarButton) && single >= 0)
                { var c = Find(Names[single]); if (c) Selection.activeGameObject = c.gameObject; }
                if (GUILayout.Button("Save PNG", EditorStyles.toolbarButton)) SavePngs();
            }
            width = Mathf.Clamp(width, 64, 3840); height = Mathf.Clamp(height, 64, 2160);

            var area = new Rect(0, EditorGUIUtility.singleLineHeight + 4, position.width, position.height - EditorGUIUtility.singleLineHeight - 4);
            if (single >= 0) Draw(single, area);
            else
            {
                float hw = area.width / 2, hh = area.height / 2;
                for (int i = 0; i < 4; i++)
                    Draw(i, new Rect(area.x + (i % 2) * hw, area.y + (i / 2) * hh, hw, hh));
            }
        }

        void Draw(int i, Rect r)
        {
            var cam = Find(Names[i]);
            if (!cam) { GUI.Label(r, Names[i] + ": not found (run TrafficSim/Build Intersection)"); return; }
            var rt = Rt(i);
            // OnGUI chạy cả lượt Layout lẫn Repaint; chỉ render ở lượt Repaint.
            if (Event.current.type == EventType.Repaint)
            {
                var prev = cam.targetTexture;
                cam.targetTexture = rt;
                cam.Render();
                cam.targetTexture = prev;
            }
            // Giữ đúng tỉ lệ khung hình
            float aspect = (float)width / height;
            var fit = r;
            if (r.width / r.height > aspect) { fit.width = r.height * aspect; fit.x += (r.width - fit.width) / 2; }
            else { fit.height = r.width / aspect; fit.y += (r.height - fit.height) / 2; }
            GUI.DrawTexture(fit, rt, ScaleMode.StretchToFill, false);
            GUI.Label(new Rect(fit.x + 4, fit.y + 2, 200, 18), $"{Names[i]}  {width}x{height}", EditorStyles.whiteBoldLabel);
        }

        void SavePngs()
        {
            string dir = System.IO.Path.Combine(Application.dataPath, "../Temp/CameraPreview");
            System.IO.Directory.CreateDirectory(dir);
            for (int i = 0; i < 4; i++)
            {
                var cam = Find(Names[i]); if (!cam) continue;
                var rt = Rt(i);
                var prev = cam.targetTexture; cam.targetTexture = rt; cam.Render(); cam.targetTexture = prev;
                RenderTexture.active = rt;
                var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0); tex.Apply();
                RenderTexture.active = null;
                System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, Names[i] + ".png"), tex.EncodeToPNG());
                DestroyImmediate(tex);
            }
            Debug.Log("[CameraPreview] Saved PNGs to " + System.IO.Path.GetFullPath(dir));
        }
    }
}
