using System;

namespace Nova.MLog
{
    /// <summary>
    /// Nova MMapLogger 运行配置。支持在自动启动前通过 <see cref="Log.ApplyConfig"/> 前置定制，
    /// 也支持在运行期随时调用 <see cref="Log.ApplyConfig"/> 热更新动态参数。
    /// </summary>
    [Serializable]
    public sealed class MLogConfig
    {
        public const int MinMMapBufferBytes = 64 * 1024;
        public const int MaxMMapBufferBytes = 4 * 1024 * 1024;
        public const int DefaultMMapBufferBytes = 256 * 1024;

        public const int MinFlushIntervalMs = 100;
        public const int MaxFlushIntervalMs = 60000;
        public const int DefaultFlushIntervalMs = 2000;

        public const long MinLogFileBytes = 64L * 1024;
        public const long MaxAllowedLogFileBytes = 1024L * 1024 * 1024;
        public const long DefaultMaxLogFileBytes = 10L * 1024 * 1024;

        public const int MinRingEntries = 64;
        public const int MaxRingEntries = 100000;
        public const int DefaultRingEntries = 16384;

        public const int MinRingArenaBytes = 64 * 1024;
        public const int MaxRingArenaBytes = 64 * 1024 * 1024;
        public const int DefaultRingArenaBytes = 8 * 1024 * 1024;

        public const int MinErrorRingEntries = 0;
        public const int MaxErrorRingEntries = 4096;
        public const int DefaultErrorRingEntries = 512;

        public const int DefaultErrorRingArenaBytes = 512 * 1024;

        /// <summary>
        /// 全局最小输出日志级别。
        /// </summary>
        public LogLevel MinLevel =
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            LogLevel.Debug;
#else
            LogLevel.Info;
#endif

        /// <summary>
        /// 自动采集调用堆栈的最小日志级别（默认 <see cref="LogLevel.Error"/>，即 Error / Fatal 自动附带堆栈，
        /// Trace / Debug / Info / Warning 保持零 GC；设为 <see cref="LogLevel.Off"/> 可完全关闭自动堆栈）。
        /// </summary>
        public LogLevel StackTraceMinLevel = LogLevel.Error;

        /// <summary>
        /// 单文件双槽 MMap 缓冲总大小（字节），默认 256 KB（仅 Player 落盘生效）。
        /// </summary>
        public int MMapBufferSizeBytes = DefaultMMapBufferBytes;

        /// <summary>
        /// 后台定时刷盘周期（毫秒），默认 2000 ms。
        /// </summary>
        public int FlushIntervalMs = DefaultFlushIntervalMs;

        /// <summary>
        /// 单槽占用达到该比例时主动触发后台异步刷盘，默认 0.5。
        /// </summary>
        public float FlushThresholdRatio = 0.5f;

        /// <summary>
        /// 单个 .log 归档文件滚动切分上限（字节），默认 10 MB。
        /// </summary>
        public long MaxLogFileBytes = DefaultMaxLogFileBytes;

        /// <summary>
        /// 历史 .log 文件保留天数（0 表示不按天数限制），默认 7 天。
        /// </summary>
        public int MaxRetentionDays = 7;

        /// <summary>
        /// 历史 .log 文件最大保留个数，默认 50。
        /// </summary>
        public int MaxRetentionFileCount = 50;

        /// <summary>
        /// 历史 .log 文件总占用磁盘空间上限（字节），默认 200 MB。
        /// </summary>
        public long MaxRetentionTotalBytes = 200L * 1024 * 1024;

        /// <summary>
        /// 是否启用零 GC 内存环形缓冲（供内置运行时控制台或自定义 UI 读取）。
        /// </summary>
        public bool EnableRingBufferSink = true;

        /// <summary>
        /// 内存环形缓冲最大保留条目数，默认 16384。
        /// </summary>
        public int RingBufferMaxEntries = DefaultRingEntries;

        /// <summary>
        /// 内存环形缓冲 UTF-8 字节池固定大小（字节），默认 8 MB。
        /// </summary>
        public int RingBufferArenaBytes = DefaultRingArenaBytes;

        /// <summary>
        /// 独立 Error / Fatal 保护环容量（默认 512 条，设为 0 关闭），确保高频 Info 刷屏不会冲掉早期报错。
        /// </summary>
        public int ErrorRingMaxEntries = DefaultErrorRingEntries;

        /// <summary>
        /// 独立 Error / Fatal 保护环字节池大小（默认 512 KB）。
        /// </summary>
        public int ErrorRingArenaBytes = DefaultErrorRingArenaBytes;

        /// <summary>
        /// 是否启用内置深色运行时控制台（默认仅 Development / Editor 下开启折叠胶囊）。
        /// </summary>
        public bool EnableConsoleOverlay =
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            true;
#else
            false;
#endif

