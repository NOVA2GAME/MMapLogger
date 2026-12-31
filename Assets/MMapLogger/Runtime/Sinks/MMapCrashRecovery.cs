using System;
using System.IO;
using System.Text;

namespace Nova.MLog
{
    internal readonly struct MMapRecoverySummary
    {
        public readonly int RecoveredFileCount;
        public readonly long RecoveredBytes;
        public readonly int SkippedLockedCount;

        public MMapRecoverySummary(int recoveredFileCount, long recoveredBytes, int skippedLockedCount)
        {
            RecoveredFileCount = recoveredFileCount;
            RecoveredBytes = recoveredBytes;
            SkippedLockedCount = skippedLockedCount;
        }
    }

    /// <summary>
    /// 启动自愈器：独占探测遗留 .mmap 文件，自动跳过正在运行的双开兄弟进程，
    /// 将崩盘残留的双槽有效 UTF-8 日志按代次顺序追加回原 .log 文件并清理 .mmap。
    /// </summary>
    internal static class MMapCrashRecovery
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, false);

        public static MMapRecoverySummary RecoverOrphanedFiles(string logDirectory, string activeMMapPath)
        {
            if (string.IsNullOrEmpty(logDirectory) || !Directory.Exists(logDirectory))
            {
                return default;
            }

            string activeFull = string.IsNullOrEmpty(activeMMapPath)
                ? string.Empty
                : Path.GetFullPath(activeMMapPath);

            string[] candidates;
            try
            {
                candidates = Directory.GetFiles(logDirectory, "*.mmap", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return default;
            }

            int recoveredFiles = 0;
            long recoveredBytes = 0;
            int skippedLocked = 0;
            byte[] headerBuf = new byte[MMapHeaderLayout.HeaderSize];

            for (int i = 0; i < candidates.Length; i++)
            {
                string mmapPath = candidates[i];
                string fullCandidate = Path.GetFullPath(mmapPath);
                if (!string.IsNullOrEmpty(activeFull) &&
                    string.Equals(fullCandidate, activeFull, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool shouldDelete = false;
                try
                {
                    // 核心双开隔离探测：以 FileShare.None 独占打开，运行中的兄弟进程必抛 IOException
                    using (FileStream fs = new FileStream(mmapPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    {
                        shouldDelete = true;
                        if (fs.Length >= MMapHeaderLayout.HeaderSize)
                        {
                            int read = ReadExact(fs, headerBuf, MMapHeaderLayout.HeaderSize);
                            if (read == MMapHeaderLayout.HeaderSize &&
                                MMapHeaderLayout.TryParseHeaderFromBytes(
                                    headerBuf,
                                    fs.Length,
                                    out int slotCapacity,
                                    out int slot0Offset,
                                    out long slot0Seq,
                                    out int slot1Offset,
                                    out long slot1Seq,
                                    out string targetLogName))
                            {
                                int totalPending = slot0Offset + slot1Offset;
                                if (totalPending > 0)
                                {
                                    string safeTargetName = ResolveSafeTargetFileName(targetLogName, mmapPath);
                                    string targetLogPath = Path.Combine(logDirectory, safeTargetName);
                                    long written = AppendSlotsToLog(
                                        fs,
                                        targetLogPath,
                                        slotCapacity,
                                        slot0Offset,
                                        slot0Seq,
                                        slot1Offset,
                                        slot1Seq);

                                    if (written > 0)
                                    {
                                        recoveredFiles++;
                                        recoveredBytes += written;
                                    }
                                }
                            }
                        }
                    }
                }
                catch (IOException)
                {
                    // 被双开兄弟进程独占占用 -> 安全跳过
                    skippedLocked++;
                    continue;
                }
                catch (UnauthorizedAccessException)
                {
                    skippedLocked++;
                    continue;
                }
                catch
                {
                    // 损坏或无法读取的文件不影响宿主启动
                    continue;
                }

                if (shouldDelete)
                {
                    try
                    {
                        File.Delete(mmapPath);
                    }
                    catch
                    {
                    }
                }
            }

            return new MMapRecoverySummary(recoveredFiles, recoveredBytes, skippedLocked);
        }

        private static long AppendSlotsToLog(
            FileStream mmapStream,
            string targetLogPath,
            int slotCapacity,
            int slot0Offset,
            long slot0Seq,
            int slot1Offset,
            long slot1Seq)
        {
            // 按 Seq 从小到大排序，保证双槽恢复严格按写入先后顺序
            int firstSlot, firstLen, secondSlot, secondLen;
            if (slot0Offset > 0 && slot1Offset > 0)
            {
                if (slot0Seq <= slot1Seq)
                {
                    firstSlot = 0; firstLen = slot0Offset;
                    secondSlot = 1; secondLen = slot1Offset;
                }
                else
                {
                    firstSlot = 1; firstLen = slot1Offset;
                    secondSlot = 0; secondLen = slot0Offset;
                }
            }
            else if (slot0Offset > 0)
            {
                firstSlot = 0; firstLen = slot0Offset;
                secondSlot = -1; secondLen = 0;
            }
            else
            {
                firstSlot = 1; firstLen = slot1Offset;
                secondSlot = -1; secondLen = 0;
            }

            long totalWritten = 0;
            using (FileStream logStream = new FileStream(
                targetLogPath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite))
            {
                byte[] bannerStart = Utf8NoBom.GetBytes(
                    "\n--- [Nova.MLog Crash Recovery UTC " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] ---\n");
                logStream.Write(bannerStart, 0, bannerStart.Length);

                totalWritten += CopySlotPayload(mmapStream, logStream, firstSlot, firstLen, slotCapacity);
                if (secondSlot >= 0 && secondLen > 0)
                {
                    totalWritten += CopySlotPayload(mmapStream, logStream, secondSlot, secondLen, slotCapacity);
                }

                byte[] bannerEnd = Utf8NoBom.GetBytes("--- [End Crash Recovery] ---\n");
                logStream.Write(bannerEnd, 0, bannerEnd.Length);
                logStream.Flush(true);
            }

            return totalWritten;
        }

        private static long CopySlotPayload(
            FileStream mmapStream,
            FileStream logStream,
            int slotIndex,
            int length,
            int slotCapacity)
        {
            if (length <= 0) return 0;

            long payloadOffset = MMapHeaderLayout.GetSlotPayloadOffset(slotIndex, slotCapacity);
            mmapStream.Seek(payloadOffset, SeekOrigin.Begin);

            byte[] buffer = new byte[Math.Min(length, 32 * 1024)];
            int remaining = length;
            long written = 0;
            bool lastWasNewLine = false;

            while (remaining > 0)
            {
                int toRead = Math.Min(remaining, buffer.Length);
                int read = mmapStream.Read(buffer, 0, toRead);
                if (read <= 0)
                {
                    break;
                }

                logStream.Write(buffer, 0, read);
                lastWasNewLine = buffer[read - 1] == (byte)'\n';
                written += read;
                remaining -= read;
            }

            if (written > 0 && !lastWasNewLine)
            {
                logStream.WriteByte((byte)'\n');
            }

            return written;
        }

        private static int ReadExact(FileStream stream, byte[] buffer, int count)
        {
            int total = 0;
            while (total < count)
            {
                int r = stream.Read(buffer, total, count - total);
                if (r <= 0) break;
                total += r;
            }
            return total;
        }

        private static string ResolveSafeTargetFileName(string rawName, string mmapPath)
        {
            if (!string.IsNullOrEmpty(rawName))
            {
                // 仅允许纯文件名，杜绝路径穿越
                string baseName = Path.GetFileName(rawName.Trim());
                if (!string.IsNullOrEmpty(baseName) &&
                    baseName.IndexOf("..", StringComparison.Ordinal) < 0 &&
                    baseName.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
                {
                    return baseName;
                }
            }

            return "recovered_" + Path.GetFileNameWithoutExtension(mmapPath) + ".log";
        }
    }
}
