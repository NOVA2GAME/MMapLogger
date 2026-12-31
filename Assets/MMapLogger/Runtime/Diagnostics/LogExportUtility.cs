using System;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Nova.MLog
{
    /// <summary>
    /// 现场排查日志导出工具：支持在运行期（含 Windows 双开并发写入）安全读取近期 .log 并一键打包为 .zip，
    /// 可附带当前设备的系统与硬件环境报告（system_info.txt）。
    /// </summary>
    internal static class LogExportUtility
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, false);

        /// <summary>
        /// 将指定日志目录中最近的若干个 .log 文件打包为单个 .zip 文件。
        /// 使用 <see cref="FileShare.ReadWrite"/> + <see cref="FileShare.Delete"/> 共享读取，绝不因双开占用失败。
        /// </summary>
        /// <param name="logDirectory">日志根目录。</param>
        /// <param name="outputZipPath">目标 .zip 完整路径；为空时自动在日志目录内生成带时间戳的归档。</param>
        /// <param name="maxFileCount">最多包含的近期 .log 文件数（默认 20）。</param>
        /// <param name="systemInfoReport">可选的系统环境纯文本报告；非空时自动附带为压缩包内 <c>system_info.txt</c>。</param>
        /// <returns>成功时返回生成的 .zip 完整路径；目录无日志或失败时返回空字符串。</returns>
        public static string ExportRecentLogsToZip(
            string logDirectory,
            string outputZipPath = null,
            int maxFileCount = 20,
            string systemInfoReport = null)
        {
            if (string.IsNullOrEmpty(logDirectory) || !Directory.Exists(logDirectory))
            {
                return string.Empty;
            }

            if (maxFileCount < 1) maxFileCount = 1;

            FileInfo[] logFiles;
            try
            {
                logFiles = new DirectoryInfo(logDirectory).GetFiles("*.log", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return string.Empty;
            }

            if (logFiles == null || logFiles.Length == 0)
            {
                return string.Empty;
            }

            // 按最新修改时间降序排列，优先打包最近的现场日志
            Array.Sort(logFiles, CompareNewestFirst);

            int takeCount = Math.Min(logFiles.Length, maxFileCount);
            string finalZipPath = string.IsNullOrEmpty(outputZipPath)
                ? Path.Combine(logDirectory, "LogsExport_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".zip")
                : outputZipPath;

            string zipDir = Path.GetDirectoryName(finalZipPath);
            if (!string.IsNullOrEmpty(zipDir) && !Directory.Exists(zipDir))
            {
                Directory.CreateDirectory(zipDir);
            }

            string tempZipPath = finalZipPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            int archivedCount = 0;

            try
            {
                using (FileStream zipStream = new FileStream(tempZipPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (ZipArchive archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: false))
                {
                    byte[] copyBuf = new byte[32 * 1024];

                    for (int i = 0; i < takeCount; i++)
                    {
                        FileInfo fi = logFiles[i];
                        try
                        {
                            using (FileStream src = new FileStream(
                                fi.FullName,
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.ReadWrite | FileShare.Delete))
                            {
                                ZipArchiveEntry entry = archive.CreateEntry(fi.Name, CompressionLevel.Optimal);
                                using (Stream dst = entry.Open())
                                {
                                    int read;
                                    while ((read = src.Read(copyBuf, 0, copyBuf.Length)) > 0)
                                    {
                                        dst.Write(copyBuf, 0, read);
                                    }
                                }
                                archivedCount++;
                            }
                        }
                        catch
                        {
                            // 单个文件不可读时跳过，不阻塞其余现场日志导出
                        }
                    }

                    // 附带当前机器系统与硬件环境报告，便于现场一步排查
                    if (archivedCount > 0 && !string.IsNullOrEmpty(systemInfoReport))
                    {
                        try
                        {
                            ZipArchiveEntry infoEntry = archive.CreateEntry("system_info.txt", CompressionLevel.Optimal);
                            byte[] infoBytes = Utf8NoBom.GetBytes(systemInfoReport);
                            using (Stream dst = infoEntry.Open())
                            {
                                dst.Write(infoBytes, 0, infoBytes.Length);
                            }
                        }
                        catch
                        {
                        }
                    }
                }

                if (archivedCount == 0)
                {
                    TryDeleteQuietly(tempZipPath);
                    return string.Empty;
                }

                if (File.Exists(finalZipPath))
                {
                    File.Delete(finalZipPath);
                }

                File.Move(tempZipPath, finalZipPath);
                return finalZipPath;
            }
            catch
            {
                TryDeleteQuietly(tempZipPath);
                return string.Empty;
            }
        }

        private static int CompareNewestFirst(FileInfo a, FileInfo b)
        {
            int cmp = b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);
            if (cmp != 0)
            {
                return cmp;
            }

            return string.Compare(b.Name, a.Name, StringComparison.OrdinalIgnoreCase);
        }

        private static void TryDeleteQuietly(string path)
        {
            try
            {
                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
            }
        }
    }
}
