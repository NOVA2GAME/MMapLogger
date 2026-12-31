using System;
using System.IO;
using UnityEngine;

namespace Nova.MLog
{
    internal sealed class StaticInstanceSlot : IInstanceSlot
    {
        public int SlotIndex { get; }

        public StaticInstanceSlot(int slotIndex)
        {
            SlotIndex = slotIndex;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// 通用跨平台默认实现（Android / iOS / macOS / Linux 等）。
    /// </summary>
    internal class DefaultLogPlatform : ILogPlatform
    {
        public virtual string GetLogDirectory()
        {
            string basePath = Application.persistentDataPath;
            if (string.IsNullOrEmpty(basePath))
            {
                basePath = Path.GetTempPath();
            }

            return Path.GetFullPath(Path.Combine(basePath, "Logs"));
        }

        public virtual IInstanceSlot AcquireInstanceSlot(string appKey, int maxSlots = 32)
        {
            return new StaticInstanceSlot(1);
        }

        public virtual bool TryOpenLogDirectory(string directory, string highlightFilePath)
        {
            return false;
        }
    }
}
