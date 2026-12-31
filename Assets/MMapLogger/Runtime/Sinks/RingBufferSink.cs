using System;
using System.Collections.Generic;
using System.Text;

namespace Nova.MLog
{
    /// <summary>
    /// 各日志级别在环形缓冲中的条目计数快照。
    /// </summary>
    public readonly struct LogLevelCounts
    {
        public readonly int Trace;
        public readonly int Debug;
        public readonly int Info;
        public readonly int Warning;
        public readonly int Error;
        public readonly int Fatal;
        public readonly int Command;

        public int Total => Trace + Debug + Info + Warning + Error + Fatal + Command;

        public LogLevelCounts(int trace, int debug, int info, int warning, int error, int fatal, int command = 0)
        {
            Trace = trace;
            Debug = debug;
            Info = info;
            Warning = warning;
            Error = error;
            Fatal = fatal;
            Command = command;
        }
    }

    /// <summary>
    /// 供可视化 UI 列表筛选与虚拟滚动消费的轻量只读条目头（不含解码后的大字符串）。
    /// </summary>
    public readonly struct RingEntryView
    {
        public readonly long SequenceId;
        public readonly long TimestampUtcTicks;
        public readonly int FrameCount;
        public readonly int ThreadId;
        public readonly LogLevel Level;
        public readonly bool IsCommand;
        public readonly ulong CollapseHash64;
        public readonly bool HasStackTrace;

        public RingEntryView(
            long sequenceId,
            long timestampUtcTicks,
            int frameCount,
            int threadId,
            LogLevel level,
            ulong collapseHash64,
            bool hasStackTrace,
            bool isCommand = false)
        {
            SequenceId = sequenceId;
            TimestampUtcTicks = timestampUtcTicks;
            FrameCount = frameCount;
            ThreadId = threadId;
            Level = level;
            IsCommand = isCommand;
            CollapseHash64 = collapseHash64;
            HasStackTrace = hasStackTrace;
        }
    }

    /// <summary>
    /// 固定容量零 GC 内存环形缓冲（Byte Arena + Struct Meta Ring），内置独立的 Error / Fatal 保护副环：
    /// - 写入路径直接拷贝 UTF-8 字节，不产生字符串分配；仅在 UI 渲染可见行时按需解码；
    /// - 当高频 Info / Debug 日志冲掉主环早期条目时，保护副环中的 Error / Fatal 依然完整留存且按序列号保序合并。
    /// </summary>
    public sealed unsafe class RingBufferSink : ILogSink
    {
        private struct EntryMeta
        {
            public long SequenceId;
            public long TimestampUtcTicks;
            public int FrameCount;
            public int ThreadId;
            public LogLevel Level;
            public bool IsCommand;
            public ulong CollapseHash64;
            public int MsgOffset;
            public int MsgLength;
            public int StackOffset;
            public int StackLength;
            public int ArenaBytesConsumed;
        }

        private sealed class ByteArenaRing
        {
            private readonly EntryMeta[] _metas;
            private readonly byte[] _arena;
            private readonly int _maxEntryBytes;

            private int _headSlot;
            private int _count;
            private int _arenaTail;
            private int _arenaUsed;

            public int Capacity => _metas.Length;
            public int ArenaCapacity => _arena.Length;
            public int Count => _count;

            public int TraceCount { get; private set; }
            public int DebugCount { get; private set; }
            public int InfoCount { get; private set; }
            public int WarningCount { get; private set; }
            public int ErrorCount { get; private set; }
            public int FatalCount { get; private set; }
            public int CommandCount { get; private set; }

            public ByteArenaRing(int maxEntries, int arenaBytes)
            {
                _metas = new EntryMeta[maxEntries];
                _arena = new byte[arenaBytes];
                _maxEntryBytes = arenaBytes / 2;
            }

            public long FirstSequenceId => _count > 0 ? _metas[_headSlot].SequenceId : long.MaxValue;

