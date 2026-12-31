using System;
using Nova.MLog;

namespace Nova
{
    /// <summary>
    /// Nova MMapLogger 核心静态入口（位于 <c>Nova</c> 命名空间，业务侧仅需 <c>using Nova;</c>）。
    /// 零初始化开箱即用：Editor 下自动将原始消息转发至 Unity Console（不写文件）；
    /// Player 下自动启动 MMap 崩溃安全落盘与 <see cref="UnityEngine.Debug"/> 日志接管。
    /// </summary>
    public static class Log
    {
        internal static Action EnsureRuntimeStartedHook;
        internal static Action ShutdownHook;
        internal static Func<string, int, string> ExportRecentLogsHook;

        /// <summary>
        /// 全局最小输出日志级别，支持运行期随时动态修改。
        /// </summary>
        public static LogLevel MinLevel
        {
            get => LogHub.Default.MinLevel;
            set => LogHub.Default.MinLevel = value;
        }

        /// <summary>
        /// 自动采集调用堆栈的最小日志级别（默认 <see cref="LogLevel.Error"/>），支持运行期随时动态修改。
        /// </summary>
        public static LogLevel StackTraceMinLevel
        {
            get => LogHub.Default.StackTraceMinLevel;
            set => LogHub.Default.StackTraceMinLevel = value;
        }

        /// <summary>
        /// 统一日志持久化根目录（&lt;Application.persistentDataPath&gt;/Logs）。
        /// </summary>
        public static string LogDirectory => LogHub.Default.LogDirectory;

        /// <summary>
        /// 当前活跃归档 .log 文件完整路径（Editor 下为空）。
        /// </summary>
        public static string CurrentLogFilePath => LogHub.Default.CurrentLogFilePath;

        /// <summary>
        /// 供自定义运行时 UI 读取的零 GC 内存环形缓冲（未启用时可能为 null）。
        /// </summary>
        public static RingBufferSink RingBuffer => LogHub.Default.RingBuffer;

        /// <summary>
        /// 应用配置：可在自动启动前调用以定制全量参数（含 MMap / 内存环容量），
        /// 也可在运行期任意时刻调用以热更新日志级别、滚动/清理阈值与控制台显隐。
        /// </summary>
        public static void ApplyConfig(MLogConfig config)
        {
            LogHub.Default.ApplyConfig(config);
        }

        /// <summary>
        /// 注册自定义扩展 Sink（如远端上报、WebSocket 推流或 Native 落盘）。
        /// </summary>
        public static void AddSink(ILogSink sink)
        {
            LogHub.Default.AddSink(sink);
        }

        /// <summary>
        /// 移除已注册的自定义 Sink。
        /// </summary>
        public static bool RemoveSink(ILogSink sink)
        {
            return LogHub.Default.RemoveSink(sink);
        }

        /// <summary>
        /// 立即将 MMap 缓冲与所有已注册 Sink 刷新落盘。
        /// </summary>
        public static void Flush()
        {
            LogHub.Default.Flush();
        }

        /// <summary>
        /// 主动刷新并关闭日志系统（正常退出时框架会自动调用，亦可在特殊场景手动调用）。
        /// </summary>
        public static void Shutdown()
        {
            if (ShutdownHook != null)
            {
                ShutdownHook();
            }
            else
            {
                LogHub.Default.Shutdown();
            }
        }

        /// <summary>
        /// 在桌面平台打开日志目录并尽可能定位选中当前日志文件。
        /// </summary>
        public static bool OpenLogDirectory()
        {
            ILogPlatform platform = LogHub.Default.Platform;
            if (platform == null)
            {
                return false;
            }

            return platform.TryOpenLogDirectory(LogDirectory, CurrentLogFilePath);
        }

        /// <summary>
        /// 将持久化日志目录中的近期日志文件打包为单个 .zip 文件供现场回传（兼容双开共享只读）。
        /// </summary>
        public static string ExportRecentLogsToZip(string outputZipPath = null, int maxFileCount = 20)
        {
            EnsureStartedIfNeeded();
            Flush();
            return ExportRecentLogsHook != null ? ExportRecentLogsHook(outputZipPath, maxFileCount) : string.Empty;
        }

        /// <summary>
        /// 内置深色运行时控制台当前是否处于启用显示状态（含折叠胶囊与展开窗口）。
        /// </summary>
        public static bool IsConsoleVisible => MLogConsoleOverlay.IsOverlayEnabled;

        /// <summary>
        /// 动态控制内置深色运行时控制台的显示与隐藏。
        /// </summary>
        public static void SetConsoleVisible(bool visible)
        {
            LogHub.Default.RequestConsoleVisible(visible);
        }

        /// <summary>
        /// 注册带参数的控制台命令（零反射，兼容 IL2CPP / HybridCLR）。
        /// </summary>
        public static void RegisterCommand(string name, string description, Action<string[]> handler)
        {
            MLogCommandRegistry.Default.Register(name, description, handler);
        }

