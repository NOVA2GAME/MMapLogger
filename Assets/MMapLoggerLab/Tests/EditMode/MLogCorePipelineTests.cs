using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Nova;
using Nova.MLog;
using NUnit.Framework;

namespace Nova.MLog.Tests.EditMode
{
    public class MLogCorePipelineTests
    {
        private sealed class CapturingSink : ILogSink
        {
            public readonly List<string> Lines = new List<string>();
            public readonly List<string> Messages = new List<string>();
            public readonly List<string> Stacks = new List<string>();
            public readonly List<LogLevel> Levels = new List<LogLevel>();
            public readonly List<ulong> Hashes = new List<ulong>();
            public int FlushCount;
            public bool Disposed;
            public bool ThrowOnWrite;

            public void Write(in LogRecord record)
            {
                if (ThrowOnWrite)
                {
                    throw new InvalidOperationException("Simulated sink failure");
                }

                lock (Lines)
                {
                    Lines.Add(record.GetLineString());
                    Messages.Add(record.GetMessageString());
                    Stacks.Add(record.GetStackTraceString());
                    Levels.Add(record.Level);
                    Hashes.Add(record.CollapseHash64);
                }
            }

            public void Flush()
            {
                FlushCount++;
            }

            public void Dispose()
            {
                Disposed = true;
            }
        }

        [Test]
        public void Formatter_AllPrimitiveLogArgs_AndTemplateEscaping_FormatAccurately()
        {
            using (LogHub hub = new LogHub())
            {
                CapturingSink sink = new CapturingSink();
                hub.MinLevel = LogLevel.Trace;
                hub.CachedFrameCount = 42;
                hub.AddSink(sink);

                LogArgPack pack = new LogArgPack(
                    true,
                    -123456789L,
                    ulong.MaxValue,
                    3.14159f,
                    2.718281828d,
                    "中文UTF8🚀");

                hub.WriteFormatted(
                    LogLevel.Info,
                    "{{Escaped}} bool={0} i64={1} u64={2} f={3} d={4} s={5} missing={99}",
                    in pack);

                Assert.AreEqual(1, sink.Messages.Count);
                Assert.AreEqual(
                    "{Escaped} bool=true i64=-123456789 u64=18446744073709551615 f=3.1416 d=2.718282 s=中文UTF8🚀 missing={99}",
                    sink.Messages[0]);

                StringAssert.Contains("[F:000042]", sink.Lines[0]);
                StringAssert.Contains("[INFO] ", sink.Lines[0]);
                Assert.IsTrue(sink.Lines[0].EndsWith("\n"));
            }
        }

        [Test]
        public void Formatter_SpecialNumbers_AndNullArgs_HandleSafely()
        {
            using (LogHub hub = new LogHub())
            {
                CapturingSink sink = new CapturingSink();
                hub.MinLevel = LogLevel.Trace;
                hub.AddSink(sink);

                string nullStr = null;
                LogArgPack pack = new LogArgPack(
                    long.MinValue,
                    float.NaN,
                    double.PositiveInfinity,
                    double.NegativeInfinity,
                    nullStr,
                    LogArg.FromObject(null));

                hub.WriteFormatted(LogLevel.Warning, "{0}|{1}|{2}|{3}|{4}|{5}", in pack);

                Assert.AreEqual(1, sink.Messages.Count);
                Assert.AreEqual("-9223372036854775808|NaN|Infinity|-Infinity|null|null", sink.Messages[0]);
                StringAssert.Contains("[WARNING] ", sink.Lines[0]);
            }
        }

        [Test]
        public void Formatter_ZeroGcHotPath_AllocatesZeroBytesAfterWarmup()
        {
            using (LogHub hub = new LogHub())
            {
                RingBufferSink ring = new RingBufferSink(maxEntries: 256, arenaBytes: 64 * 1024);
                hub.MinLevel = LogLevel.Trace;
                hub.CachedFrameCount = 7;
                hub.AddSink(ring);

                const string fmt = "[Net] recv cmd={0} seq={1} latency={2}ms ok={3}";

                // Warmup thread-local formatter & timestamp cache
                for (int i = 0; i < 16; i++)
                {
                    LogArgPack warmup = new LogArgPack(1001, i, 12.5f, true);
                    hub.WriteFormatted(LogLevel.Info, fmt, in warmup);
                }

                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();

                long before = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 200; i++)
                {
                    LogArgPack pack = new LogArgPack(1001, i, 12.5f, true);
                    hub.WriteFormatted(LogLevel.Info, fmt, in pack);
                }
                long after = GC.GetAllocatedBytesForCurrentThread();

                Assert.AreEqual(0L, after - before, "Expected zero managed allocations on formatted hot path + RingBufferSink.");
                Assert.AreEqual(216, ring.Count);
            }
        }

