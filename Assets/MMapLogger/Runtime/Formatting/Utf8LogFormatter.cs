using System;
using System.Text;

namespace Nova.MLog
{
    /// <summary>
    /// 统一明文 UTF-8 日志格式化器。
    /// 输出格式：[yyyy-MM-dd HH:mm:ss.fff][F:000128][T:01][INFO] 正文\n(可选堆栈\n)
    /// </summary>
    internal sealed unsafe class Utf8LogFormatter
    {
        [ThreadStatic]
        private static Utf8LogFormatter _threadInstance;

        public static Utf8LogFormatter ThreadLocal => _threadInstance ?? (_threadInstance = new Utf8LogFormatter());

        private readonly Utf8BufferWriter _writer = new Utf8BufferWriter();
        private readonly byte[] _secondPrefixCache = new byte[21]; // "[yyyy-MM-dd HH:mm:ss."
        private long _cachedLocalSecond = -1;

        public Utf8BufferWriter Writer => _writer;

        /// <summary>
        /// 在当前线程复用的 UTF-8 缓冲内格式化一条完整日志记录，并返回各切片偏移与折叠哈希。
        /// </summary>
        public void FormatRecord(
            long utcTicks,
            long localTicks,
            int frameCount,
            int threadId,
            LogLevel level,
            string messageOrFormat,
            in LogArgPack args,
            string stackTrace,
            out int messageOffset,
            out int messageLength,
            out int stackOffset,
            out int stackLength,
            out ulong collapseHash64,
            bool isCommand = false)
        {
            _writer.Reset();

            WriteTimestampPrefix(localTicks);

            // [F:000128]
            _writer.WriteAscii("][F:");
            _writer.WritePaddedUInt(frameCount, 6);

            // [T:01]
            _writer.WriteAscii("][T:");
            _writer.WritePaddedUInt(threadId, 2);

            // [INFO] / [CMD]
            _writer.WriteAscii("][");
            _writer.WriteAscii(isCommand ? "CMD" : GetLevelTag(level));
            _writer.WriteAscii("] ");

            // 正文切片起点
            messageOffset = _writer.Length;
            if (!string.IsNullOrEmpty(messageOrFormat))
            {
                if (args.Count > 0)
                {
                    _writer.WriteFormattedTemplate(messageOrFormat, in args);
                }
                else
                {
                    _writer.WriteString(messageOrFormat);
                }
            }
            messageLength = _writer.Length - messageOffset;

            // 计算级别 + 命令标记 + 正文的 64 位 FNV-1a 折叠哈希
            ulong seed = 14695981039346656037UL ^ (byte)level ^ (isCommand ? 0x80UL : 0UL);
            seed *= 1099511628211UL;
            fixed (byte* pBuf = _writer.Buffer)
            {
                collapseHash64 = Utf8BufferWriter.ComputeFnv1a64(pBuf + messageOffset, messageLength, seed);
            }

            _writer.WriteNewLineForced();

            // 可选堆栈切片
            if (!string.IsNullOrEmpty(stackTrace))
            {
                stackOffset = _writer.Length;
                _writer.WriteString(stackTrace);
                stackLength = _writer.Length - stackOffset;
                if (stackLength > 0 && _writer.Buffer[_writer.Length - 1] != (byte)'\n')
                {
                    _writer.WriteNewLineForced();
                }
            }
            else
            {
                stackOffset = _writer.Length;
                stackLength = 0;
            }
        }

        /// <summary>
        /// 仅用于 Editor 转发至 Unity Console（不附加时间/帧号/线程前缀，保持 Console 原生简洁）。
        /// </summary>
        public string FormatRawMessageOnly(string messageOrFormat, in LogArgPack args)
        {
            if (string.IsNullOrEmpty(messageOrFormat))
            {
                return string.Empty;
            }

            if (args.Count <= 0)
            {
                return messageOrFormat;
            }

            _writer.Reset();
            _writer.WriteFormattedTemplate(messageOrFormat, in args);
            return _writer.DecodeSliceToString(0, _writer.Length);
        }

        private void WriteTimestampPrefix(long localTicks)
        {
            long second = localTicks / TimeSpan.TicksPerSecond;
            int ms = (int)((localTicks / TimeSpan.TicksPerMillisecond) % 1000L);

            if (second != _cachedLocalSecond)
            {
                _cachedLocalSecond = second;
                DateTime dt = new DateTime(localTicks, DateTimeKind.Local);
                WriteSecondPrefixCache(dt);
            }

            fixed (byte* pCache = _secondPrefixCache)
            {
                _writer.WriteBytes(pCache, 21);
            }
            _writer.WriteThreeDigits(ms);
        }

        private void WriteSecondPrefixCache(DateTime dt)
        {
            byte[] c = _secondPrefixCache;
            int y = dt.Year;
            int mo = dt.Month;
            int d = dt.Day;
            int h = dt.Hour;
            int mi = dt.Minute;
            int s = dt.Second;

            c[0] = (byte)'[';
            c[1] = (byte)('0' + (y / 1000));
            c[2] = (byte)('0' + ((y / 100) % 10));
            c[3] = (byte)('0' + ((y / 10) % 10));
            c[4] = (byte)('0' + (y % 10));
            c[5] = (byte)'-';
            c[6] = (byte)('0' + (mo / 10));
            c[7] = (byte)('0' + (mo % 10));
            c[8] = (byte)'-';
            c[9] = (byte)('0' + (d / 10));
            c[10] = (byte)('0' + (d % 10));
            c[11] = (byte)' ';
            c[12] = (byte)('0' + (h / 10));
            c[13] = (byte)('0' + (h % 10));
            c[14] = (byte)':';
            c[15] = (byte)('0' + (mi / 10));
            c[16] = (byte)('0' + (mi % 10));
            c[17] = (byte)':';
            c[18] = (byte)('0' + (s / 10));
            c[19] = (byte)('0' + (s % 10));
            c[20] = (byte)'.';
        }

        public static string GetLevelTag(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Trace:   return "TRACE";
                case LogLevel.Debug:   return "DEBUG";
                case LogLevel.Info:    return "INFO";
                case LogLevel.Warning: return "WARNING";
                case LogLevel.Error:   return "ERROR";
                case LogLevel.Fatal:   return "FATAL";
                default:               return "INFO";
            }
        }

        public static string GetLevelDisplayName(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Trace:   return "Trace";
                case LogLevel.Debug:   return "Debug";
                case LogLevel.Info:    return "Info";
                case LogLevel.Warning: return "Warning";
                case LogLevel.Error:   return "Error";
                case LogLevel.Fatal:   return "Fatal";
                default:               return "Info";
            }
        }
    }
}
