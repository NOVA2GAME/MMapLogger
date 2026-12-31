using System;
using System.Diagnostics;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Threading;

namespace Nova.MLog
{
    /// <summary>
    /// 单文件双槽 Ping-Pong MMap 崩溃安全落盘 Sink：
    /// - 写路径仅在极短锁内执行一次 MemoryCopy + 原子更新 WriteOffset，不阻塞磁盘 I/O；
    /// - 后台刷盘线程切换槽位后直接从非活跃槽零拷贝追加至明文 UTF-8 .log（FileShare.ReadWrite），支持滚动切分；
    /// - 支持 Windows 命名 Mutex 双开隔离、启动独占探测自愈与历史自动清理。
    /// </summary>
    internal sealed unsafe class MMapFileSink : ILogSink
    {
        // 严格锁序规范：始终先获取 _flushLock 再获取 _writeLock，杜绝死锁
        private readonly object _flushLock = new object();
        private readonly object _writeLock = new object();
        private readonly AutoResetEvent _flushSignal = new AutoResetEvent(false);

        private readonly string _logDirectory;
        private readonly string _sessionPrefix;
        private readonly string _mmapPath;
        private readonly IInstanceSlot _instanceSlot;
        private readonly int _slotCapacity;

        private FileStream _mmapFileStream;
        private MemoryMappedFile _mmf;
        private MemoryMappedViewAccessor _accessor;
        private byte* _basePtr;
        private bool _pointerAcquired;

        private int _activeSlot;
        private readonly int[] _slotWriteOffsets = new int[2];
        private readonly long[] _slotSeqs = new long[2];
        private long _nextSeq = 1L;

        private FileStream _logStream;
        private string _currentLogPath = string.Empty;
        private string _currentLogFileName = string.Empty;
        private long _currentLogBytes;
        private int _partIndex;

        private volatile int _flushIntervalMs;
        private volatile int _flushThresholdBytes;
        private long _maxLogFileBytes;

        private Thread _flushThread;
        private volatile bool _stopRequested;
        private volatile bool _disposed;

        public string LogDirectory => _logDirectory;
        public string MMapFilePath => _mmapPath;
        public string CurrentLogFilePath => _currentLogPath;
        public int InstanceSlotIndex => _instanceSlot != null ? _instanceSlot.SlotIndex : 0;
        public int SlotCapacity => _slotCapacity;
        public MMapRecoverySummary LastRecoverySummary { get; private set; }
        public int LastRetentionDeletedCount { get; private set; }

        /// <summary>
        /// 尝试创建 <see cref="MMapFileSink"/>；若目标平台不支持或创建 MMap 异常则自动降级为 <see cref="FileStreamFallbackSink"/>。
        /// </summary>
        public static ILogSink CreateOrFallback(
            string logDirectory,
            MLogConfig config,
            ILogPlatform platform,
            string appKey,
            out Func<string> currentLogPathProvider,
            out Action<MLogConfig> dynamicConfigHandler,
            out bool fellBackToFileStream)
        {
            MLogConfig cfg = (config ?? new MLogConfig()).CloneAndClamp();
            ILogPlatform resolvedPlatform = platform ?? new DefaultLogPlatform();
            Directory.CreateDirectory(logDirectory);

            IInstanceSlot slot = resolvedPlatform.AcquireInstanceSlot(appKey);
            int pid = GetCurrentProcessIdSafe();
            string sessionPrefix = BuildUniqueSessionPrefix(logDirectory, slot.SlotIndex, pid);

            try
            {
                MMapFileSink mmapSink = new MMapFileSink(logDirectory, cfg, slot, sessionPrefix, pid);
                currentLogPathProvider = () => mmapSink.CurrentLogFilePath;
                dynamicConfigHandler = mmapSink.ApplyDynamicConfig;
                fellBackToFileStream = false;
                return mmapSink;
            }
            catch
            {
                // MMap 初始化失败时无缝降级，保留已申请的多开槽位交由降级 Sink 托管
                try
                {
                    FileStreamFallbackSink fallback = new FileStreamFallbackSink(logDirectory, cfg, slot, sessionPrefix);
                    currentLogPathProvider = () => fallback.CurrentLogFilePath;
                    dynamicConfigHandler = fallback.ApplyDynamicConfig;
                    fellBackToFileStream = true;
                    return fallback;
                }
                catch
                {
                    try { slot?.Dispose(); } catch { }
                    throw;
                }
            }
        }