        [Test]
        public void LogHub_MinLevelFiltering_AndSinkFailureIsolation_WorkCorrectly()
        {
            using (LogHub hub = new LogHub())
            {
                CapturingSink badSink = new CapturingSink { ThrowOnWrite = true };
                CapturingSink goodSink = new CapturingSink();

                hub.ApplyConfig(new MLogConfig { MinLevel = LogLevel.Warning });
                hub.AddSink(badSink);
                hub.AddSink(goodSink);

                hub.WriteFormatted(LogLevel.Debug, "ignored debug", in LogArgPack.Empty);
                hub.WriteFormatted(LogLevel.Info, "ignored info", in LogArgPack.Empty);
                hub.WriteFormatted(LogLevel.Warning, "kept warn", in LogArgPack.Empty);
                hub.WriteFormatted(LogLevel.Error, "kept error", in LogArgPack.Empty, "at Foo.Bar()");

                Assert.AreEqual(2, goodSink.Messages.Count);
                Assert.AreEqual("kept warn", goodSink.Messages[0]);
                Assert.AreEqual("kept error", goodSink.Messages[1]);
                Assert.AreEqual("at Foo.Bar()", goodSink.Stacks[1]);

                // 热更新级别放开 Info
                hub.ApplyConfig(new MLogConfig { MinLevel = LogLevel.Info });
                hub.WriteFormatted(LogLevel.Info, "now visible", in LogArgPack.Empty);
                Assert.AreEqual(3, goodSink.Messages.Count);
                Assert.AreEqual("now visible", goodSink.Messages[2]);
            }
        }

