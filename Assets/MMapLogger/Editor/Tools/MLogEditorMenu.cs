using System;
using System.IO;
using Nova;
using Nova.MLog;
using UnityEditor;
using UnityEngine;

namespace Nova.MLog.Editor
{
    /// <summary>
    /// 编辑器快捷菜单工具：便于一键打开持久化日志目录或打包导出历史 Player 日志。
    /// </summary>
    internal static class MLogEditorMenu
    {
        [MenuItem("Nova/MMapLogger/Open Persistent Log Directory", false, 100)]
        private static void OpenPersistentLogDirectory()
        {
            string dir = Log.LogDirectory;
            if (string.IsNullOrEmpty(dir))
            {
                dir = Path.Combine(Application.persistentDataPath, "Logs");
            }

            if (!Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            if (!Log.OpenLogDirectory())
            {
                EditorUtility.RevealInFinder(dir);
            }
        }

        [MenuItem("Nova/MMapLogger/Export Recent Logs to Zip...", false, 101)]
        private static void ExportRecentLogs()
        {
            string dir = Log.LogDirectory;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            {
                EditorUtility.DisplayDialog(
                    "Nova MMapLogger",
                    "持久化日志目录尚不存在或暂无 .log 文件：\n" + dir,
                    "确定");
                return;
            }

            string defaultName = "LogsExport_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip";
            string savePath = EditorUtility.SaveFilePanel(
                "导出近期日志到 Zip",
                dir,
                defaultName,
                "zip");

            if (string.IsNullOrEmpty(savePath))
            {
                return;
            }

            string report = SystemEnvironmentSnapshot.Capture().ToPlainTextReport();
            string exported = LogExportUtility.ExportRecentLogsToZip(dir, savePath, 50, report);
            if (string.IsNullOrEmpty(exported))
            {
                EditorUtility.DisplayDialog(
                    "Nova MMapLogger",
                    "目录中未找到可导出的 .log 文件。",
                    "确定");
            }
            else
            {
                EditorUtility.RevealInFinder(exported);
            }
        }
    }
}
