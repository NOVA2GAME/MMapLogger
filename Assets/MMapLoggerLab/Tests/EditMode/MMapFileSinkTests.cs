using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading.Tasks;
using Nova;
using Nova.MLog;
using NUnit.Framework;

namespace Nova.MLog.Tests.EditMode
{
    public class MMapFileSinkTests
    {
        private string CreateSandboxDir(string label)
        {
            string path = Path.Combine(Path.GetTempPath(), "NovaMLogTest_" + label + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static void CleanupDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, true);
                }
            }
            catch
            {
            }
        }

        [Test]
        public void MMapFileSink_WriteFlush_SharedReadable_AndCleanDisposeDeletesMMap()
        {
            string dir = CreateSandboxDir("Basic");
            try
            {
                MLogConfig cfg = new MLogConfig
                {
                    MinLevel = LogLevel.Trace,
                    MMapBufferSizeBytes = 64 * 1024,
                    FlushIntervalMs = 5000,
                };

                string logPath;
                string mmapPath;

                using (LogHub hub = new LogHub())
                {
                    hub.MinLevel = LogLevel.Trace;
                    MMapFileSink sink = new MMapFileSink(dir, cfg, new StaticInstanceSlot(1), "test_basic_Inst1", 1001);
                    logPath = sink.CurrentLogFilePath;
                    mmapPath = sink.MMapFilePath;
                    hub.AddSink(sink);

                    Assert.IsTrue(File.Exists(mmapPath), "Active .mmap file should exist during session.");

                    for (int i = 0; i < 20; i++)
                    {
                        LogArgPack p = new LogArgPack(i);
                        hub.WriteFormatted(LogLevel.Info, "Hello MMap #{0}", in p);
                    }

                    hub.Flush();

                    // 运行期间验证外部工具可以 FileShare.ReadWrite 并发读取 .log
                    using (FileStream reader = new FileStream(logPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (StreamReader sr = new StreamReader(reader, Encoding.UTF8))
                    {
                        string content = sr.ReadToEnd();
                        StringAssert.Contains("Hello MMap #0", content);
                        StringAssert.Contains("Hello MMap #19", content);
                    }
                }

                // 正常关闭后 .mmap 应被清理，.log 应完整保留
                Assert.IsFalse(File.Exists(mmapPath), "Clean shutdown should delete .mmap file.");
                Assert.IsTrue(File.Exists(logPath), "Archived .log file should remain after shutdown.");
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Test]
        public void MMapFileSink_SimulatedCrash_RecoversUnflushedLogsOnNextStartup()
        {
            string dir = CreateSandboxDir("CrashRecovery");
            try
            {
                MLogConfig cfg = new MLogConfig
                {
                    MinLevel = LogLevel.Trace,
                    MMapBufferSizeBytes = 64 * 1024,
                    FlushIntervalMs = 60000, // 极长刷盘周期，确保测试消息仍留在 MMap 内存槽中未落盘
                    FlushThresholdRatio = 0.95f,
                };

                string crashedLogPath;
                string crashedMMapPath;

                // 会话 1：写入几条 Info 后模拟进程强杀崩盘
                using (LogHub hub1 = new LogHub())
                {
                    hub1.MinLevel = LogLevel.Trace;
                    MMapFileSink sink1 = new MMapFileSink(dir, cfg, new StaticInstanceSlot(1), "crash_sess_Inst1", 2001);
                    crashedLogPath = sink1.CurrentLogFilePath;
                    crashedMMapPath = sink1.MMapFilePath;
                    hub1.AddSink(sink1);

                    hub1.WriteFormatted(LogLevel.Info, "CRASH_LAST_LINE_01", in LogArgPack.Empty);
                    hub1.WriteFormatted(LogLevel.Info, "CRASH_LAST_LINE_02_中文", in LogArgPack.Empty);
                    hub1.WriteFormatted(LogLevel.Warning, "CRASH_LAST_LINE_03", in LogArgPack.Empty);

                    // 模拟突然强杀：不刷盘直接断开句柄并保留 .mmap
                    hub1.RemoveSink(sink1);
                    sink1.SimulateUngracefulCrashForTest();
                }

                Assert.IsTrue(File.Exists(crashedMMapPath), "Dirty .mmap must remain on disk after simulated crash.");

                // 验证崩盘瞬间 .log 尚未包含这三条未刷盘日志
                string beforeRecovery = File.ReadAllText(crashedLogPath, Encoding.UTF8);
                Assert.IsFalse(beforeRecovery.Contains("CRASH_LAST_LINE_01"), "Unflushed line should still be only in .mmap.");

                // 会话 2 启动：自动扫描并自愈恢复
                using (MMapFileSink sink2 = new MMapFileSink(dir, cfg, new StaticInstanceSlot(1), "restart_sess_Inst1", 2002))
                {
                    Assert.AreEqual(1, sink2.LastRecoverySummary.RecoveredFileCount);
                    Assert.Greater(sink2.LastRecoverySummary.RecoveredBytes, 0L);
                    Assert.AreEqual(0, sink2.LastRecoverySummary.SkippedLockedCount);
                }

                // 恢复完成后孤儿 .mmap 应被删除，原 .log 应包含恢复标记与全部三条日志
                Assert.IsFalse(File.Exists(crashedMMapPath), "Recovered orphan .mmap should be deleted.");
                string afterRecovery = File.ReadAllText(crashedLogPath, Encoding.UTF8);
                StringAssert.Contains("Nova.MLog Crash Recovery", afterRecovery);
                StringAssert.Contains("CRASH_LAST_LINE_01", afterRecovery);
                StringAssert.Contains("CRASH_LAST_LINE_02_中文", afterRecovery);
                StringAssert.Contains("CRASH_LAST_LINE_03", afterRecovery);

                int idx1 = afterRecovery.IndexOf("CRASH_LAST_LINE_01", StringComparison.Ordinal);
                int idx2 = afterRecovery.IndexOf("CRASH_LAST_LINE_02_中文", StringComparison.Ordinal);
                int idx3 = afterRecovery.IndexOf("CRASH_LAST_LINE_03", StringComparison.Ordinal);
                Assert.Less(idx1, idx2);
                Assert.Less(idx2, idx3);
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Test]
        public unsafe void MMapCrashRecovery_DualSlotOutOfOrderSeq_RecoversInChronologicalOrder()
        {
            string dir = CreateSandboxDir("DualSlotOrder");
            try
            {
                int totalBytes = 64 * 1024;
                int slotCap = MMapHeaderLayout.ComputeSlotCapacity(totalBytes);
                string mmapPath = Path.Combine(dir, "orphan_dual.mmap");
                string targetName = "target_dual_001.log";

                byte[] raw = new byte[totalBytes];
                byte[] olderPayload = Encoding.UTF8.GetBytes("OLDER_FROM_SLOT_1\n");
                byte[] newerPayload = Encoding.UTF8.GetBytes("NEWER_FROM_SLOT_0\n");

                fixed (byte* pBase = raw)
                {
                    MMapHeaderLayout.InitializeHeader(pBase, slotCap, 1, 999, DateTime.UtcNow.Ticks, targetName);

                    // 故意让 Slot 1 的代次更旧 (Seq=5)，Slot 0 的代次更新 (Seq=6)
                    MMapHeaderLayout.WriteSlotSeq(pBase, 1, 5L);
                    MMapHeaderLayout.WriteSlotSeq(pBase, 0, 6L);
                    MMapHeaderLayout.WriteActiveSlot(pBase, 0);

                    int off1 = MMapHeaderLayout.GetSlotPayloadOffset(1, slotCap);
                    Buffer.BlockCopy(olderPayload, 0, raw, off1, olderPayload.Length);
                    MMapHeaderLayout.WriteSlotOffset(pBase, 1, olderPayload.Length);

                    int off0 = MMapHeaderLayout.GetSlotPayloadOffset(0, slotCap);
                    Buffer.BlockCopy(newerPayload, 0, raw, off0, newerPayload.Length);
                    MMapHeaderLayout.WriteSlotOffset(pBase, 0, newerPayload.Length);
                }

                File.WriteAllBytes(mmapPath, raw);

                MMapRecoverySummary summary = MMapCrashRecovery.RecoverOrphanedFiles(dir, null);
                Assert.AreEqual(1, summary.RecoveredFileCount);
                Assert.IsFalse(File.Exists(mmapPath));

                string recovered = File.ReadAllText(Path.Combine(dir, targetName), Encoding.UTF8);
                int idxOlder = recovered.IndexOf("OLDER_FROM_SLOT_1", StringComparison.Ordinal);
                int idxNewer = recovered.IndexOf("NEWER_FROM_SLOT_0", StringComparison.Ordinal);
                Assert.GreaterOrEqual(idxOlder, 0);
                Assert.Greater(idxNewer, idxOlder, "Slot 1 (Seq=5) must be recovered before Slot 0 (Seq=6).");
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Test]
        public void MultiInstance_MutexSlots_LiveLockSkip_AndConcurrentZipExport_WorkTogether()
        {
            string dir = CreateSandboxDir("MultiInstance");
            try
            {
                MLogConfig cfg = new MLogConfig
                {
                    MinLevel = LogLevel.Trace,
                    MMapBufferSizeBytes = 64 * 1024,
                    FlushIntervalMs = 2000,
                };

                string appKey = "TestApp_" + Guid.NewGuid().ToString("N");
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
                ILogPlatform platform = new WindowsLogPlatform();
#else
                ILogPlatform platform = new DefaultLogPlatform();
#endif

                ILogSink sink1 = MMapFileSink.CreateOrFallback(dir, cfg, platform, appKey, out Func<string> path1, out _, out bool fb1);
                Assert.IsFalse(fb1);
                MMapFileSink mmap1 = (MMapFileSink)sink1;

                ILogSink sink2 = MMapFileSink.CreateOrFallback(dir, cfg, platform, appKey, out Func<string> path2, out _, out bool fb2);
                Assert.IsFalse(fb2);
                MMapFileSink mmap2 = (MMapFileSink)sink2;

                try
                {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
                    Assert.AreEqual(1, mmap1.InstanceSlotIndex);
                    Assert.AreEqual(2, mmap2.InstanceSlotIndex);
#endif
                    Assert.AreNotEqual(path1(), path2());
                    // 实例 2 启动自愈时，必须将正在运行中的实例 1 的 .mmap 识别为锁定并跳过
                    Assert.AreEqual(1, mmap2.LastRecoverySummary.SkippedLockedCount);
                    Assert.IsTrue(File.Exists(mmap1.MMapFilePath), "Live sibling .mmap must not be deleted.");

                    using (LogHub hub1 = new LogHub())
                    using (LogHub hub2 = new LogHub())
                    {
                        hub1.MinLevel = LogLevel.Trace;
                        hub2.MinLevel = LogLevel.Trace;
                        hub1.AddSink(mmap1);
                        hub2.AddSink(mmap2);

                        hub1.WriteFormatted(LogLevel.Info, "FROM_INSTANCE_ONE", in LogArgPack.Empty);
                        hub2.WriteFormatted(LogLevel.Info, "FROM_INSTANCE_TWO", in LogArgPack.Empty);
                        hub1.Flush();
                        hub2.Flush();

                        // 两个实例同时运行期间，一键导出 Zip 必须能共享读取两份活跃日志，并附带 system_info.txt
                        string zipPath = LogExportUtility.ExportRecentLogsToZip(
                            dir,
                            Path.Combine(dir, "export.zip"),
                            10,
                            "TEST_SYSTEM_INFO_REPORT_BODY");
                        Assert.IsTrue(File.Exists(zipPath));

                        bool foundOne = false;
                        bool foundTwo = false;
                        bool foundSysInfo = false;
                        using (ZipArchive zip = ZipFile.OpenRead(zipPath))
                        {
                            Assert.AreEqual(3, zip.Entries.Count);
                            foreach (ZipArchiveEntry entry in zip.Entries)
                            {
                                using (StreamReader sr = new StreamReader(entry.Open(), Encoding.UTF8))
                                {
                                    string text = sr.ReadToEnd();
                                    if (text.Contains("FROM_INSTANCE_ONE")) foundOne = true;
                                    if (text.Contains("FROM_INSTANCE_TWO")) foundTwo = true;
                                    if (entry.Name == "system_info.txt" && text.Contains("TEST_SYSTEM_INFO_REPORT_BODY"))
                                    {
                                        foundSysInfo = true;
                                    }
                                }
                            }
                        }

                        Assert.IsTrue(foundOne, "Zip should include active logs from Instance 1.");
                        Assert.IsTrue(foundTwo, "Zip should include active logs from Instance 2.");
                        Assert.IsTrue(foundSysInfo, "Zip should include system_info.txt when report is provided.");

                        hub1.RemoveSink(mmap1);
                        hub2.RemoveSink(mmap2);
                    }
                }
                finally
                {
                    mmap1.Dispose();
                    mmap2.Dispose();
                }

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
                // 实例 1 释放后，新实例应可立即复用 Slot 1
                using (IInstanceSlot reclaimed = platform.AcquireInstanceSlot(appKey))
                {
                    Assert.AreEqual(1, reclaimed.SlotIndex);
                }
#endif
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Test]
        public void MMapFileSink_RollingFiles_OversizedLog_AndMultiThreadStress_LoseZeroLines()
        {
            string dir = CreateSandboxDir("RollAndStress");
            try
            {
                MLogConfig cfg = new MLogConfig
                {
                    MinLevel = LogLevel.Trace,
                    MMapBufferSizeBytes = 64 * 1024, // 单槽约 32 KB
                    MaxLogFileBytes = 64 * 1024,     // 64 KB 即滚动切分
                    FlushIntervalMs = 200,
                    FlushThresholdRatio = 0.5f,
                };

                using (LogHub hub = new LogHub())
                {
                    hub.MinLevel = LogLevel.Trace;
                    MMapFileSink sink = new MMapFileSink(dir, cfg, new StaticInstanceSlot(1), "roll_Inst1", 3001);
                    hub.AddSink(sink);

                    // 1) 多线程并发写入（8 线程 x 200 条 = 1600 条，总大小 > 150 KB，必然触发多次槽切换与文件滚动）
                    const int threads = 8;
                    const int perThread = 200;
                    string pad = new string('x', 60);

                    Parallel.For(0, threads, t =>
                    {
                        for (int i = 0; i < perThread; i++)
                        {
                            LogArgPack p = new LogArgPack(t, i, pad);
                            hub.WriteFormatted(LogLevel.Info, "STRESS_T{0}_I{1}_{2}", in p);
                        }
                    });

                    // 2) 写入一条超过单槽容量 (> 32 KB) 的巨型日志，验证直写路径不丢、顺序正确
                    hub.WriteFormatted(LogLevel.Info, "BEFORE_OVERSIZED", in LogArgPack.Empty);
                    string giant = "OVERSIZED_START_" + new string('Z', 40000) + "_OVERSIZED_END";
                    hub.WriteFormatted(LogLevel.Info, giant, in LogArgPack.Empty);
                    hub.WriteFormatted(LogLevel.Info, "AFTER_OVERSIZED", in LogArgPack.Empty);

                    hub.Flush();
                }

                string[] logFiles = Directory.GetFiles(dir, "*.log");
                Array.Sort(logFiles, StringComparer.OrdinalIgnoreCase);
                Assert.GreaterOrEqual(logFiles.Length, 2, "Expected rolling split into multiple .log parts.");

                StringBuilder all = new StringBuilder();
                foreach (string f in logFiles)
                {
                    all.Append(File.ReadAllText(f, Encoding.UTF8));
                }

                string combined = all.ToString();
                int stressLines = 0;
                using (StringReader sr = new StringReader(combined))
                {
                    string line;
                    while ((line = sr.ReadLine()) != null)
                    {
                        if (line.Contains("STRESS_T")) stressLines++;
                    }
                }

                Assert.AreEqual(8 * 200, stressLines, "Every concurrent log line must be persisted without loss.");
                int idxBefore = combined.IndexOf("BEFORE_OVERSIZED", StringComparison.Ordinal);
                int idxGiantStart = combined.IndexOf("OVERSIZED_START_", StringComparison.Ordinal);
                int idxGiantEnd = combined.IndexOf("_OVERSIZED_END", StringComparison.Ordinal);
                int idxAfter = combined.IndexOf("AFTER_OVERSIZED", StringComparison.Ordinal);

                Assert.GreaterOrEqual(idxBefore, 0);
                Assert.Greater(idxGiantStart, idxBefore);
                Assert.Greater(idxGiantEnd, idxGiantStart);
                Assert.Greater(idxAfter, idxGiantEnd);
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Test]
        public void LogRetentionCleaner_EnforcesAgeCountAndBytes_AndSkipsActiveAndLockedFiles()
        {
            string dir = CreateSandboxDir("Retention");
            try
            {
                DateTime nowUtc = new DateTime(2027, 1, 15, 0, 0, 0, DateTimeKind.Utc);
                byte[] tenKb = new byte[10 * 1024];

                string expired = Path.Combine(dir, "01_expired.log");
                string locked = Path.Combine(dir, "02_locked.log");
                string oldExcess = Path.Combine(dir, "03_old_excess.log");
                string keepRecent = Path.Combine(dir, "04_keep_recent.log");
                string active = Path.Combine(dir, "05_active.log");

                File.WriteAllBytes(expired, tenKb);
                File.WriteAllBytes(locked, tenKb);
                File.WriteAllBytes(oldExcess, tenKb);
                File.WriteAllBytes(keepRecent, tenKb);
                File.WriteAllBytes(active, tenKb);

                File.SetLastWriteTimeUtc(expired, nowUtc.AddDays(-10));
                File.SetLastWriteTimeUtc(locked, nowUtc.AddDays(-9));
                File.SetLastWriteTimeUtc(oldExcess, nowUtc.AddDays(-2));
                File.SetLastWriteTimeUtc(keepRecent, nowUtc.AddDays(-1));
                File.SetLastWriteTimeUtc(active, nowUtc);

                using (FileStream lockHolder = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    int deleted = LogRetentionCleaner.CleanOldLogs(
                        dir,
                        active,
                        maxRetentionDays: 7,
                        maxRetentionFileCount: 3, // locked + keepRecent + active = 3
                        maxRetentionTotalBytes: 1024 * 1024,
                        utcNowOverride: nowUtc);

                    Assert.AreEqual(2, deleted);
                    Assert.IsFalse(File.Exists(expired), "Expired file should be deleted.");
                    Assert.IsTrue(File.Exists(locked), "Locked sibling file must be skipped safely.");
                    Assert.IsFalse(File.Exists(oldExcess), "Excess oldest unlocked file should be deleted.");
                    Assert.IsTrue(File.Exists(keepRecent), "Recent file within count limit should remain.");
                    Assert.IsTrue(File.Exists(active), "Active file must never be deleted.");
                }
            }
            finally
            {
                CleanupDir(dir);
            }
        }

        [Test]
        public void FileStreamFallbackSink_WritesRollsAndFlushesCleanly()
        {
            string dir = CreateSandboxDir("Fallback");
            try
            {
                MLogConfig cfg = new MLogConfig
                {
                    MinLevel = LogLevel.Trace,
                    MaxLogFileBytes = 64 * 1024,
                    FlushIntervalMs = 200,
                };

                using (LogHub hub = new LogHub())
                {
                    hub.MinLevel = LogLevel.Trace;
                    FileStreamFallbackSink fallback = new FileStreamFallbackSink(dir, cfg, new StaticInstanceSlot(1), "fb_Inst1");
                    hub.AddSink(fallback);

                    for (int i = 0; i < 50; i++)
                    {
                        LogArgPack p = new LogArgPack(i);
                        hub.WriteFormatted(LogLevel.Info, "FALLBACK_LINE_{0}", in p);
                    }

                    hub.Flush();
                }

                string[] logs = Directory.GetFiles(dir, "*.log");
                Assert.AreEqual(1, logs.Length);
                string text = File.ReadAllText(logs[0], Encoding.UTF8);
                StringAssert.Contains("FALLBACK_LINE_0", text);
                StringAssert.Contains("FALLBACK_LINE_49", text);
            }
            finally
            {
                CleanupDir(dir);
            }
        }
    }
}
