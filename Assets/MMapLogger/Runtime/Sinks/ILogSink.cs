using System;

namespace Nova.MLog
{
    /// <summary>
    /// 日志输出端（Sink）抽象接口。支持自定义扩展（如网络上报、WebSocket 推流或 Native 落盘）。
    /// 实现类必须保证多线程并发调用 <see cref="Write"/> 与 <see cref="Flush"/> 的线程安全性。
    /// </summary>
    public interface ILogSink : IDisposable
    {
        /// <summary>
        /// 接收一条已格式化为 UTF-8 的日志记录。
        /// </summary>
        void Write(in LogRecord record);

        /// <summary>
        /// 将已缓冲的日志立即刷新至底层介质。
        /// </summary>
        void Flush();
    }
}