            public void Append(
                long sequenceId,
                in LogRecord record,
                byte* msgPtr,
                int msgLen,
                byte* stackPtr,
                int stackLen)
            {
                if (msgLen + stackLen > _maxEntryBytes)
                {
                    if (msgLen >= _maxEntryBytes)
                    {
                        msgLen = TrimUtf8Boundary(msgPtr, _maxEntryBytes);
                        stackLen = 0;
                    }
                    else
                    {
                        stackLen = TrimUtf8Boundary(stackPtr, _maxEntryBytes - msgLen);
                    }
                }

                int payloadBytes = msgLen + stackLen;

                if (_count == _metas.Length)
                {
                    EvictOldest();
                }

                int writeStart;
                int consumed;

                if (_count == 0)
                {
                    _arenaTail = 0;
                    _arenaUsed = 0;
                    writeStart = 0;
                    consumed = payloadBytes;
                }
                else if (_arenaTail + payloadBytes <= _arena.Length)
                {
                    writeStart = _arenaTail;
                    consumed = payloadBytes;
                }
                else
                {
                    int tailPad = _arena.Length - _arenaTail;
                    writeStart = 0;
                    consumed = tailPad + payloadBytes;
                }

                while (_count > 0 && _arenaUsed + consumed > _arena.Length)
                {
                    EvictOldest();
                }

                if (_count == 0)
                {
                    _arenaTail = 0;
                    _arenaUsed = 0;
                    writeStart = 0;
                    consumed = payloadBytes;
                }

                if (payloadBytes > 0)
                {
                    fixed (byte* pArena = _arena)
                    {
                        if (msgLen > 0)
                        {
                            Buffer.MemoryCopy(msgPtr, pArena + writeStart, msgLen, msgLen);
                        }

                        if (stackLen > 0)
                        {
                            Buffer.MemoryCopy(stackPtr, pArena + writeStart + msgLen, stackLen, stackLen);
                        }
                    }
                }

                int slot = (_headSlot + _count) % _metas.Length;
                _metas[slot] = new EntryMeta
                {
                    SequenceId = sequenceId,
                    TimestampUtcTicks = record.TimestampUtcTicks,
                    FrameCount = record.FrameCount,
                    ThreadId = record.ThreadId,
                    Level = record.Level,
                    IsCommand = record.IsCommand,
                    CollapseHash64 = record.CollapseHash64,
                    MsgOffset = writeStart,
                    MsgLength = msgLen,
                    StackOffset = writeStart + msgLen,
                    StackLength = stackLen,
                    ArenaBytesConsumed = consumed,
                };

                _count++;
                _arenaTail = (writeStart + payloadBytes) % _arena.Length;
                _arenaUsed += consumed;
                IncrementCount(record.Level, record.IsCommand, 1);
            }

            public void Clear()
            {
                _headSlot = 0;
                _count = 0;
                _arenaTail = 0;
                _arenaUsed = 0;
                TraceCount = 0;
                DebugCount = 0;
                InfoCount = 0;
                WarningCount = 0;
                ErrorCount = 0;
                FatalCount = 0;
                CommandCount = 0;
            }

            public void AppendHeadersTo(List<RingEntryView> destination, long maxExclusiveSeq)
            {
                int cap = _metas.Length;
                for (int i = 0; i < _count; i++)
                {
                    ref readonly EntryMeta m = ref _metas[(_headSlot + i) % cap];
                    if (m.SequenceId >= maxExclusiveSeq)
                    {
                        break;
                    }

                    destination.Add(new RingEntryView(
                        m.SequenceId,
                        m.TimestampUtcTicks,
                        m.FrameCount,
                        m.ThreadId,
                        m.Level,
                        m.CollapseHash64,
                        m.StackLength > 0,
                        m.IsCommand));
                }
            }

            public void CountBefore(long maxExclusiveSeq, out int extraErrors, out int extraFatals)
            {
                extraErrors = 0;
                extraFatals = 0;
                int cap = _metas.Length;
                for (int i = 0; i < _count; i++)
                {
                    ref readonly EntryMeta m = ref _metas[(_headSlot + i) % cap];
                    if (m.SequenceId >= maxExclusiveSeq)
                    {
                        break;
                    }

                    if (m.Level == LogLevel.Error) extraErrors++;
                    else if (m.Level == LogLevel.Fatal) extraFatals++;
                }
            }

            public bool TryReadDirectByConsecutiveSeq(long sequenceId, bool includeStack, out string message, out string stackTrace)
            {
                if (_count == 0)
                {
                    message = string.Empty;
                    stackTrace = string.Empty;
                    return false;
                }

                long offset = sequenceId - _metas[_headSlot].SequenceId;
                if (offset < 0 || offset >= _count)
                {
                    message = string.Empty;
                    stackTrace = string.Empty;
                    return false;
                }

                ref readonly EntryMeta m = ref _metas[(_headSlot + (int)offset) % _metas.Length];
                if (m.SequenceId != sequenceId)
                {
                    message = string.Empty;
                    stackTrace = string.Empty;
                    return false;
                }

                message = m.MsgLength > 0 ? Utf8NoBom.GetString(_arena, m.MsgOffset, m.MsgLength) : string.Empty;
                stackTrace = includeStack && m.StackLength > 0
                    ? Utf8NoBom.GetString(_arena, m.StackOffset, m.StackLength)
                    : string.Empty;
                return true;
            }

