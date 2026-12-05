using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using TrafficSim.World;

namespace TrafficSim.CameraSystem
{
    /// <summary>
    /// Phím trong cửa sổ app: C đổi camera hiện trên màn hình (tổng quan → Cam_N → Cam_S → Cam_E → Cam_W),
    /// V đổi góc nhìn của camera đang hiện (approach → junction → overview). Đổi góc ở đây cũng đổi ảnh API trả về.
    /// Main Camera chép tư thế của camera đang chọn mỗi frame nên không phải render thêm.
    /// Tự gắn vào Main Camera khi scene chạy.
    /// </summary>
    public class ScreenView : MonoBehaviour
    {
        public Key cameraKey = Key.C;
        public Key viewKey = Key.V;
        public bool showHint = true;

        Camera main;
        Vector3 homePos;
        Quaternion homeRot;
        float homeFov;
        readonly List<CameraCapture> cams = new List<CameraCapture>();
        int index = -1; // -1 = góc tổng quan của Main Camera
        Weather weather;
        GUIStyle hint;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Create()
        {
            var cam = Camera.main;
            if (cam && !cam.GetComponent<ScreenView>()) cam.gameObject.AddComponent<ScreenView>();
        }

        void Start()
        {
            main = GetComponent<Camera>();
            homePos = transform.position;
            homeRot = transform.rotation;
            homeFov = main.fieldOfView;
            cams.AddRange(FindObjectsByType<CameraCapture>(FindObjectsSortMode.InstanceID));
            cams.Sort((a, b) => string.CompareOrdinal(Order(a.Name), Order(b.Name)));
            weather = FindFirstObjectByType<Weather>();
        }

        static string Order(string name) => name.EndsWith("_N") ? "0" : name.EndsWith("_S") ? "1" : name.EndsWith("_E") ? "2" : name.EndsWith("_W") ? "3" : name;

        public CameraCapture Current => index >= 0 && index < cams.Count ? cams[index] : null;

        void Update()
        {
            var kb = Keyboard.current;
            if (kb == null || cams.Count == 0) return;
            if (kb[cameraKey].wasPressedThisFrame) index = index + 1 >= cams.Count ? -1 : index + 1;
            if (kb[viewKey].wasPressedThisFrame && Current) NextView(Current);
        }

        void NextView(CameraCapture cam)
        {
            int i = System.Array.IndexOf(CameraCapture.ViewNames, cam.View);
            string view = CameraCapture.ViewNames[(i + 1) % CameraCapture.ViewNames.Length];
            cam.ViewPose(view, out var pos, out float yaw, out float pitch, out float fov);
            cam.SetPose(pos, Quaternion.Euler(pitch, yaw, 0f), fov, view);
            if (weather) weather.RefreshFocus();
        }

        void LateUpdate()
        {
            var cur = Current;
            if (cur) { transform.SetPositionAndRotation(cur.transform.position, cur.transform.rotation); main.fieldOfView = cur.Cam.fieldOfView; }
            else { transform.SetPositionAndRotation(homePos, homeRot); main.fieldOfView = homeFov; }
        }

        void OnGUI()
        {
            if (!showHint || cams.Count == 0) return;
            float s = Screen.height / 720f;
            hint ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleLeft, richText = true };
            hint.fontSize = Mathf.RoundToInt(13 * s);
            var cur = Current;
            string text = cur
                ? $"<b>{cur.Name}</b> · góc {cur.View}    [{cameraKey}] đổi camera   [{viewKey}] đổi góc"
                : $"<b>Tổng quan</b>    [{cameraKey}] đổi camera";
            var size = hint.CalcSize(new GUIContent(text));
            GUI.Box(new Rect(10 * s, Screen.height - size.y - 10 * s, size.x + 12 * s, size.y), text, hint);
        }
    }
}