        /// <summary>
        /// 是否启用全平台角落暗门呼出（屏幕右上角 100x100 像素区域 2 秒内连续点击 5 次），
        /// 便于 Release 正式包平时隐藏胶囊、现场出事故时紧急唤醒控制台。
        /// </summary>
        public bool EnableBackdoorGesture = true;

        public MLogConfig Clone()
        {
            return new MLogConfig
            {
                MinLevel = MinLevel,
                StackTraceMinLevel = StackTraceMinLevel,
                MMapBufferSizeBytes = MMapBufferSizeBytes,
                FlushIntervalMs = FlushIntervalMs,
                FlushThresholdRatio = FlushThresholdRatio,
                MaxLogFileBytes = MaxLogFileBytes,
                MaxRetentionDays = MaxRetentionDays,
                MaxRetentionFileCount = MaxRetentionFileCount,
                MaxRetentionTotalBytes = MaxRetentionTotalBytes,
                EnableRingBufferSink = EnableRingBufferSink,
                RingBufferMaxEntries = RingBufferMaxEntries,
                RingBufferArenaBytes = RingBufferArenaBytes,
                ErrorRingMaxEntries = ErrorRingMaxEntries,
                ErrorRingArenaBytes = ErrorRingArenaBytes,
                EnableConsoleOverlay = EnableConsoleOverlay,
                EnableBackdoorGesture = EnableBackdoorGesture,
            };
        }

        internal MLogConfig CloneAndClamp()
        {
            MLogConfig copy = Clone();
            copy.ClampInPlace();
            return copy;
        }

        internal void ClampInPlace()
        {
            if (MinLevel > LogLevel.Off)
            {
                MinLevel = LogLevel.Off;
            }

            if (StackTraceMinLevel > LogLevel.Off)
            {
                StackTraceMinLevel = LogLevel.Off;
            }

            if (MMapBufferSizeBytes < MinMMapBufferBytes) MMapBufferSizeBytes = MinMMapBufferBytes;
            if (MMapBufferSizeBytes > MaxMMapBufferBytes) MMapBufferSizeBytes = MaxMMapBufferBytes;
            // 对齐至 4 KB 页边界
            MMapBufferSizeBytes = (MMapBufferSizeBytes + 4095) & ~4095;

            if (FlushIntervalMs < MinFlushIntervalMs) FlushIntervalMs = MinFlushIntervalMs;
            if (FlushIntervalMs > MaxFlushIntervalMs) FlushIntervalMs = MaxFlushIntervalMs;

            if (float.IsNaN(FlushThresholdRatio) || float.IsInfinity(FlushThresholdRatio))
            {
                FlushThresholdRatio = 0.5f;
            }
            else if (FlushThresholdRatio < 0.1f)
            {
                FlushThresholdRatio = 0.1f;
            }
            else if (FlushThresholdRatio > 0.95f)
            {
                FlushThresholdRatio = 0.95f;
            }

            if (MaxLogFileBytes < MinLogFileBytes) MaxLogFileBytes = MinLogFileBytes;
            if (MaxLogFileBytes > MaxAllowedLogFileBytes) MaxLogFileBytes = MaxAllowedLogFileBytes;

            if (MaxRetentionDays < 0) MaxRetentionDays = 0;
            if (MaxRetentionDays > 3650) MaxRetentionDays = 3650;

            if (MaxRetentionFileCount < 1) MaxRetentionFileCount = 1;
            if (MaxRetentionFileCount > 10000) MaxRetentionFileCount = 10000;

            if (MaxRetentionTotalBytes < 1024L * 1024) MaxRetentionTotalBytes = 1024L * 1024;
            if (MaxRetentionTotalBytes > 100L * 1024 * 1024 * 1024) MaxRetentionTotalBytes = 100L * 1024 * 1024 * 1024;

            if (RingBufferMaxEntries < MinRingEntries) RingBufferMaxEntries = MinRingEntries;
            if (RingBufferMaxEntries > MaxRingEntries) RingBufferMaxEntries = MaxRingEntries;

            if (RingBufferArenaBytes < MinRingArenaBytes) RingBufferArenaBytes = MinRingArenaBytes;
            if (RingBufferArenaBytes > MaxRingArenaBytes) RingBufferArenaBytes = MaxRingArenaBytes;

            if (ErrorRingMaxEntries < MinErrorRingEntries) ErrorRingMaxEntries = MinErrorRingEntries;
            if (ErrorRingMaxEntries > MaxErrorRingEntries) ErrorRingMaxEntries = MaxErrorRingEntries;

            if (ErrorRingArenaBytes < MinRingArenaBytes) ErrorRingArenaBytes = MinRingArenaBytes;
            if (ErrorRingArenaBytes > 16 * 1024 * 1024) ErrorRingArenaBytes = 16 * 1024 * 1024;
        }
    }
}