        internal MMapFileSink(
            string logDirectory,
            MLogConfig config,
            IInstanceSlot instanceSlot,
            string sessionPrefix,
            int processId)
        {
            _logDirectory = logDirectory;
            _instanceSlot = instanceSlot;
            _sessionPrefix = sessionPrefix;

            MLogConfig cfg = (config ?? new MLogConfig()).CloneAndClamp();
            int totalBytes = cfg.MMapBufferSizeBytes;
            _slotCapacity = MMapHeaderLayout.ComputeSlotCapacity(totalBytes);
            if (_slotCapacity < 1024)
            {
                throw new InvalidOperationException("MMap slot capacity is too small.");
            }

            _flushIntervalMs = cfg.FlushIntervalMs;
            _flushThresholdBytes = Math.Max(1024, (int)(_slotCapacity * cfg.FlushThresholdRatio));
            Interlocked.Exchange(ref _maxLogFileBytes, cfg.MaxLogFileBytes);

            Directory.CreateDirectory(_logDirectory);
            _mmapPath = Path.Combine(_logDirectory, _sessionPrefix + ".mmap");

            try
            {
                // 先以 FileShare.None 独占创建并映射当前会话的 .mmap，再执行自愈与清理（天然保护自身）
                _mmapFileStream = new FileStream(
                    _mmapPath,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None);
                _mmapFileStream.SetLength(totalBytes);

                _mmf = MemoryMappedFile.CreateFromFile(
                    _mmapFileStream,
                    null,
                    totalBytes,
                    MemoryMappedFileAccess.ReadWrite,
                    HandleInheritability.None,
                    leaveOpen: false);

                _accessor = _mmf.CreateViewAccessor(0, totalBytes, MemoryMappedFileAccess.ReadWrite);
                byte* rawPtr = null;
                _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref rawPtr);
                _pointerAcquired = true;
                _basePtr = rawPtr + _accessor.PointerOffset;

                OpenNextLogPartLocked();

                _activeSlot = 0;
                _slotWriteOffsets[0] = 0;
                _slotWriteOffsets[1] = 0;
                _slotSeqs[0] = 1L;
                _slotSeqs[1] = 0L;
                _nextSeq = 2L;

                MMapHeaderLayout.InitializeHeader(
                    _basePtr,
                    _slotCapacity,
                    InstanceSlotIndex,
                    processId,
                    DateTime.UtcNow.Ticks,
                    _currentLogFileName);

                // 先自愈历史崩盘残留，再按 Retention 三上限清理旧日志
                LastRecoverySummary = MMapCrashRecovery.RecoverOrphanedFiles(_logDirectory, _mmapPath);
                LastRetentionDeletedCount = LogRetentionCleaner.CleanOldLogs(
                    _logDirectory,
                    _currentLogPath,
                    cfg.MaxRetentionDays,
                    cfg.MaxRetentionFileCount,
                    cfg.MaxRetentionTotalBytes);

                _flushThread = new Thread(FlushWorkerLoop)
                {
                    IsBackground = true,
                    Name = "Nova.MLog.MMapFlush",
                };
                _flushThread.Start();
            }
            catch
            {
                // 构造失败时不释放外部传入的 _instanceSlot，以便 CreateOrFallback 降级路径复用该槽位
                CleanupResources(deleteMMapFile: true, markClean: false, disposeInstanceSlot: false);
                throw;
            }
        }

        public void ApplyDynamicConfig(MLogConfig config)
        {
            if (config == null || _disposed) return;
            MLogConfig clamped = config.CloneAndClamp();
            _flushIntervalMs = clamped.FlushIntervalMs;
            _flushThresholdBytes = Math.Max(1024, (int)(_slotCapacity * clamped.FlushThresholdRatio));
            Interlocked.Exchange(ref _maxLogFileBytes, clamped.MaxLogFileBytes);
        }