        /// <summary>
        /// 注册无参控制台命令（零反射，兼容 IL2CPP / HybridCLR）。
        /// </summary>
        public static void RegisterCommand(string name, string description, Action handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            MLogCommandRegistry.Default.Register(name, description, _ => handler());
        }

        /// <summary>
        /// 注销已注册的控制台命令。
        /// </summary>
        public static bool UnregisterCommand(string name)
        {
            return MLogCommandRegistry.Default.Unregister(name);
        }

        /// <summary>
        /// 解析并执行一条控制台命令（例如 <c>"level debug"</c> 或 <c>"help"</c>）。
        /// </summary>
        public static bool ExecuteCommand(string commandLine)
        {
            return MLogCommandRegistry.Default.Execute(commandLine);
        }

        #region Trace

        public static void Trace(string message) => Write0(LogLevel.Trace, message);
        public static void Trace(string format, LogArg a0) => Write1(LogLevel.Trace, format, a0);
        public static void Trace(string format, LogArg a0, LogArg a1) => Write2(LogLevel.Trace, format, a0, a1);
        public static void Trace(string format, LogArg a0, LogArg a1, LogArg a2) => Write3(LogLevel.Trace, format, a0, a1, a2);
        public static void Trace(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3) => Write4(LogLevel.Trace, format, a0, a1, a2, a3);
        public static void Trace(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4) => Write5(LogLevel.Trace, format, a0, a1, a2, a3, a4);
        public static void Trace(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4, LogArg a5) => Write6(LogLevel.Trace, format, a0, a1, a2, a3, a4, a5);
        public static void Trace(string format, params LogArg[] args) => WriteArray(LogLevel.Trace, format, args);

        #endregion

        #region Debug

        public static void Debug(string message) => Write0(LogLevel.Debug, message);
        public static void Debug(string format, LogArg a0) => Write1(LogLevel.Debug, format, a0);
        public static void Debug(string format, LogArg a0, LogArg a1) => Write2(LogLevel.Debug, format, a0, a1);
        public static void Debug(string format, LogArg a0, LogArg a1, LogArg a2) => Write3(LogLevel.Debug, format, a0, a1, a2);
        public static void Debug(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3) => Write4(LogLevel.Debug, format, a0, a1, a2, a3);
        public static void Debug(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4) => Write5(LogLevel.Debug, format, a0, a1, a2, a3, a4);
        public static void Debug(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4, LogArg a5) => Write6(LogLevel.Debug, format, a0, a1, a2, a3, a4, a5);
        public static void Debug(string format, params LogArg[] args) => WriteArray(LogLevel.Debug, format, args);

        #endregion

        #region Info

        public static void Info(string message) => Write0(LogLevel.Info, message);
        public static void Info(string format, LogArg a0) => Write1(LogLevel.Info, format, a0);
        public static void Info(string format, LogArg a0, LogArg a1) => Write2(LogLevel.Info, format, a0, a1);
        public static void Info(string format, LogArg a0, LogArg a1, LogArg a2) => Write3(LogLevel.Info, format, a0, a1, a2);
        public static void Info(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3) => Write4(LogLevel.Info, format, a0, a1, a2, a3);
        public static void Info(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4) => Write5(LogLevel.Info, format, a0, a1, a2, a3, a4);
        public static void Info(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4, LogArg a5) => Write6(LogLevel.Info, format, a0, a1, a2, a3, a4, a5);
        public static void Info(string format, params LogArg[] args) => WriteArray(LogLevel.Info, format, args);

        #endregion

        #region Warning

        public static void Warning(string message) => Write0(LogLevel.Warning, message);
        public static void Warning(string format, LogArg a0) => Write1(LogLevel.Warning, format, a0);
        public static void Warning(string format, LogArg a0, LogArg a1) => Write2(LogLevel.Warning, format, a0, a1);
        public static void Warning(string format, LogArg a0, LogArg a1, LogArg a2) => Write3(LogLevel.Warning, format, a0, a1, a2);
        public static void Warning(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3) => Write4(LogLevel.Warning, format, a0, a1, a2, a3);
        public static void Warning(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4) => Write5(LogLevel.Warning, format, a0, a1, a2, a3, a4);
        public static void Warning(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4, LogArg a5) => Write6(LogLevel.Warning, format, a0, a1, a2, a3, a4, a5);
        public static void Warning(string format, params LogArg[] args) => WriteArray(LogLevel.Warning, format, args);

        #endregion

        #region Error

