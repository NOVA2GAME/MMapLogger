using System;
using System.Text;

namespace Nova.MLog
{
    /// <summary>
    /// 一次格式化后分发给各个 <see cref="ILogSink"/> 的只读日志记录视图。
    /// 注意：内部指针仅在 <see cref="ILogSink.Write"/> 同步调用期间有效，异步 Sink 需自行拷贝字节。
    /// </summary>
    public readonly unsafe struct LogRecord
    {
        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, false);

        public readonly long TimestampUtcTicks;
        public readonly int FrameCount;
        public readonly int ThreadId;
        public readonly LogLevel Level;
        public readonly bool IsCommand;
        public readonly byte* LineUtf8Ptr;
        public readonly int LineUtf8Length;
        public readonly byte* MessageUtf8Ptr;
        public readonly int MessageUtf8Length;
        public readonly byte* StackTraceUtf8Ptr;
        public readonly int StackTraceUtf8Length;
        public readonly ulong CollapseHash64;

        internal LogRecord(
            long timestampUtcTicks,
            int frameCount,
            int threadId,
            LogLevel level,
            byte* lineUtf8Ptr,
            int lineUtf8Length,
            byte* messageUtf8Ptr,
            int messageUtf8Length,
            byte* stackTraceUtf8Ptr,
            int stackTraceUtf8Length,
            ulong collapseHash64,
            bool isCommand = false)
        {
            TimestampUtcTicks = timestampUtcTicks;
            FrameCount = frameCount;
            ThreadId = threadId;
            Level = level;
            IsCommand = isCommand;
            LineUtf8Ptr = lineUtf8Ptr;
            LineUtf8Length = lineUtf8Length;
            MessageUtf8Ptr = messageUtf8Ptr;
            MessageUtf8Length = messageUtf8Length;
            StackTraceUtf8Ptr = stackTraceUtf8Ptr;
            StackTraceUtf8Length = stackTraceUtf8Length;
            CollapseHash64 = collapseHash64;
        }

        public string GetLineString() => DecodePtr(LineUtf8Ptr, LineUtf8Length);
        public string GetMessageString() => DecodePtr(MessageUtf8Ptr, MessageUtf8Length);
        public string GetStackTraceString() => DecodePtr(StackTraceUtf8Ptr, StackTraceUtf8Length);

        private static string DecodePtr(byte* ptr, int length)
        {
            if (ptr == null || length <= 0)
            {
                return string.Empty;
            }

            return Utf8NoBom.GetString(ptr, length);
        }
    }
}