        public void Write(in LogRecord record)
        {
            if (_disposed || record.LineUtf8Ptr == null || record.LineUtf8Length <= 0)
            {
                return;
            }

            int len = record.LineUtf8Length;

            // 极端场景：单条日志（如巨型堆栈/JSON）超过单槽容量，先排空双槽再直写 .log 保持顺序
            if (len > _slotCapacity)
            {
                WriteOversizedDirectly(record.LineUtf8Ptr, len);
                return;
            }

            bool signalFlush = false;

            while (true)
            {
                bool needSyncDrain = false;

                lock (_writeLock)
                {
                    if (_disposed || _basePtr == null)
                    {
                        return;
                    }

                    int active = _activeSlot;
                    int offset = _slotWriteOffsets[active];

                    if (offset + len <= _slotCapacity)
                    {
                        byte* dst = _basePtr + MMapHeaderLayout.GetSlotPayloadOffset(active, _slotCapacity) + offset;
                        Buffer.MemoryCopy(record.LineUtf8Ptr, dst, _slotCapacity - offset, len);

                        int newOffset = offset + len;
                        _slotWriteOffsets[active] = newOffset;
                        MMapHeaderLayout.WriteSlotOffset(_basePtr, active, newOffset);

                        if (newOffset >= _flushThresholdBytes || record.Level >= LogLevel.Error)
                        {
                            signalFlush = true;
                        }

                        break;
                    }

                    // 当前槽空间不足：若另一槽空闲则立即切换零阻塞续写；否则跳出锁同步排空
                    int other = 1 - active;
                    if (_slotWriteOffsets[other] == 0)
                    {
                        _activeSlot = other;
                        long seq = _nextSeq++;
                        _slotSeqs[other] = seq;
                        MMapHeaderLayout.WriteSlotSeq(_basePtr, other, seq);
                        MMapHeaderLayout.WriteActiveSlot(_basePtr, other);

                        byte* dst = _basePtr + MMapHeaderLayout.GetSlotPayloadOffset(other, _slotCapacity);
                        Buffer.MemoryCopy(record.LineUtf8Ptr, dst, _slotCapacity, len);
                        _slotWriteOffsets[other] = len;
                        MMapHeaderLayout.WriteSlotOffset(_basePtr, other, len);

                        signalFlush = true;
                        break;
                    }

                    needSyncDrain = true;
                }

                if (needSyncDrain)
                {
                    if (!FlushInternal(flushAllSlots: false, flushToDisk: false))
                    {
                        // 磁盘已满或底层不可写时优雅中止本次重试，防止前台死循环阻塞
                        return;
                    }
                }
            }

            if (signalFlush)
            {
                try { _flushSignal.Set(); } catch { }
            }
        }

        public void Flush()
        {
            if (_disposed) return;
            FlushInternal(flushAllSlots: true, flushToDisk: true);
        }

        /// <summary>
        /// 仅用于单元测试模拟进程突然强杀崩盘：直接断开句柄但不刷盘、不标记 CleanShutdown、不删除 .mmap 文件。
        /// </summary>
        internal void SimulateUngracefulCrashForTest()
        {
            if (_disposed) return;
            _disposed = true;
            _stopRequested = true;

            try { _flushSignal.Set(); } catch { }
            try
            {
                if (_flushThread != null && _flushThread.IsAlive && Thread.CurrentThread != _flushThread)
                {
                    _flushThread.Join(2000);
                }
            }
            catch
            {
            }

            // 注意：故意不刷 MMap 槽位、不删 .mmap 文件，保留脏缓冲供下一次启动自愈验证
            CleanupResources(deleteMMapFile: false, markClean: false);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _stopRequested = true;

            try { _flushSignal.Set(); } catch { }
            try
            {
                if (_flushThread != null && _flushThread.IsAlive && Thread.CurrentThread != _flushThread)
                {
                    _flushThread.Join(3000);
                }
            }
            catch
            {
            }

            // 停止新写入并最终排空双槽
            FlushInternal(flushAllSlots: true, flushToDisk: true);

            lock (_writeLock)
            {
                _disposed = true;
            }

            // 再次排空防止 _disposed 置位前极短窗口到达的末条日志
            FlushInternal(flushAllSlots: true, flushToDisk: true, allowWhenDisposed: true);

            CleanupResources(deleteMMapFile: true, markClean: true);
        }

