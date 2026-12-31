using System;

namespace Nova.MLog
{
    /// <summary>
    /// 多开实例槽位句柄（释放时归还系统互斥锁）。
    /// </summary>
    internal interface IInstanceSlot : IDisposable
    {
        /// <summary>
        /// 实例槽位编号（1, 2, ...；回退或未知时为 0）。
        /// </summary>
        int SlotIndex { get; }
    }

    /// <summary>
    /// 平台抽象层：封装日志固定持久化路径、多开槽位申请与系统资源管理器定位能力。
    /// </summary>
    internal interface ILogPlatform
    {
        /// <summary>
        /// 返回统一的持久化日志根目录（&lt;Application.persistentDataPath&gt;/Logs）。
        /// </summary>
        string GetLogDirectory();

        /// <summary>
        /// 申请当前进程的多开实例槽位。
        /// </summary>
        IInstanceSlot AcquireInstanceSlot(string appKey, int maxSlots = 32);

        /// <summary>
        /// 在桌面平台打开日志目录并尽可能高亮指定日志文件。
        /// </summary>
        bool TryOpenLogDirectory(string directory, string highlightFilePath);
    }
}
