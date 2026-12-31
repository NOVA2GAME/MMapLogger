using System;
using System.Globalization;
using System.Text;

namespace Nova.MLog
{
    /// <summary>
    /// 基于线程局部可复用字节缓冲的零 GC UTF-8 写入器。
    /// 仅依赖 .NET Framework 4.x 与 .NET Standard 2.1 公共原生 API（兼容 Mono / IL2CPP）。
    /// </summary>
    internal sealed unsafe class Utf8BufferWriter
    {
        private const int InitialCapacity = 16 * 1024;
        private const int MaxCapacity = 512 * 1024;
        private const int TruncationMarkerReserve = 24;

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, false);

        private byte[] _buffer;
        private int _length;
        private bool _truncated;

        public Utf8BufferWriter(int initialCapacity = InitialCapacity)
        {
            if (initialCapacity < 256) initialCapacity = 256;
            if (initialCapacity > MaxCapacity) initialCapacity = MaxCapacity;
            _buffer = new byte[initialCapacity];
        }

        public byte[] Buffer => _buffer;
        public int Length => _length;
        public bool IsTruncated => _truncated;

        public void Reset()
        {
            _length = 0;
            _truncated = false;
        }

        public void EnsureWritable(int neededBytes)
        {
            if (neededBytes <= 0 || _truncated)
            {
                return;
            }

            int required = _length + neededBytes;
            if (required <= _buffer.Length - TruncationMarkerReserve)
            {
                return;
            }

            if (_buffer.Length < MaxCapacity)
            {
                int newCap = _buffer.Length;
                int target = required + TruncationMarkerReserve;
                while (newCap < target && newCap < MaxCapacity)
                {
                    newCap <<= 1;
                }

                if (newCap > MaxCapacity)
                {
                    newCap = MaxCapacity;
                }

                if (newCap > _buffer.Length)
                {
                    byte[] grown = new byte[newCap];
                    System.Buffer.BlockCopy(_buffer, 0, grown, 0, _length);
                    _buffer = grown;
                }
            }
        }

        private int WritableRemaining => Math.Max(0, _buffer.Length - TruncationMarkerReserve - _length);

        private void MarkTruncated()
        {
            if (_truncated)
            {
                return;
            }

            _truncated = true;
            const string marker = "...[truncated]";
            int avail = _buffer.Length - _length;
            int count = Math.Min(marker.Length, avail);
            for (int i = 0; i < count; i++)
            {
                _buffer[_length++] = (byte)marker[i];
            }
        }

        public void WriteByte(byte value)
        {
            if (_truncated) return;
            EnsureWritable(1);
            if (WritableRemaining < 1)
            {
                MarkTruncated();
                return;
            }

            _buffer[_length++] = value;
        }

        /// <summary>
        /// 始终尝试写入结尾换行符（即使内容已截断，保留换行确保日志行完整）。
        /// </summary>
        public void WriteNewLineForced()
        {
            if (_length < _buffer.Length)
            {
                _buffer[_length++] = (byte)'\n';
            }
            else if (_buffer.Length > 0)
            {
                _buffer[_buffer.Length - 1] = (byte)'\n';
            }
        }

        public void WriteAscii(string ascii)
        {
            if (_truncated || string.IsNullOrEmpty(ascii)) return;
            int len = ascii.Length;
            EnsureWritable(len);
            int avail = WritableRemaining;
            if (avail < len)
            {
                for (int i = 0; i < avail; i++)
                {
                    _buffer[_length++] = (byte)ascii[i];
                }
                MarkTruncated();
                return;
            }

            fixed (byte* pDst = &_buffer[_length])
            {
                for (int i = 0; i < len; i++)
                {
                    pDst[i] = (byte)ascii[i];
                }
            }
            _length += len;
        }

        public void WriteBytes(byte* src, int count)
        {
            if (_truncated || src == null || count <= 0) return;
            EnsureWritable(count);
            int avail = WritableRemaining;
            if (avail < count)
            {
                if (avail > 0)
                {
                    fixed (byte* pDst = &_buffer[_length])
                    {
                        System.Buffer.MemoryCopy(src, pDst, avail, avail);
                    }
                    _length += avail;
                }
                MarkTruncated();
                return;
            }

            fixed (byte* pDst = &_buffer[_length])
            {
                System.Buffer.MemoryCopy(src, pDst, avail, count);
            }
            _length += count;
        }