        private void FlushWorkerLoop()
        {
            while (!_stopRequested)
            {
                try
                {
                    _flushSignal.WaitOne(_flushIntervalMs);
                }
                catch
                {
                }

                if (_stopRequested)
                {
                    break;
                }

                try
                {
                    FlushInternal(flushAllSlots: false, flushToDisk: false);
                }
                catch
                {
                }
            }
        }

        private bool FlushInternal(bool flushAllSlots, bool flushToDisk, bool allowWhenDisposed = false)
        {
            lock (_flushLock)
            {
                if ((!allowWhenDisposed && _disposed) || _basePtr == null || _logStream == null)
                {
                    return false;
                }

                const int maxPasses = 2;
                for (int pass = 0; pass < maxPasses; pass++)
                {
                    int slotToFlush = -1;
                    int bytesToFlush = 0;

                    lock (_writeLock)
                    {
                        if (!allowWhenDisposed && _disposed)
                        {
                            return false;
                        }

                        int active = _activeSlot;
                        int inactive = 1 - active;

                        if (_slotWriteOffsets[inactive] > 0)
                        {
                            // 先刷已切下的旧槽（严格按时间先后）
                            slotToFlush = inactive;
                            bytesToFlush = _slotWriteOffsets[inactive];
                        }
                        else if (_slotWriteOffsets[active] > 0)
                        {
                            // 非活跃槽已空：切换活跃槽到 inactive，然后锁外刷旧 active
                            _activeSlot = inactive;
                            long seq = _nextSeq++;
                            _slotSeqs[inactive] = seq;
                            MMapHeaderLayout.WriteSlotSeq(_basePtr, inactive, seq);
                            MMapHeaderLayout.WriteActiveSlot(_basePtr, inactive);

                            slotToFlush = active;
                            bytesToFlush = _slotWriteOffsets[active];
                        }
                    }

                    if (slotToFlush < 0 || bytesToFlush <= 0)
                    {
                        break;
                    }

                    // 锁外直接从非活跃槽映射内存零拷贝写入 .log
                    if (!WriteSlotToLogStreamLocked(slotToFlush, bytesToFlush, flushToDisk))
                    {
                        return false;
                    }

                    // 刷盘成功后原子清零该槽偏移
                    lock (_writeLock)
                    {
                        _slotWriteOffsets[slotToFlush] = 0;
                        if (_basePtr != null)
                        {
                            MMapHeaderLayout.WriteSlotOffset(_basePtr, slotToFlush, 0);
                        }
                    }

                    if (!flushAllSlots)
                    {
                        // 检查另一槽是否已有数据需要顺带排空；常规单轮只刷一次（若旧 inactive 刚刷完而 active 已过半，继续第二轮）
                        bool activeNeedsFlush;
                        lock (_writeLock)
                        {
                            activeNeedsFlush = _slotWriteOffsets[_activeSlot] >= _flushThresholdBytes;
                        }

                        if (!activeNeedsFlush)
                        {
                            break;
                        }
                    }
                }

                if (flushToDisk && _logStream != null)
                {
                    try { _logStream.Flush(true); } catch { }
                }

                return true;
            }
        }

        private void WriteOversizedDirectly(byte* ptr, int length)
        {
            lock (_flushLock)
            {
                if (_disposed || _logStream == null) return;

                // 先把 MMap 中先到的日志刷盘，保持时间顺序严格单调
                FlushInternal(flushAllSlots: true, flushToDisk: false);

                try
                {
                    WriteUnmanagedToLogStreamLocked(ptr, length);
                    _logStream.Flush(false);
                    RollLogFileIfNeededLocked();
                }
                catch
                {
                }
            }
        }

