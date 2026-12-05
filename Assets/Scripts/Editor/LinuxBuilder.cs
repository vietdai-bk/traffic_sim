using System;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Rendering;

namespace TrafficSim.EditorTools
{
    /// <summary>
    /// Build app Linux độc lập (menu TrafficSim/Build Linux).
    /// Chạy từ dòng lệnh:
    ///   Unity -batchmode -quit -projectPath ~/traffic_sim -executeMethod TrafficSim.EditorTools.LinuxBuilder.BuildCli [-buildOutput path] [-development]
    /// Kết quả: Builds/Linux/TrafficSim.x86_64 (chạy bằng run_sim.sh để dùng GPU NVIDIA).
    /// </summary>
    public static class LinuxBuilder
    {
        public const string DefaultOutput = "Builds/Linux/TrafficSim.x86_64";
        public const string WindowsOutput = "Builds/Windows/TrafficSim.exe";
        const string ScenePath = "Assets/Scenes/Intersection.unity";

        [MenuItem("TrafficSim/Build Linux")]
        public static void BuildMenu() => Build(DefaultOutput, false);

        [MenuItem("TrafficSim/Build Linux (Development)")]
        public static void BuildMenuDev() => Build(DefaultOutput, true);

        [MenuItem("TrafficSim/Build Windows")]
        public static void BuildWindowsMenu() => Build(WindowsOutput, false, BuildTarget.StandaloneWindows64);

        /// <summary>Entry point cho -executeMethod. Thoát với mã 1 nếu build lỗi.</summary>
        public static void BuildCli() => BuildCli(DefaultOutput, BuildTarget.StandaloneLinux64);

        /// <summary>Như BuildCli nhưng ra bản Windows x64 (cần module Windows Build Support).</summary>
        public static void BuildWindowsCli() => BuildCli(WindowsOutput, BuildTarget.StandaloneWindows64);

        static void BuildCli(string defaultOutput, BuildTarget target)
        {
            var args = Environment.GetCommandLineArgs();
            string output = defaultOutput;
            bool dev = false;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "-buildOutput" && i + 1 < args.Length) output = args[++i];
                else if (args[i] == "-development") dev = true;
            }
            bool ok = Build(output, dev, target);
            if (Application.isBatchMode) EditorApplication.Exit(ok ? 0 : 1);
        }

        public static void ConfigurePlayer()
        {
            PlayerSettings.companyName = "TrafficSim";
            PlayerSettings.productName = "TrafficSim";
            // Mô phỏng + server phải chạy tiếp khi cửa sổ mất focus
            PlayerSettings.runInBackground = true;
            PlayerSettings.visibleInBackground = true;
            PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
            PlayerSettings.defaultScreenWidth = 1280;
            PlayerSettings.defaultScreenHeight = 720;
            PlayerSettings.resizableWindow = true;
            PlayerSettings.forceSingleInstance = false; // cho phép chạy nhiều instance với port khác nhau
            PlayerSettings.usePlayerLog = true;
            // Vulkan trước: OpenGL Core không khởi tạo được trên NVIDIA khi chạy qua PRIME offload
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneLinux64, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneLinux64, new[] { GraphicsDeviceType.Vulkan, GraphicsDeviceType.OpenGLCore });
            IntersectionBuilder.ConfigureRendererFeatures();
            AssetDatabase.SaveAssets();
        }

        public static bool Build(string output, bool development, BuildTarget target = BuildTarget.StandaloneLinux64)
        {
            if (!File.Exists(ScenePath))
            {
                Debug.LogError($"[LinuxBuilder] Thiếu {ScenePath}. Chạy TrafficSim/Build Intersection trước.");
                return false;
            }
            ConfigurePlayer();
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output)));

            var opts = new BuildPlayerOptions
            {
                scenes = new[] { ScenePath },
                locationPathName = output,
                target = target,
                targetGroup = BuildTargetGroup.Standalone,
                options = development ? BuildOptions.Development : BuildOptions.None,
            };
            var t0 = DateTime.Now;
            Debug.Log($"[LinuxBuilder] Building {output} (development={development})...");
            var report = BuildPipeline.BuildPlayer(opts);
            var s = report.summary;
            // Unity có thể báo Succeeded mà không ghi file (vd. module platform vừa cài, Editor chưa restart)
            if (s.result == BuildResult.Succeeded && File.Exists(output))
            {
                Debug.Log($"[LinuxBuilder] Build OK: {Path.GetFullPath(output)} — {s.totalSize / (1024 * 1024)} MB, {(DateTime.Now - t0).TotalSeconds:F0}s");
                return true;
            }
            Debug.LogError($"[LinuxBuilder] Build {s.result}: {s.totalErrors} lỗi. Xem Console/Editor.log.");
            return false;
        }
    }
}