            public bool TryReadByBinarySearch(long sequenceId, bool includeStack, out string message, out string stackTrace)
            {
                int lo = 0;
                int hi = _count - 1;
                int cap = _metas.Length;

                while (lo <= hi)
                {
                    int mid = lo + ((hi - lo) >> 1);
                    ref readonly EntryMeta m = ref _metas[(_headSlot + mid) % cap];
                    if (m.SequenceId == sequenceId)
                    {
                        message = m.MsgLength > 0 ? Utf8NoBom.GetString(_arena, m.MsgOffset, m.MsgLength) : string.Empty;
                        stackTrace = includeStack && m.StackLength > 0
                            ? Utf8NoBom.GetString(_arena, m.StackOffset, m.StackLength)
                            : string.Empty;
                        return true;
                    }

                    if (m.SequenceId < sequenceId) lo = mid + 1;
                    else hi = mid - 1;
                }

                message = string.Empty;
                stackTrace = string.Empty;
                return false;
            }

            private void EvictOldest()
            {
                ref readonly EntryMeta oldest = ref _metas[_headSlot];
                _arenaUsed -= oldest.ArenaBytesConsumed;
                if (_arenaUsed < 0) _arenaUsed = 0;
                IncrementCount(oldest.Level, oldest.IsCommand, -1);
                _headSlot = (_headSlot + 1) % _metas.Length;
                _count--;
            }

            private void IncrementCount(LogLevel level, bool isCommand, int delta)
            {
                if (isCommand)
                {
                    CommandCount += delta;
                    return;
                }

                switch (level)
                {
                    case LogLevel.Trace:   TraceCount += delta; break;
                    case LogLevel.Debug:   DebugCount += delta; break;
                    case LogLevel.Info:    InfoCount += delta; break;
                    case LogLevel.Warning: WarningCount += delta; break;
                    case LogLevel.Error:   ErrorCount += delta; break;
                    case LogLevel.Fatal:   FatalCount += delta; break;
                }
            }
        }

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, false);

        private readonly object _sync = new object();
        private readonly ByteArenaRing _mainRing;
        private readonly ByteArenaRing _errorRing;

        private long _nextSequenceId = 1;
        private long _revision;
        private bool _disposed;

        internal RingBufferSink(
            int maxEntries = MLogConfig.DefaultRingEntries,
            int arenaBytes = MLogConfig.DefaultRingArenaBytes,
            int errorRingMaxEntries = MLogConfig.DefaultErrorRingEntries,
            int errorRingArenaBytes = MLogConfig.DefaultErrorRingArenaBytes)
        {
            if (maxEntries < MLogConfig.MinRingEntries) maxEntries = MLogConfig.MinRingEntries;
            if (maxEntries > MLogConfig.MaxRingEntries) maxEntries = MLogConfig.MaxRingEntries;
            if (arenaBytes < MLogConfig.MinRingArenaBytes) arenaBytes = MLogConfig.MinRingArenaBytes;
            if (arenaBytes > MLogConfig.MaxRingArenaBytes) arenaBytes = MLogConfig.MaxRingArenaBytes;

            _mainRing = new ByteArenaRing(maxEntries, arenaBytes);

            if (errorRingMaxEntries > 0)
            {
                if (errorRingMaxEntries > MLogConfig.MaxErrorRingEntries) errorRingMaxEntries = MLogConfig.MaxErrorRingEntries;
                if (errorRingArenaBytes < MLogConfig.MinRingArenaBytes) errorRingArenaBytes = MLogConfig.MinRingArenaBytes;
                _errorRing = new ByteArenaRing(errorRingMaxEntries, errorRingArenaBytes);
            }
        }

        public int Capacity => _mainRing.Capacity;
        public int ArenaCapacity => _mainRing.ArenaCapacity;
        public int ProtectedErrorCapacity => _errorRing != null ? _errorRing.Capacity : 0;

        public long Revision
        {
            get
            {
                lock (_sync)
                {
                    return _revision;
                }
            }
        }

        /// <summary>
        /// 当前可见总条目数（含被主环驱逐但仍保存在 Error/Fatal 保护副环中的报错条目）。
        /// </summary>
        public int Count
        {
            get
            {
                lock (_sync)
                {
                    int total = _mainRing.Count;
                    if (_errorRing != null && _errorRing.Count > 0)
                    {
                        _errorRing.CountBefore(_mainRing.FirstSequenceId, out int extraErr, out int extraFatal);
                        total += extraErr + extraFatal;
                    }

                    return total;
                }
            }
        }

        /// <summary>
        /// 判断指定序列号是否仅存在于 Error/Fatal 保护副环中（即其前后普通日志已被主环滚动覆盖）。
        /// </summary>
        public bool IsProtectedErrorOnly(long sequenceId)
        {
            lock (_sync)
            {
                return _errorRing != null && _mainRing.Count > 0 && sequenceId < _mainRing.FirstSequenceId;
            }
        }