        private bool WriteSlotToLogStreamLocked(int slotIndex, int byteCount, bool flushToDisk)
        {
            if (_logStream == null || _basePtr == null || byteCount <= 0)
            {
                return false;
            }

            try
            {
                byte* src = _basePtr + MMapHeaderLayout.GetSlotPayloadOffset(slotIndex, _slotCapacity);
                WriteUnmanagedToLogStreamLocked(src, byteCount);
                _logStream.Flush(flushToDisk);
                RollLogFileIfNeededLocked();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void WriteUnmanagedToLogStreamLocked(byte* src, int byteCount)
        {
            // 分块写出至 FileStream（.NET Framework 4.x 与 .NET Standard 2.1 公共 Write(byte[], int, int)）
            const int chunkSize = 16 * 1024;
            byte[] ioBuf = _ioChunkBuffer ?? (_ioChunkBuffer = new byte[chunkSize]);

            int offset = 0;
            while (offset < byteCount)
            {
                int count = Math.Min(chunkSize, byteCount - offset);
                fixed (byte* pDst = ioBuf)
                {
                    Buffer.MemoryCopy(src + offset, pDst, chunkSize, count);
                }

                _logStream.Write(ioBuf, 0, count);
                _currentLogBytes += count;
                offset += count;
            }
        }

        private byte[] _ioChunkBuffer;

        private void RollLogFileIfNeededLocked()
        {
            long maxBytes = Interlocked.Read(ref _maxLogFileBytes);
            if (_currentLogBytes < maxBytes)
            {
                return;
            }

            OpenNextLogPartLocked();

            if (_basePtr != null)
            {
                lock (_writeLock)
                {
                    if (_basePtr != null)
                    {
                        MMapHeaderLayout.WriteTargetLogName(_basePtr, _currentLogFileName);
                    }
                }
            }
        }

        private void OpenNextLogPartLocked()
        {
            CloseLogStreamLocked();
            _partIndex++;
            _currentLogFileName = _sessionPrefix + "_" + _partIndex.ToString("D3") + ".log";
            _currentLogPath = Path.Combine(_logDirectory, _currentLogFileName);

            _logStream = new FileStream(
                _currentLogPath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite,
                16 * 1024);
            _currentLogBytes = _logStream.Length;
        }

        private void CloseLogStreamLocked()
        {
            if (_logStream != null)
            {
                try { _logStream.Flush(true); } catch { }
                try { _logStream.Dispose(); } catch { }
                _logStream = null;
            }
        }

        private void CleanupResources(bool deleteMMapFile, bool markClean, bool disposeInstanceSlot = true)
        {
            lock (_flushLock)
            {
                CloseLogStreamLocked();

                lock (_writeLock)
                {
                    if (markClean && _basePtr != null)
                    {
                        try { MMapHeaderLayout.SetCleanShutdownFlag(_basePtr); } catch { }
                    }

                    if (_pointerAcquired && _accessor != null)
                    {
                        try { _accessor.SafeMemoryMappedViewHandle.ReleasePointer(); } catch { }
                        _pointerAcquired = false;
                    }

                    _basePtr = null;

                    if (_accessor != null)
                    {
                        try { _accessor.Flush(); } catch { }
                        try { _accessor.Dispose(); } catch { }
                        _accessor = null;
                    }

                    if (_mmf != null)
                    {
                        try { _mmf.Dispose(); } catch { }
                        _mmf = null;
                    }

                    if (_mmapFileStream != null)
                    {
                        try { _mmapFileStream.Dispose(); } catch { }
                        _mmapFileStream = null;
                    }
                }
            }

            if (deleteMMapFile && !string.IsNullOrEmpty(_mmapPath))
            {
                try
                {
                    if (File.Exists(_mmapPath))
                    {
                        File.Delete(_mmapPath);
                    }
                }
                catch
                {
                }
            }

            try { _flushSignal.Dispose(); } catch { }
            if (disposeInstanceSlot)
            {
                try { _instanceSlot?.Dispose(); } catch { }
            }
        }

        internal static string BuildUniqueSessionPrefix(string logDirectory, int slotIndex, int pid)
        {
            string basePrefix = DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_Inst" + slotIndex + "_PID" + pid;
            string candidate = basePrefix;
            int suffix = 1;
            while (File.Exists(Path.Combine(logDirectory, candidate + ".mmap")) ||
                   File.Exists(Path.Combine(logDirectory, candidate + "_001.log")))
            {
                candidate = basePrefix + "_" + suffix;
                suffix++;
            }

            return candidate;
        }

        internal static int GetCurrentProcessIdSafe()
        {
            try
            {
                using (Process p = Process.GetCurrentProcess())
                {
                    return p.Id;
                }
            }
            catch
            {
                return 0;
            }
        }
    }
}