        public void WriteBool(bool value)
        {
            WriteAscii(value ? "true" : "false");
        }

        public void WriteChar(char value)
        {
            if (_truncated) return;
            if (value < 0x80)
            {
                WriteByte((byte)value);
                return;
            }

            EnsureWritable(4);
            int avail = WritableRemaining;
            if (avail < 4)
            {
                MarkTruncated();
                return;
            }

            fixed (byte* pDst = &_buffer[_length])
            {
                int written = Utf8NoBom.GetBytes(&value, 1, pDst, avail);
                _length += written;
            }
        }

        public void WriteTwoDigits(int value)
        {
            if (value < 0) value = 0;
            if (value > 99) value %= 100;
            EnsureWritable(2);
            if (_truncated || WritableRemaining < 2)
            {
                MarkTruncated();
                return;
            }

            _buffer[_length++] = (byte)('0' + (value / 10));
            _buffer[_length++] = (byte)('0' + (value % 10));
        }

        public void WriteThreeDigits(int value)
        {
            if (value < 0) value = 0;
            if (value > 999) value %= 1000;
            EnsureWritable(3);
            if (_truncated || WritableRemaining < 3)
            {
                MarkTruncated();
                return;
            }

            _buffer[_length++] = (byte)('0' + (value / 100));
            _buffer[_length++] = (byte)('0' + ((value / 10) % 10));
            _buffer[_length++] = (byte)('0' + (value % 10));
        }

        public void WriteFourDigits(int value)
        {
            if (value < 0) value = 0;
            if (value > 9999) value %= 10000;
            EnsureWritable(4);
            if (_truncated || WritableRemaining < 4)
            {
                MarkTruncated();
                return;
            }

            _buffer[_length++] = (byte)('0' + (value / 1000));
            _buffer[_length++] = (byte)('0' + ((value / 100) % 10));
            _buffer[_length++] = (byte)('0' + ((value / 10) % 10));
            _buffer[_length++] = (byte)('0' + (value % 10));
        }

        public void WritePaddedUInt(int value, int minDigits)
        {
            if (value < 0) value = 0;
            byte* tmp = stackalloc byte[16];
            int count = 0;
            uint u = (uint)value;
            do
            {
                tmp[count++] = (byte)('0' + (u % 10));
                u /= 10;
            } while (u > 0);

            int pad = minDigits - count;
            int total = count + (pad > 0 ? pad : 0);
            EnsureWritable(total);
            if (_truncated || WritableRemaining < total)
            {
                MarkTruncated();
                return;
            }

            for (int i = 0; i < pad; i++)
            {
                _buffer[_length++] = (byte)'0';
            }

            for (int i = count - 1; i >= 0; i--)
            {
                _buffer[_length++] = tmp[i];
            }
        }

        public void WriteInt64(long value)
        {
            if (_truncated) return;
            if (value < 0)
            {
                WriteByte((byte)'-');
                // 处理 long.MinValue 避免取反溢出
                ulong abs = value == long.MinValue ? 9223372036854775808UL : (ulong)(-value);
                WriteUInt64(abs);
                return;
            }

            WriteUInt64((ulong)value);
        }

        public void WriteUInt64(ulong value)
        {
            if (_truncated) return;
            byte* tmp = stackalloc byte[24];
            int count = 0;
            do
            {
                tmp[count++] = (byte)('0' + (value % 10UL));
                value /= 10UL;
            } while (value > 0UL);

            EnsureWritable(count);
            if (WritableRemaining < count)
            {
                MarkTruncated();
                return;
            }

            for (int i = count - 1; i >= 0; i--)
            {
                _buffer[_length++] = tmp[i];
            }
        }

        public void WriteSingle(float value)
        {
            if (float.IsNaN(value))
            {
                WriteAscii("NaN");
                return;
            }

            if (float.IsPositiveInfinity(value))
            {
                WriteAscii("Infinity");
                return;
            }

            if (float.IsNegativeInfinity(value))
            {
                WriteAscii("-Infinity");
                return;
            }

            WriteFiniteDecimal(value, 4, 10000.0, true);
        }