        public LogLevelCounts GetLevelCounts()
        {
            lock (_sync)
            {
                int extraErr = 0;
                int extraFatal = 0;
                if (_errorRing != null && _errorRing.Count > 0)
                {
                    _errorRing.CountBefore(_mainRing.FirstSequenceId, out extraErr, out extraFatal);
                }

                return new LogLevelCounts(
                    _mainRing.TraceCount,
                    _mainRing.DebugCount,
                    _mainRing.InfoCount,
                    _mainRing.WarningCount,
                    _mainRing.ErrorCount + extraErr,
                    _mainRing.FatalCount + extraFatal,
                    _mainRing.CommandCount);
            }
        }

        public void Write(in LogRecord record)
        {
            byte* msgPtr = record.MessageUtf8Ptr;
            int msgLen = msgPtr != null && record.MessageUtf8Length > 0 ? record.MessageUtf8Length : 0;
            byte* stackPtr = record.StackTraceUtf8Ptr;
            int stackLen = stackPtr != null && record.StackTraceUtf8Length > 0 ? record.StackTraceUtf8Length : 0;

            lock (_sync)
            {
                if (_disposed)
                {
                    return;
                }

                long seq = _nextSequenceId++;
                _mainRing.Append(seq, in record, msgPtr, msgLen, stackPtr, stackLen);

                if (_errorRing != null && record.Level >= LogLevel.Error)
                {
                    _errorRing.Append(seq, in record, msgPtr, msgLen, stackPtr, stackLen);
                }

                _revision++;
            }
        }

        public void Flush()
        {
            // 纯内存环无需刷盘
        }

        public void Clear()
        {
            lock (_sync)
            {
                _mainRing.Clear();
                _errorRing?.Clear();
                _revision++;
            }
        }

        /// <summary>
        /// 拷贝所有当前有效条目的轻量元数据头（按序列号严格升序合并保护副环 + 主环，零重复、零额外 GC）。
        /// </summary>
        public void CopySnapshotHeaders(List<RingEntryView> destination, out long revision)
        {
            if (destination == null) throw new ArgumentNullException(nameof(destination));

            lock (_sync)
            {
                destination.Clear();
                long firstMainSeq = _mainRing.FirstSequenceId;
                int expected = _mainRing.Count + (_errorRing != null ? _errorRing.Count : 0);
                if (destination.Capacity < expected)
                {
                    destination.Capacity = expected;
                }

                if (_errorRing != null && _errorRing.Count > 0)
                {
                    _errorRing.AppendHeadersTo(destination, firstMainSeq);
                }

                _mainRing.AppendHeadersTo(destination, long.MaxValue);
                revision = _revision;
            }
        }

        /// <summary>
        /// 按序列号精准解码指定条目的正文与堆栈（优先查主环 O(1)，若已被主环驱逐则查保护副环）。
        /// </summary>
        public bool TryReadEntryText(long sequenceId, out string message, out string stackTrace)
        {
            lock (_sync)
            {
                if (_mainRing.TryReadDirectByConsecutiveSeq(sequenceId, includeStack: true, out message, out stackTrace))
                {
                    return true;
                }

                if (_errorRing != null && _errorRing.TryReadByBinarySearch(sequenceId, includeStack: true, out message, out stackTrace))
                {
                    return true;
                }

                message = string.Empty;
                stackTrace = string.Empty;
                return false;
            }
        }

        /// <summary>
        /// 仅解码指定条目的正文（列表行展示与关键词过滤时避免解码冗长堆栈）。
        /// </summary>
        public bool TryReadMessageText(long sequenceId, out string message)
        {
            lock (_sync)
            {
                if (_mainRing.TryReadDirectByConsecutiveSeq(sequenceId, includeStack: false, out message, out _))
                {
                    return true;
                }

                if (_errorRing != null && _errorRing.TryReadByBinarySearch(sequenceId, includeStack: false, out message, out _))
                {
                    return true;
                }

                message = string.Empty;
                return false;
            }
        }

        public void Dispose()
        {
            lock (_sync)
            {
                if (_disposed) return;
                _disposed = true;
                _mainRing.Clear();
                _errorRing?.Clear();
            }
        }

        private static int TrimUtf8Boundary(byte* ptr, int maxBytes)
        {
            if (ptr == null || maxBytes <= 0) return 0;
            int len = maxBytes;
            while (len > 0 && (ptr[len - 1] & 0xC0) == 0x80)
            {
                len--;
            }

            if (len > 0)
            {
                byte lead = ptr[len - 1];
                int expectedWidth = 1;
                if ((lead & 0xE0) == 0xC0) expectedWidth = 2;
                else if ((lead & 0xF0) == 0xE0) expectedWidth = 3;
                else if ((lead & 0xF8) == 0xF0) expectedWidth = 4;

                if (expectedWidth > 1 && (maxBytes - (len - 1)) < expectedWidth)
                {
                    len--;
                }
            }

            return len;
        }
    }
}
