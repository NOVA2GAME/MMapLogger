using System;
using Nova.MLog;

namespace Nova
{
    internal enum LogArgKind : byte
    {
        Null   = 0,
        Bool   = 1,
        Char   = 2,
        Int64  = 3,
        UInt64 = 4,
        Float  = 5,
        Double = 6,
        String = 7,
    }

    /// <summary>
    /// 非泛型值类型参数联合体，避免跨 HybridCLR / AOT 边界的泛型实例化与基础类型装箱。
    /// </summary>
    public readonly struct LogArg
    {
        internal readonly LogArgKind Kind;
        internal readonly long LongValue;
        internal readonly double DoubleValue;
        internal readonly string StringValue;

        private LogArg(LogArgKind kind, long longValue, double doubleValue, string stringValue)
        {
            Kind = kind;
            LongValue = longValue;
            DoubleValue = doubleValue;
            StringValue = stringValue;
        }

        public static implicit operator LogArg(bool value) => new LogArg(LogArgKind.Bool, value ? 1L : 0L, 0d, null);
        public static implicit operator LogArg(char value) => new LogArg(LogArgKind.Char, value, 0d, null);
        public static implicit operator LogArg(sbyte value) => new LogArg(LogArgKind.Int64, value, 0d, null);
        public static implicit operator LogArg(byte value) => new LogArg(LogArgKind.UInt64, value, 0d, null);
        public static implicit operator LogArg(short value) => new LogArg(LogArgKind.Int64, value, 0d, null);
        public static implicit operator LogArg(ushort value) => new LogArg(LogArgKind.UInt64, value, 0d, null);
        public static implicit operator LogArg(int value) => new LogArg(LogArgKind.Int64, value, 0d, null);
        public static implicit operator LogArg(uint value) => new LogArg(LogArgKind.UInt64, value, 0d, null);
        public static implicit operator LogArg(long value) => new LogArg(LogArgKind.Int64, value, 0d, null);
        public static implicit operator LogArg(ulong value) => new LogArg(LogArgKind.UInt64, unchecked((long)value), 0d, null);
        public static implicit operator LogArg(float value) => new LogArg(LogArgKind.Float, 0L, value, null);
        public static implicit operator LogArg(double value) => new LogArg(LogArgKind.Double, 0L, value, null);
        public static implicit operator LogArg(string value) => value == null
            ? new LogArg(LogArgKind.Null, 0L, 0d, null)
            : new LogArg(LogArgKind.String, 0L, 0d, value);

        /// <summary>
        /// 显式包装任意对象（会调用 <see cref="object.ToString"/>），避免隐式装箱。
        /// </summary>
        public static LogArg FromObject(object value)
        {
            if (value == null)
            {
                return new LogArg(LogArgKind.Null, 0L, 0d, null);
            }

            return new LogArg(LogArgKind.String, 0L, 0d, value.ToString());
        }

        internal void WriteTo(Utf8BufferWriter writer)
        {
            switch (Kind)
            {
                case LogArgKind.Null:
                    writer.WriteAscii("null");
                    break;
                case LogArgKind.Bool:
                    writer.WriteBool(LongValue != 0L);
                    break;
                case LogArgKind.Char:
                    writer.WriteChar((char)LongValue);
                    break;
                case LogArgKind.Int64:
                    writer.WriteInt64(LongValue);
                    break;
                case LogArgKind.UInt64:
                    writer.WriteUInt64(unchecked((ulong)LongValue));
                    break;
                case LogArgKind.Float:
                    writer.WriteSingle((float)DoubleValue);
                    break;
                case LogArgKind.Double:
                    writer.WriteDouble(DoubleValue);
                    break;
                case LogArgKind.String:
                    writer.WriteString(StringValue);
                    break;
                default:
                    writer.WriteAscii("null");
                    break;
            }
        }
    }

    /// <summary>
    /// 栈上传递 0~6 个 <see cref="LogArg"/> 的零分配参数包（兼容含托管引用字段的值类型，避免非法指针操作）。
    /// </summary>
    internal readonly struct LogArgPack
    {
        public static readonly LogArgPack Empty = default;

        public readonly int Count;
        public readonly LogArg A0;
        public readonly LogArg A1;
        public readonly LogArg A2;
        public readonly LogArg A3;
        public readonly LogArg A4;
        public readonly LogArg A5;
        public readonly LogArg[] Overflow;

        public LogArgPack(LogArg a0)
        {
            Count = 1; A0 = a0; A1 = default; A2 = default; A3 = default; A4 = default; A5 = default; Overflow = null;
        }

        public LogArgPack(LogArg a0, LogArg a1)
        {
            Count = 2; A0 = a0; A1 = a1; A2 = default; A3 = default; A4 = default; A5 = default; Overflow = null;
        }

        public LogArgPack(LogArg a0, LogArg a1, LogArg a2)
        {
            Count = 3; A0 = a0; A1 = a1; A2 = a2; A3 = default; A4 = default; A5 = default; Overflow = null;
        }

        public LogArgPack(LogArg a0, LogArg a1, LogArg a2, LogArg a3)
        {
            Count = 4; A0 = a0; A1 = a1; A2 = a2; A3 = a3; A4 = default; A5 = default; Overflow = null;
        }

        public LogArgPack(LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4)
        {
            Count = 5; A0 = a0; A1 = a1; A2 = a2; A3 = a3; A4 = a4; A5 = default; Overflow = null;
        }

        public LogArgPack(LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4, LogArg a5)
        {
            Count = 6; A0 = a0; A1 = a1; A2 = a2; A3 = a3; A4 = a4; A5 = a5; Overflow = null;
        }

        public LogArgPack(LogArg[] overflow)
        {
            Count = overflow != null ? overflow.Length : 0;
            A0 = default; A1 = default; A2 = default; A3 = default; A4 = default; A5 = default;
            Overflow = overflow;
        }

        public void WriteArgTo(int index, Utf8BufferWriter writer)
        {
            if (Overflow != null)
            {
                Overflow[index].WriteTo(writer);
                return;
            }

            switch (index)
            {
                case 0: A0.WriteTo(writer); break;
                case 1: A1.WriteTo(writer); break;
                case 2: A2.WriteTo(writer); break;
                case 3: A3.WriteTo(writer); break;
                case 4: A4.WriteTo(writer); break;
                case 5: A5.WriteTo(writer); break;
            }
        }
    }
}