        [Test]
        public void RingBufferSink_WrapAround_ArenaEviction_AndCollapseHash_AreConsistent()
        {
            using (LogHub hub = new LogHub())
            {
                // 最小容量 64 条、64 KB Arena，写入超过容量验证正确驱逐与顺序
                RingBufferSink ring = new RingBufferSink(maxEntries: 64, arenaBytes: 64 * 1024);
                hub.MinLevel = LogLevel.Trace;
                hub.AddSink(ring);

                for (int i = 0; i < 150; i++)
                {
                    LogArgPack p = new LogArgPack(i);
                    hub.WriteFormatted(i % 2 == 0 ? LogLevel.Info : LogLevel.Warning, "entry #{0}", in p);
                }

                Assert.AreEqual(64, ring.Count);
                LogLevelCounts counts = ring.GetLevelCounts();
                Assert.AreEqual(64, counts.Total);
                Assert.AreEqual(32, counts.Info);
                Assert.AreEqual(32, counts.Warning);

                List<RingEntryView> snapshot = new List<RingEntryView>();
                ring.CopySnapshotHeaders(snapshot, out long rev);
                Assert.AreEqual(64, snapshot.Count);
                Assert.GreaterOrEqual(rev, 150L);

                // 最旧的应为 #86，最新的应为 #149
                Assert.IsTrue(ring.TryReadMessageText(snapshot[0].SequenceId, out string firstMsg));
                Assert.AreEqual("entry #86", firstMsg);
                Assert.IsTrue(ring.TryReadMessageText(snapshot[snapshot.Count - 1].SequenceId, out string lastMsg));
                Assert.AreEqual("entry #149", lastMsg);

                // 验证字节池回卷覆盖（每条 ~2 KB，写入 60 条 > 64 KB）
                ring.Clear();
                Assert.AreEqual(0, ring.Count);
                string payload = new string('A', 2000);
                for (int i = 0; i < 60; i++)
                {
                    LogArgPack p = new LogArgPack(i, payload);
                    hub.WriteFormatted(LogLevel.Info, "big-{0}-{1}", in p);
                }

                ring.CopySnapshotHeaders(snapshot, out _);
                Assert.Greater(snapshot.Count, 20);
                Assert.Less(snapshot.Count, 40);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    Assert.IsTrue(ring.TryReadMessageText(snapshot[i].SequenceId, out string m));
                    StringAssert.StartsWith("big-", m);
                    Assert.AreEqual(2000 + ("big-" + (60 - snapshot.Count + i) + "-").Length, m.Length);
                }

                // 验证相同级别+内容产生相同 CollapseHash，不同级别产生不同 CollapseHash
                ring.Clear();
                hub.WriteFormatted(LogLevel.Info, "dup-msg", in LogArgPack.Empty);
                hub.WriteFormatted(LogLevel.Info, "dup-msg", in LogArgPack.Empty);
                hub.WriteFormatted(LogLevel.Warning, "dup-msg", in LogArgPack.Empty);
                ring.CopySnapshotHeaders(snapshot, out _);
                Assert.AreEqual(3, snapshot.Count);
                Assert.AreEqual(snapshot[0].CollapseHash64, snapshot[1].CollapseHash64);
                Assert.AreNotEqual(snapshot[0].CollapseHash64, snapshot[2].CollapseHash64);
            }
        }

        [Test]
        public void RingBufferSink_ConcurrentMultiThreadWrites_NeverCorruptState()
        {
            using (LogHub hub = new LogHub())
            {
                RingBufferSink ring = new RingBufferSink(maxEntries: 512, arenaBytes: 256 * 1024);
                hub.MinLevel = LogLevel.Trace;
                hub.AddSink(ring);

                const int threadCount = 8;
                const int perThread = 200;

                Parallel.For(0, threadCount, t =>
                {
                    for (int i = 0; i < perThread; i++)
                    {
                        LogArgPack p = new LogArgPack(t, i);
                        hub.WriteFormatted(LogLevel.Info, "T{0}-M{1}", in p);
                    }
                });

                Assert.AreEqual(512, ring.Count);
                List<RingEntryView> snapshot = new List<RingEntryView>();
                ring.CopySnapshotHeaders(snapshot, out _);
                Assert.AreEqual(512, snapshot.Count);
                for (int i = 0; i < snapshot.Count; i++)
                {
                    Assert.IsTrue(ring.TryReadMessageText(snapshot[i].SequenceId, out string msg));
                    StringAssert.StartsWith("T", msg);
                    StringAssert.Contains("-M", msg);
                }
            }
        }

        [Test]
        public void MLogConfig_ClampInPlace_EnforcesSafeBounds()
        {
            MLogConfig cfg = new MLogConfig
            {
                MMapBufferSizeBytes = 100,
                FlushIntervalMs = -5,
                FlushThresholdRatio = float.NaN,
                MaxLogFileBytes = 1,
                MaxRetentionDays = -10,
                MaxRetentionFileCount = 0,
                MaxRetentionTotalBytes = 10,
                RingBufferMaxEntries = 1,
                RingBufferArenaBytes = 1,
            };

            cfg.ClampInPlace();

            Assert.AreEqual(MLogConfig.MinMMapBufferBytes, cfg.MMapBufferSizeBytes);
            Assert.AreEqual(MLogConfig.MinFlushIntervalMs, cfg.FlushIntervalMs);
            Assert.AreEqual(0.5f, cfg.FlushThresholdRatio, 0.0001f);
            Assert.AreEqual(MLogConfig.MinLogFileBytes, cfg.MaxLogFileBytes);
            Assert.AreEqual(0, cfg.MaxRetentionDays);
            Assert.AreEqual(1, cfg.MaxRetentionFileCount);
            Assert.AreEqual(1024L * 1024, cfg.MaxRetentionTotalBytes);
            Assert.AreEqual(MLogConfig.MinRingEntries, cfg.RingBufferMaxEntries);
            Assert.AreEqual(MLogConfig.MinRingArenaBytes, cfg.RingBufferArenaBytes);
        }

        [Test]
        public void LogHub_AutoStackTrace_CapturesForConfiguredMinLevelAndStripsInternalFrames()
        {
            using (LogHub hub = new LogHub())
            {
                CapturingSink sink = new CapturingSink();
                hub.ApplyConfig(new MLogConfig
                {
                    MinLevel = LogLevel.Trace,
                    StackTraceMinLevel = LogLevel.Error,
                });
                hub.AddSink(sink);

                hub.WriteFormatted(LogLevel.Info, "info no stack", in LogArgPack.Empty);
                hub.WriteFormatted(LogLevel.Warning, "warn no stack", in LogArgPack.Empty);
                hub.WriteFormatted(LogLevel.Error, "error with stack", in LogArgPack.Empty);

                Assert.AreEqual(3, sink.Stacks.Count);
                Assert.IsEmpty(sink.Stacks[0], "Info should not auto-capture stack trace by default.");
                Assert.IsEmpty(sink.Stacks[1], "Warning should not auto-capture stack trace by default.");
                Assert.IsNotEmpty(sink.Stacks[2], "Error should auto-capture caller stack trace.");
                StringAssert.Contains(nameof(LogHub_AutoStackTrace_CapturesForConfiguredMinLevelAndStripsInternalFrames), sink.Stacks[2]);
                StringAssert.DoesNotContain("Nova.MLog.LogHub.", sink.Stacks[2]);

                // 调低至 Warning 后，Warning 也应自动带堆栈
                hub.ApplyConfig(new MLogConfig
                {
                    MinLevel = LogLevel.Trace,
                    StackTraceMinLevel = LogLevel.Warning,
                });
                hub.WriteFormatted(LogLevel.Warning, "warn with stack", in LogArgPack.Empty);
                Assert.IsNotEmpty(sink.Stacks[3]);
            }
        }

        [Test]
        public void SystemEnvironmentSnapshot_FormatHelpers_WorkAccurately()
        {
            Assert.AreEqual("Shader Model 5.0", SystemEnvironmentSnapshot.FormatShaderLevel(50));
            Assert.AreEqual("Shader Model 3.5", SystemEnvironmentSnapshot.FormatShaderLevel(35));
            Assert.AreEqual("512 MB", SystemEnvironmentSnapshot.FormatMegabytes(512));
            StringAssert.Contains("16.0 GB", SystemEnvironmentSnapshot.FormatMegabytes(16384));
            Assert.AreEqual("512 B", SystemEnvironmentSnapshot.FormatBytes(512));
            StringAssert.Contains("2.0 MB", SystemEnvironmentSnapshot.FormatBytes(2L * 1024 * 1024));

            string netSummary = SystemEnvironmentSnapshot.QueryNetworkSummary(UnityEngine.NetworkReachability.ReachableViaLocalAreaNetwork);
            Assert.IsNotEmpty(netSummary);
            StringAssert.DoesNotContain("127.0.0.1", netSummary);
        }

        [Test]
        public void RingBufferSink_ProtectedErrorRing_PreservesEarlyErrorsAcrossMainRingFlood()
        {
            using (LogHub hub = new LogHub())
            {
                RingBufferSink ring = new RingBufferSink(
                    maxEntries: 64,
                    arenaBytes: 64 * 1024,
                    errorRingMaxEntries: 16,
                    errorRingArenaBytes: 64 * 1024);
                hub.MinLevel = LogLevel.Trace;
                hub.AddSink(ring);

                hub.WriteFormatted(LogLevel.Error, "EARLY_BOOT_ERROR", in LogArgPack.Empty, "at Boot.Run()");
                hub.WriteFormatted(LogLevel.Fatal, "EARLY_BOOT_FATAL", in LogArgPack.Empty, "at Boot.Crash()");

                // 用 300 条普通 Info 彻底冲掉 64 容量的主环
                for (int i = 0; i < 300; i++)
                {
                    LogArgPack p = new LogArgPack(i);
                    hub.WriteFormatted(LogLevel.Info, "flood info #{0}", in p);
                }

                // 64 条主环 Info + 2 条保护副环 Error/Fatal = 66 条
                Assert.AreEqual(66, ring.Count);
                LogLevelCounts counts = ring.GetLevelCounts();
                Assert.AreEqual(64, counts.Info);
                Assert.AreEqual(1, counts.Error);
                Assert.AreEqual(1, counts.Fatal);

                List<RingEntryView> views = new List<RingEntryView>();
                ring.CopySnapshotHeaders(views, out _);
                Assert.AreEqual(66, views.Count);

                // 前两条必须仍是早期报错且按序列号严格升序
                Assert.IsTrue(ring.IsProtectedErrorOnly(views[0].SequenceId));
                Assert.IsTrue(ring.IsProtectedErrorOnly(views[1].SequenceId));
                Assert.IsFalse(ring.IsProtectedErrorOnly(views[2].SequenceId));
                Assert.Less(views[0].SequenceId, views[1].SequenceId);
                Assert.Less(views[1].SequenceId, views[2].SequenceId);

                Assert.IsTrue(ring.TryReadEntryText(views[0].SequenceId, out string errMsg, out string errStack));
                Assert.AreEqual("EARLY_BOOT_ERROR", errMsg);
                Assert.AreEqual("at Boot.Run()", errStack);

                Assert.IsTrue(ring.TryReadEntryText(views[1].SequenceId, out string fatalMsg, out string fatalStack));
                Assert.AreEqual("EARLY_BOOT_FATAL", fatalMsg);
                Assert.AreEqual("at Boot.Crash()", fatalStack);
            }
        }

        [Test]
        public void CommandRegistry_TokenizeRegisterExecuteAndAutoComplete_WorkCleanly()
        {
            List<string> tokens = MLogCommandRegistry.Tokenize("spawn \"Boss Dragon\" 'tier 2' 99");
            Assert.AreEqual(4, tokens.Count);
            Assert.AreEqual("spawn", tokens[0]);
            Assert.AreEqual("Boss Dragon", tokens[1]);
            Assert.AreEqual("tier 2", tokens[2]);
            Assert.AreEqual("99", tokens[3]);

            MLogCommandRegistry reg = new MLogCommandRegistry(registerBuiltIns: false);
            string[] captured = null;
            reg.Register("teleport", "Teleport player", args => captured = args);
            reg.Register("timescale", "Set time scale", _ => { });

            Assert.AreEqual("teleport", reg.AutoComplete("tel"));
            Assert.AreEqual("timescale", reg.AutoComplete("tim"));
            Assert.AreEqual(string.Empty, reg.AutoComplete("zzz"));

            Assert.IsTrue(reg.Execute("teleport \"Zone A\" 10 20"));
            Assert.IsNotNull(captured);
            Assert.AreEqual(3, captured.Length);
            Assert.AreEqual("Zone A", captured[0]);
            Assert.AreEqual("10", captured[1]);
            Assert.AreEqual("20", captured[2]);

            Assert.IsTrue(reg.Unregister("teleport"));
            Assert.IsFalse(reg.Unregister("teleport"));

            // 验证内置命令已移除 sysinfo 与 zip，保留 help / clear / level / stacklevel / gc
            string builtInHelp = MLogCommandRegistry.Default.FormatHelpText();
            StringAssert.Contains("help", builtInHelp);
            StringAssert.Contains("level", builtInHelp);
            StringAssert.Contains("gc", builtInHelp);
            StringAssert.DoesNotContain("sysinfo", builtInHelp);
            StringAssert.DoesNotContain("zip", builtInHelp);
        }

        [Test]
        public void CommandEntry_MarksIsCommand_CountsSeparately_AndBypassesMinLevel()
        {
            using (LogHub hub = new LogHub())
            {
                CapturingSink cap = new CapturingSink();
                RingBufferSink ring = new RingBufferSink(maxEntries: 64, arenaBytes: 64 * 1024);
                hub.MinLevel = LogLevel.Error; // 即使 MinLevel 很高，命令输出也必须可见
                hub.AddSink(cap);
                hub.AddSink(ring);

                hub.WriteFormatted(LogLevel.Info, "filtered info", in LogArgPack.Empty);

                LogHub.CommandExecutionDepth++;
                try
                {
                    hub.WriteFormatted(LogLevel.Info, "> help", in LogArgPack.Empty);
                    hub.WriteFormatted(LogLevel.Error, "cmd error stays error", in LogArgPack.Empty);
                }
                finally
                {
                    LogHub.CommandExecutionDepth--;
                }

                Assert.AreEqual(2, cap.Lines.Count);
                StringAssert.Contains("[CMD] > help", cap.Lines[0]);
                StringAssert.Contains("[ERROR] cmd error stays error", cap.Lines[1]);

                LogLevelCounts counts = ring.GetLevelCounts();
                Assert.AreEqual(0, counts.Info);
                Assert.AreEqual(1, counts.Command);
                Assert.AreEqual(1, counts.Error);
                Assert.AreEqual(2, counts.Total);

                List<RingEntryView> views = new List<RingEntryView>();
                ring.CopySnapshotHeaders(views, out _);
                Assert.IsTrue(views[0].IsCommand);
                Assert.IsFalse(views[1].IsCommand);
            }
        }
    }
}