        public static void Error(string message) => Write0(LogLevel.Error, message);
        public static void Error(string format, LogArg a0) => Write1(LogLevel.Error, format, a0);
        public static void Error(string format, LogArg a0, LogArg a1) => Write2(LogLevel.Error, format, a0, a1);
        public static void Error(string format, LogArg a0, LogArg a1, LogArg a2) => Write3(LogLevel.Error, format, a0, a1, a2);
        public static void Error(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3) => Write4(LogLevel.Error, format, a0, a1, a2, a3);
        public static void Error(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4) => Write5(LogLevel.Error, format, a0, a1, a2, a3, a4);
        public static void Error(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4, LogArg a5) => Write6(LogLevel.Error, format, a0, a1, a2, a3, a4, a5);
        public static void Error(string format, params LogArg[] args) => WriteArray(LogLevel.Error, format, args);

        #endregion

        #region Fatal

        public static void Fatal(string message) => Write0(LogLevel.Fatal, message);
        public static void Fatal(string format, LogArg a0) => Write1(LogLevel.Fatal, format, a0);
        public static void Fatal(string format, LogArg a0, LogArg a1) => Write2(LogLevel.Fatal, format, a0, a1);
        public static void Fatal(string format, LogArg a0, LogArg a1, LogArg a2) => Write3(LogLevel.Fatal, format, a0, a1, a2);
        public static void Fatal(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3) => Write4(LogLevel.Fatal, format, a0, a1, a2, a3);
        public static void Fatal(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4) => Write5(LogLevel.Fatal, format, a0, a1, a2, a3, a4);
        public static void Fatal(string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4, LogArg a5) => Write6(LogLevel.Fatal, format, a0, a1, a2, a3, a4, a5);
        public static void Fatal(string format, params LogArg[] args) => WriteArray(LogLevel.Fatal, format, args);

        #endregion

        #region Exception & Raw Write

        public static void Exception(Exception exception, string message = null)
        {
            if (exception == null)
            {
                if (!string.IsNullOrEmpty(message))
                {
                    Error(message);
                }
                return;
            }

            EnsureStartedIfNeeded();
            if (!LogHub.Default.IsEnabled(LogLevel.Error))
            {
                return;
            }

            string header = string.IsNullOrEmpty(message)
                ? exception.GetType().Name + ": " + exception.Message
                : message + " | " + exception.GetType().Name + ": " + exception.Message;

            LogHub.Default.WriteFormatted(LogLevel.Error, header, in LogArgPack.Empty, exception.ToString());
        }

        public static void Write(LogLevel level, string message, string stackTrace = null)
        {
            EnsureStartedIfNeeded();
            LogHub.Default.WriteFormatted(level, message, in LogArgPack.Empty, stackTrace);
        }

        #endregion

        private static void EnsureStartedIfNeeded()
        {
#if !UNITY_EDITOR
            if (!LogHub.Default.IsStarted && !LogHub.Default.IsDisposed)
            {
                EnsureRuntimeStartedHook?.Invoke();
            }
#endif
        }

        private static void Write0(LogLevel level, string message)
        {
            EnsureStartedIfNeeded();
            LogHub.Default.WriteFormatted(level, message, in LogArgPack.Empty);
        }

        private static void Write1(LogLevel level, string format, LogArg a0)
        {
            EnsureStartedIfNeeded();
            LogArgPack pack = new LogArgPack(a0);
            LogHub.Default.WriteFormatted(level, format, in pack);
        }

        private static void Write2(LogLevel level, string format, LogArg a0, LogArg a1)
        {
            EnsureStartedIfNeeded();
            LogArgPack pack = new LogArgPack(a0, a1);
            LogHub.Default.WriteFormatted(level, format, in pack);
        }

        private static void Write3(LogLevel level, string format, LogArg a0, LogArg a1, LogArg a2)
        {
            EnsureStartedIfNeeded();
            LogArgPack pack = new LogArgPack(a0, a1, a2);
            LogHub.Default.WriteFormatted(level, format, in pack);
        }

        private static void Write4(LogLevel level, string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3)
        {
            EnsureStartedIfNeeded();
            LogArgPack pack = new LogArgPack(a0, a1, a2, a3);
            LogHub.Default.WriteFormatted(level, format, in pack);
        }

        private static void Write5(LogLevel level, string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4)
        {
            EnsureStartedIfNeeded();
            LogArgPack pack = new LogArgPack(a0, a1, a2, a3, a4);
            LogHub.Default.WriteFormatted(level, format, in pack);
        }

        private static void Write6(LogLevel level, string format, LogArg a0, LogArg a1, LogArg a2, LogArg a3, LogArg a4, LogArg a5)
        {
            EnsureStartedIfNeeded();
            LogArgPack pack = new LogArgPack(a0, a1, a2, a3, a4, a5);
            LogHub.Default.WriteFormatted(level, format, in pack);
        }

        private static void WriteArray(LogLevel level, string format, LogArg[] args)
        {
            EnsureStartedIfNeeded();
            if (args == null || args.Length == 0)
            {
                LogHub.Default.WriteFormatted(level, format, in LogArgPack.Empty);
                return;
            }

            LogArgPack pack = new LogArgPack(args);
            LogHub.Default.WriteFormatted(level, format, in pack);
        }
    }
}