        public void WriteDouble(double value)
        {
            if (double.IsNaN(value))
            {
                WriteAscii("NaN");
                return;
            }

            if (double.IsPositiveInfinity(value))
            {
                WriteAscii("Infinity");
                return;
            }

            if (double.IsNegativeInfinity(value))
            {
                WriteAscii("-Infinity");
                return;
            }

            WriteFiniteDecimal(value, 6, 1000000.0, false);
        }

        private void WriteFiniteDecimal(double value, int maxDecimals, double scale, bool isSingle)
        {
            if (_truncated) return;

            if (value == 0.0)
            {
                WriteByte((byte)'0');
                return;
            }

            double abs = value < 0.0 ? -value : value;
            // 常规业务区间直接零 GC 定点格式化；极大/极小数值回退标准 InvariantCulture 避免丢精度
            if (abs < 1e-4 || abs >= 1e9)
            {
                string fallback = isSingle
                    ? ((float)value).ToString("G", CultureInfo.InvariantCulture)
                    : value.ToString("G", CultureInfo.InvariantCulture);
                WriteAscii(fallback);
                return;
            }

            if (value < 0.0)
            {
                WriteByte((byte)'-');
            }

            ulong scaled = (ulong)Math.Round(abs * scale, MidpointRounding.AwayFromZero);
            ulong scaleU = (ulong)scale;
            ulong intPart = scaled / scaleU;
            ulong fracPart = scaled % scaleU;

            WriteUInt64(intPart);
            if (fracPart == 0UL)
            {
                return;
            }

            WriteByte((byte)'.');
            byte* fracBuf = stackalloc byte[8];
            for (int i = maxDecimals - 1; i >= 0; i--)
            {
                fracBuf[i] = (byte)('0' + (fracPart % 10UL));
                fracPart /= 10UL;
            }

            int lastNonZero = maxDecimals - 1;
            while (lastNonZero > 0 && fracBuf[lastNonZero] == (byte)'0')
            {
                lastNonZero--;
            }

            EnsureWritable(lastNonZero + 1);
            if (WritableRemaining < lastNonZero + 1)
            {
                MarkTruncated();
                return;
            }

            for (int i = 0; i <= lastNonZero; i++)
            {
                _buffer[_length++] = fracBuf[i];
            }
        }

        public void WriteString(string value)
        {
            if (_truncated || string.IsNullOrEmpty(value)) return;
            fixed (char* pChars = value)
            {
                WriteChars(pChars, value.Length);
            }
        }

        public void WriteChars(char* chars, int charCount)
        {
            if (_truncated || chars == null || charCount <= 0) return;

            int maxBytes = Utf8NoBom.GetMaxByteCount(charCount);
            EnsureWritable(maxBytes);
            int avail = WritableRemaining;

            if (avail >= maxBytes)
            {
                fixed (byte* pDst = &_buffer[_length])
                {
                    int written = Utf8NoBom.GetBytes(chars, charCount, pDst, avail);
                    _length += written;
                }
                return;
            }

            // 精确计算字节数，若依然超出则安全按字符边界截断（不切碎 UTF-8 多字节序列）
            int exactBytes = Utf8NoBom.GetByteCount(chars, charCount);
            EnsureWritable(exactBytes);
            avail = WritableRemaining;

            if (avail >= exactBytes)
            {
                fixed (byte* pDst = &_buffer[_length])
                {
                    int written = Utf8NoBom.GetBytes(chars, charCount, pDst, avail);
                    _length += written;
                }
                return;
            }

            // 逐块安全编码直到剩余空间不足
            int charOffset = 0;
            while (charOffset < charCount)
            {
                int remainingChars = charCount - charOffset;
                int remainingBytes = WritableRemaining;
                if (remainingBytes < 4)
                {
                    break;
                }

                // 每次保守最多取 remainingBytes / 3 个字符，保证一定能装下且不截断代理对
                int chunk = Math.Min(remainingChars, Math.Max(1, remainingBytes / 3));
                if (chunk < remainingChars && char.IsHighSurrogate(chars[charOffset + chunk - 1]))
                {
                    if (chunk > 1)
                    {
                        chunk--;
                    }
                    else if (remainingBytes >= 4)
                    {
                        chunk = 2;
                    }
                    else
                    {
                        break;
                    }
                }

                fixed (byte* pDst = &_buffer[_length])
                {
                    int written = Utf8NoBom.GetBytes(chars + charOffset, chunk, pDst, remainingBytes);
                    _length += written;
                }
                charOffset += chunk;
            }

            if (charOffset < charCount)
            {
                MarkTruncated();
            }
        }

