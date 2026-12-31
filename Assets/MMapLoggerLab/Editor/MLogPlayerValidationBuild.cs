using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Nova.MLog.Lab.Editor
{
    /// <summary>
    /// Windows 多开实测辅助工具：构建验证 Player 并支持一键双开验证 Mutex 槽位隔离与日志自愈。
    /// </summary>
    internal static class MLogPlayerValidationBuild
    {
        private const string OutputDir = "Builds/WindowsValidation";
        private const string ExeName = "MMapLoggerValidation.exe";
        private const string DefaultScenePath = "Assets/MMapLoggerLab/Scenes/SampleScene.unity";

        [MenuItem("Nova/MMapLogger Lab/Build Windows Validation Player", false, 200)]
        private static void BuildWindowsPlayer()
        {
            string fullDir = Path.GetFullPath(OutputDir);
            Directory.CreateDirectory(fullDir);
            string exePath = Path.Combine(fullDir, ExeName);

            string[] scenes = EditorBuildSettings.scenes.Length > 0
                ? GetEnabledScenes()
                : new[] { DefaultScenePath };

            BuildPlayerOptions opts = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = exePath,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.Development,
            };

            BuildReport report = BuildPipeline.BuildPlayer(opts);
            if (report.summary.result == BuildResult.Succeeded)
            {
                UnityEngine.Debug.Log("[MMapLoggerLab] Build succeeded: " + exePath);
                EditorUtility.RevealInFinder(exePath);
            }
            else
            {
                UnityEngine.Debug.LogError("[MMapLoggerLab] Build failed: " + report.summary.result);
            }
        }

        [MenuItem("Nova/MMapLogger Lab/Launch Dual Validation Instances", false, 201)]
        private static void LaunchDualInstances()
        {
            string exePath = Path.GetFullPath(Path.Combine(OutputDir, ExeName));
            if (!File.Exists(exePath))
            {
                EditorUtility.DisplayDialog(
                    "MMapLogger Lab",
                    "请先执行 'Build Windows Validation Player' 构建验证包：\n" + exePath,
                    "确定");
                return;
            }

            Process.Start(exePath);
            Process.Start(exePath);
        }

        private static string[] GetEnabledScenes()
        {
            var list = new System.Collections.Generic.List<string>();
            foreach (EditorBuildSettingsScene s in EditorBuildSettings.scenes)
            {
                if (s.enabled) list.Add(s.path);
            }

            if (list.Count == 0)
            {
                list.Add(DefaultScenePath);
            }

            return list.ToArray();
        }
    }
}
