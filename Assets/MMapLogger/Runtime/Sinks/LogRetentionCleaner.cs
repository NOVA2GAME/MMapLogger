using System;
using System.Collections.Generic;
using System.IO;

namespace Nova.MLog
{
    /// <summary>
    /// 历史日志自动清理器：按保留天数、最大文件数、最大总磁盘空间三上限从最旧文件开始清理，
    /// 自动跳过活跃文件与正在被双开兄弟进程或外部文本编辑器锁定的文件。
    /// </summary>
    internal static class LogRetentionCleaner
    {
        public static int CleanOldLogs(
            string logDirectory,
            string activeLogFilePath,
            int maxRetentionDays,
            int maxRetentionFileCount,
            long maxRetentionTotalBytes,
            DateTime? utcNowOverride = null)
        {
            if (string.IsNullOrEmpty(logDirectory) || !Directory.Exists(logDirectory))
            {
                return 0;
            }

            string activeFull = string.IsNullOrEmpty(activeLogFilePath)
                ? string.Empty
                : Path.GetFullPath(activeLogFilePath);

            FileInfo[] files;
            try
            {
                DirectoryInfo dirInfo = new DirectoryInfo(logDirectory);
                files = dirInfo.GetFiles("*.log", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return 0;
            }

            if (files == null || files.Length == 0)
            {
                return 0;
            }

            // 按最后修改时间升序排列（最旧在前）
            Array.Sort(files, CompareOldestFirst);

            DateTime nowUtc = utcNowOverride ?? DateTime.UtcNow;
            long totalBytes = 0;
            List<FileInfo> ordered = new List<FileInfo>(files.Length);
            for (int i = 0; i < files.Length; i++)
            {
                FileInfo f = files[i];
                try
                {
                    totalBytes += f.Length;
                    ordered.Add(f);
                }
                catch
                {
                }
            }

            int remainingCount = ordered.Count;
            int deletedCount = 0;

            for (int i = 0; i < ordered.Count; i++)
            {
                FileInfo f = ordered[i];
                string fullPath;
                try
                {
                    fullPath = f.FullName;
                }
                catch
                {
                    continue;
                }

                if (!string.IsNullOrEmpty(activeFull) &&
                    string.Equals(fullPath, activeFull, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool expiredByAge = maxRetentionDays > 0 &&
                    (nowUtc - f.LastWriteTimeUtc).TotalDays > maxRetentionDays;
                bool exceedsCount = maxRetentionFileCount > 0 && remainingCount > maxRetentionFileCount;
                bool exceedsBytes = maxRetentionTotalBytes > 0 && totalBytes > maxRetentionTotalBytes;

                if (!expiredByAge && !exceedsCount && !exceedsBytes)
                {
                    continue;
                }

                long size = 0;
                try { size = f.Length; } catch { }

                try
                {
                    f.Delete();
                    deletedCount++;
                    remainingCount--;
                    totalBytes -= size;
                }
                catch
                {
                    // 文件被双开兄弟进程或外部工具占用 -> 静默跳过
                }
            }

            return deletedCount;
        }

        private static int CompareOldestFirst(FileInfo a, FileInfo b)
        {
            int cmp = a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc);
            if (cmp != 0)
            {
                return cmp;
            }

            return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        }
    }
}
