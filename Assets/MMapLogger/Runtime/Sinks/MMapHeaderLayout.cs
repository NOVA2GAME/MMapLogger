using System;
using System.Text;
using System.Threading;

namespace Nova.MLog
{
    /// <summary>
    /// 单文件双槽 Ping-Pong MMap 头部二进制布局与原子读写辅助（512 字节固定头）。
    /// </summary>
    internal static unsafe class MMapHeaderLayout
    {
        public const uint Magic = 0x31474C4Du; // "MLG1" little-endian
        public const ushort FormatVersion = 1;
        public const ushort HeaderSize = 512;
        public const uint FlagCleanShutdown = 1u;

        public const int OffMagic = 0;                 // uint (4B)
        public const int OffVersion = 4;               // ushort (2B)
        public const int OffHeaderSize = 6;            // ushort (2B)
        public const int OffSlotCapacity = 8;          // int (4B)
        public const int OffActiveSlot = 12;           // int (4B)
        public const int OffFlags = 16;                // uint (4B)
        public const int OffInstanceSlot = 20;         // int (4B)
        public const int OffProcessId = 24;            // int (4B)
        public const int OffSessionStartUtcTicks = 28; // long (8B)
        public const int OffSlot0WriteOffset = 36;     // int (4B)
        public const int OffSlot0Seq = 40;             // long (8B)
        public const int OffSlot1WriteOffset = 48;     // int (4B)
        public const int OffSlot1Seq = 52;             // long (8B)
        public const int OffTargetNameByteLen = 60;    // int (4B)
        public const int OffTargetNameUtf8 = 64;       // byte[448]
        public const int MaxTargetNameBytes = HeaderSize - OffTargetNameUtf8; // 448

        private static readonly UTF8Encoding Utf8NoBom = new UTF8Encoding(false, false);

        public static int ComputeSlotCapacity(int totalFileBytes)
        {
            return (totalFileBytes - HeaderSize) / 2;
        }

        public static int GetSlotPayloadOffset(int slotIndex, int slotCapacity)
        {
            return slotIndex == 0 ? HeaderSize : (HeaderSize + slotCapacity);
        }

        public static void InitializeHeader(
            byte* pBase,
            int slotCapacity,
            int instanceSlot,
            int processId,
            long sessionStartUtcTicks,
            string targetLogFileName)
        {
            // 清零整个 512 字节头部
            for (int i = 0; i < HeaderSize; i++)
            {
                pBase[i] = 0;
            }

            *(uint*)(pBase + OffMagic) = Magic;
            *(ushort*)(pBase + OffVersion) = FormatVersion;
            *(ushort*)(pBase + OffHeaderSize) = HeaderSize;
            *(int*)(pBase + OffSlotCapacity) = slotCapacity;
            *(int*)(pBase + OffActiveSlot) = 0;
            *(uint*)(pBase + OffFlags) = 0u;
            *(int*)(pBase + OffInstanceSlot) = instanceSlot;
            *(int*)(pBase + OffProcessId) = processId;
            *(long*)(pBase + OffSessionStartUtcTicks) = sessionStartUtcTicks;
            *(int*)(pBase + OffSlot0WriteOffset) = 0;
            *(long*)(pBase + OffSlot0Seq) = 1L;
            *(int*)(pBase + OffSlot1WriteOffset) = 0;
            *(long*)(pBase + OffSlot1Seq) = 0L;

            WriteTargetLogName(pBase, targetLogFileName);
            Thread.MemoryBarrier();
        }

        public static void WriteTargetLogName(byte* pBase, string fileName)
        {
            if (string.IsNullOrEmpty(fileName))
            {
                Volatile.Write(ref *(int*)(pBase + OffTargetNameByteLen), 0);
                return;
            }

            int byteLen;
            fixed (char* pChars = fileName)
            {
                int maxCount = Math.Min(Utf8NoBom.GetByteCount(pChars, fileName.Length), MaxTargetNameBytes);
                byteLen = Utf8NoBom.GetBytes(pChars, fileName.Length, pBase + OffTargetNameUtf8, maxCount);
            }

            Thread.MemoryBarrier();
            Volatile.Write(ref *(int*)(pBase + OffTargetNameByteLen), byteLen);
        }

        public static void WriteSlotOffset(byte* pBase, int slotIndex, int offset)
        {
            Thread.MemoryBarrier();
            int fieldOff = slotIndex == 0 ? OffSlot0WriteOffset : OffSlot1WriteOffset;
            Volatile.Write(ref *(int*)(pBase + fieldOff), offset);
        }

        public static void WriteSlotSeq(byte* pBase, int slotIndex, long seq)
        {
            int fieldOff = slotIndex == 0 ? OffSlot0Seq : OffSlot1Seq;
            Volatile.Write(ref *(long*)(pBase + fieldOff), seq);
        }

        public static void WriteActiveSlot(byte* pBase, int slotIndex)
        {
            Thread.MemoryBarrier();
            Volatile.Write(ref *(int*)(pBase + OffActiveSlot), slotIndex);
        }

        public static void SetCleanShutdownFlag(byte* pBase)
        {
            uint flags = *(uint*)(pBase + OffFlags) | FlagCleanShutdown;
            Thread.MemoryBarrier();
            Volatile.Write(ref *(uint*)(pBase + OffFlags), flags);
        }

        public static bool TryParseHeaderFromBytes(
            byte[] headerBytes,
            long totalFileLength,
            out int slotCapacity,
            out int slot0Offset,
            out long slot0Seq,
            out int slot1Offset,
            out long slot1Seq,
            out string targetLogFileName)
        {
            slotCapacity = 0;
            slot0Offset = 0;
            slot0Seq = 0;
            slot1Offset = 0;
            slot1Seq = 0;
            targetLogFileName = string.Empty;

            if (headerBytes == null || headerBytes.Length < HeaderSize)
            {
                return false;
            }

            uint magic = BitConverter.ToUInt32(headerBytes, OffMagic);
            ushort version = BitConverter.ToUInt16(headerBytes, OffVersion);
            ushort headerSize = BitConverter.ToUInt16(headerBytes, OffHeaderSize);
            if (magic != Magic || version != FormatVersion || headerSize != HeaderSize)
            {
                return false;
            }

            slotCapacity = BitConverter.ToInt32(headerBytes, OffSlotCapacity);
            if (slotCapacity <= 0 || totalFileLength < (long)HeaderSize + (long)slotCapacity * 2L)
            {
                return false;
            }

            slot0Offset = ClampOffset(BitConverter.ToInt32(headerBytes, OffSlot0WriteOffset), slotCapacity);
            slot0Seq = BitConverter.ToInt64(headerBytes, OffSlot0Seq);
            slot1Offset = ClampOffset(BitConverter.ToInt32(headerBytes, OffSlot1WriteOffset), slotCapacity);
            slot1Seq = BitConverter.ToInt64(headerBytes, OffSlot1Seq);

            int nameLen = BitConverter.ToInt32(headerBytes, OffTargetNameByteLen);
            if (nameLen > 0 && nameLen <= MaxTargetNameBytes)
            {
                targetLogFileName = Utf8NoBom.GetString(headerBytes, OffTargetNameUtf8, nameLen);
            }

            return true;
        }

        private static int ClampOffset(int raw, int max)
        {
            if (raw < 0) return 0;
            if (raw > max) return max;
            return raw;
        }
    }
}
