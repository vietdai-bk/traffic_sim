using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using UnityEngine;
using UnityEngine.InputSystem;
using TrafficSim.Server;
using TrafficSim.Traffic;
using TrafficSim.World;

namespace TrafficSim.CameraSystem
{
    /// <summary>
    /// Phím trong cửa sổ app: C đổi camera hiện trên màn hình (tổng quan → Cam_N → Cam_S → Cam_E → Cam_W),
    /// V đổi góc nhìn của camera đang hiện (approach → junction → overview). Đổi góc ở đây cũng đổi ảnh API trả về.
    /// Main Camera chép tư thế của camera đang chọn mỗi frame nên không phải render thêm.
    /// Tự gắn vào Main Camera khi scene chạy.
    /// Điện thoại: thay phím bằng 3 nút chạm, hiện địa chỉ IP:port để máy khác kết nối, giữ màn hình luôn sáng.
    /// </summary>
    public class ScreenView : MonoBehaviour
    {
        public Key cameraKey = Key.C;
        public Key viewKey = Key.V;
        public bool showHint = true;
        [Tooltip("Điện thoại: giới hạn FPS màn hình")] public int mobileFps = 30;
        [Tooltip("Điện thoại: chiều cao màn hình khi render (px), hệ thống tự phóng to")] public int mobileScreenHeight = 540;

        Camera main;
        Vector3 homePos;
        Quaternion homeRot;
        float homeFov;
        readonly List<CameraCapture> cams = new List<CameraCapture>();
        int index = -1; // -1 = góc tổng quan của Main Camera
        Weather weather;
        GUIStyle hint, button;
        TrafficOverlay overlay;
        SimServer server;
        string address = "";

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
            overlay = FindFirstObjectByType<TrafficOverlay>();
            server = FindFirstObjectByType<SimServer>();
            if (!Application.isMobilePlatform) return;
            Application.targetFrameRate = mobileFps;
            Screen.sleepTimeout = SleepTimeout.NeverSleep;
            int h = Mathf.Min(Screen.width, Screen.height), w = Mathf.Max(Screen.width, Screen.height);
            if (h > mobileScreenHeight) Screen.SetResolution(w * mobileScreenHeight / h, mobileScreenHeight, true);
            InvokeRepeating(nameof(RefreshAddress), 0f, 5f); // Wi-Fi có thể đổi khi app đang chạy
        }

        void RefreshAddress()
        {
            var found = new List<string>();
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    // rmnet/ccmni là mạng di động: máy khác không kết nối vào được
                    if (ni.Name.StartsWith("rmnet") || ni.Name.StartsWith("ccmni")) continue;
                    foreach (var a in ni.GetIPProperties().UnicastAddresses)
                        if (a.Address.AddressFamily == AddressFamily.InterNetwork && !System.Net.IPAddress.IsLoopback(a.Address))
                            found.Add($"{a.Address}:{(server ? server.port : 9000)}");
                }
            }
            catch (Exception e) { Debug.LogWarning("[ScreenView] Không đọc được địa chỉ IP: " + e.Message); }
            address = found.Count > 0 ? string.Join("  ", found) : "chưa có Wi-Fi";
        }

        static string Order(string name) => name.EndsWith("_N") ? "0" : name.EndsWith("_S") ? "1" : name.EndsWith("_E") ? "2" : name.EndsWith("_W") ? "3" : name;

        public CameraCapture Current => index >= 0 && index < cams.Count ? cams[index] : null;

        void NextCamera() => index = index + 1 >= cams.Count ? -1 : index + 1;

        static Rect TouchButton(int i)
        {
            float s = Screen.height / 720f;
            return new Rect(Screen.width - (3 - i) * 190 * s, Screen.height - 100 * s, 175 * s, 80 * s);
        }

        void UpdateTouch()
        {
            // Project chỉ bật Input System nên GUI.Button không nhận chạm: tự so vị trí
            var ts = Touchscreen.current;
            if (ts == null || !ts.primaryTouch.press.wasPressedThisFrame) return;
            var p = ts.primaryTouch.position.ReadValue();
            p.y = Screen.height - p.y;
            if (TouchButton(0).Contains(p)) NextCamera();
            else if (TouchButton(1).Contains(p) && Current) NextView(Current);
            else if (TouchButton(2).Contains(p) && overlay) overlay.visible = !overlay.visible;
        }

        void Update()
        {
            if (cams.Count == 0) return;
            if (Application.isMobilePlatform) UpdateTouch();
            var kb = Keyboard.current;
            if (kb == null) return;
            if (kb[cameraKey].wasPressedThisFrame) NextCamera();
            if (kb[viewKey].wasPressedThisFrame && Current) NextView(Current);
        }

        void NextView(CameraCapture cam)
        {
            int i = Array.IndexOf(CameraCapture.ViewNames, cam.View);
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
            bool mobile = Application.isMobilePlatform;
            hint.fontSize = Mathf.RoundToInt((mobile ? 22 : 13) * s);
            var cur = Current;
            string text = mobile
                ? $"<b>{address}</b>   {(cur ? $"{cur.Name} · góc {cur.View}" : "Tổng quan")}   {(server ? server.ClientCount : 0)} máy đang kết nối"
                : cur
                ? $"<b>{cur.Name}</b> · góc {cur.View}    [{cameraKey}] đổi camera   [{viewKey}] đổi góc"
                : $"<b>Tổng quan</b>    [{cameraKey}] đổi camera";
            var size = hint.CalcSize(new GUIContent(text));
            GUI.Box(new Rect(10 * s, Screen.height - size.y - 10 * s, size.x + 12 * s, size.y), text, hint);
            if (!mobile) return;
            button ??= new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter };
            button.fontSize = Mathf.RoundToInt(24 * s);
            GUI.Box(TouchButton(0), "Camera", button);
            GUI.Box(TouchButton(1), "Góc", button);
            GUI.Box(TouchButton(2), "Số liệu", button);
        }
    }
}
