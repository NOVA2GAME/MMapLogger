namespace Nova
{
    /// <summary>
    /// 日志输出严重级别。
    /// </summary>
    public enum LogLevel : byte
    {
        Trace   = 0,
        Debug   = 1,
        Info    = 2,
        Warning = 3,
        Error   = 4,
        Fatal   = 5,
        Off     = 6,
    }
}