        /// <summary>
        /// 零 GC 位置占位符格式化（支持 {0}..{N}、{{ / }} 转义；格式异常时优雅原样输出不抛异常）。
        /// </summary>
        public void WriteFormattedTemplate(string format, in LogArgPack args)
        {
            if (_truncated || string.IsNullOrEmpty(format)) return;
            if (args.Count <= 0)
            {
                WriteString(format);
                return;
            }

            fixed (char* pFmt = format)
            {
                int len = format.Length;
                int segmentStart = 0;
                int i = 0;

                while (i < len && !_truncated)
                {
                    char c = pFmt[i];
                    if (c == '{')
                    {
                        if (i + 1 < len && pFmt[i + 1] == '{')
                        {
                            // 转义 "{{" -> 输出单个 '{'
                            if (i > segmentStart)
                            {
                                WriteChars(pFmt + segmentStart, i - segmentStart);
                            }
                            WriteByte((byte)'{');
                            i += 2;
                            segmentStart = i;
                            continue;
                        }

                        // 解析 {index} 或 {index:...}
                        int j = i + 1;
                        int argIndex = 0;
                        int digitCount = 0;
                        while (j < len && pFmt[j] >= '0' && pFmt[j] <= '9')
                        {
                            if (digitCount < 4)
                            {
                                argIndex = (argIndex * 10) + (pFmt[j] - '0');
                            }
                            else
                            {
                                argIndex = -1;
                            }
                            digitCount++;
                            j++;
                        }

                        int closeIdx = -1;
                        if (digitCount > 0 && j < len)
                        {
                            if (pFmt[j] == '}')
                            {
                                closeIdx = j;
                            }
                            else if (pFmt[j] == ':' || pFmt[j] == ',')
                            {
                                // 兼容带格式提示的写法（忽略提示直接找闭合 '}'）
                                int k = j + 1;
                                while (k < len && pFmt[k] != '}' && pFmt[k] != '{')
                                {
                                    k++;
                                }
                                if (k < len && pFmt[k] == '}')
                                {
                                    closeIdx = k;
                                }
                            }
                        }

                        if (closeIdx > i && argIndex >= 0 && argIndex < args.Count)
                        {
                            if (i > segmentStart)
                            {
                                WriteChars(pFmt + segmentStart, i - segmentStart);
                            }
                            args.WriteArgTo(argIndex, this);
                            i = closeIdx + 1;
                            segmentStart = i;
                            continue;
                        }

                        i++;
                    }
                    else if (c == '}' && i + 1 < len && pFmt[i + 1] == '}')
                    {
                        if (i > segmentStart)
                        {
                            WriteChars(pFmt + segmentStart, i - segmentStart);
                        }
                        WriteByte((byte)'}');
                        i += 2;
                        segmentStart = i;
                    }
                    else
                    {
                        i++;
                    }
                }

                if (segmentStart < len && !_truncated)
                {
                    WriteChars(pFmt + segmentStart, len - segmentStart);
                }
            }
        }

        public string DecodeSliceToString(int offset, int length)
        {
            if (length <= 0 || offset < 0 || offset + length > _length)
            {
                return string.Empty;
            }

            return Utf8NoBom.GetString(_buffer, offset, length);
        }

        public static ulong ComputeFnv1a64(byte* data, int length, ulong seed = 14695981039346656037UL)
        {
            ulong hash = seed;
            if (data == null || length <= 0)
            {
                return hash;
            }

            for (int i = 0; i < length; i++)
            {
                hash ^= data[i];
                hash *= 1099511628211UL;
            }

            return hash;
        }
    }
}
