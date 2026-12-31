using System;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Threading;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Nova.MLog
{
    /// <summary>
    /// 日志中央调度器：负责级别过滤、时间/帧号/线程上下文采集、防递归守卫与无锁 Sink 分发。
    /// 支持独立实例化以便单元测试隔离，同时维护全局默认单例 <see cref="Default"/>。
    /// </summary>
    internal sealed unsafe class LogHub : IDisposable
    {
        public static readonly LogHub Default = new LogHub(isDefaultInstance: true);

        [ThreadStatic]
        private static int _reentrancyDepth;

        [ThreadStatic]
        internal static int CommandExecutionDepth;

        private readonly object _lifecycleLock = new object();
        private readonly bool _isDefaultInstance;

        private MLogConfig _config = new MLogConfig().CloneAndClamp();
        private volatile int _minLevel;
        private volatile int _stackTraceMinLevel;
        private volatile int _cachedFrameCount;
        private volatile ILogSink[] _sinks = Array.Empty<ILogSink>();
        private volatile bool _isStarted;
        private volatile bool _isDisposed;

        private RingBufferSink _ringBufferSink;
        private ILogPlatform _platform;
        private string _logDirectory = string.Empty;
        private Func<string> _currentLogFilePathProvider;
        private Action<MLogConfig> _onDynamicConfigApplied;
        private Action<bool> _onConsoleVisibilityRequested;

        public LogHub(bool isDefaultInstance = false)
        {
            _isDefaultInstance = isDefaultInstance;
            _minLevel = (int)_config.MinLevel;
            _stackTraceMinLevel = (int)_config.StackTraceMinLevel;
            _platform = CreateDefaultPlatform();
        }

        public bool IsStarted => _isStarted;
        public bool IsDisposed => _isDisposed;
        public MLogConfig ConfigSnapshot
        {
            get
            {
                lock (_lifecycleLock)
                {
                    return _config.Clone();
                }
            }
        }

        public LogLevel MinLevel
        {
            get => (LogLevel)_minLevel;
            set => _minLevel = (int)(value > LogLevel.Off ? LogLevel.Off : value);
        }

        public LogLevel StackTraceMinLevel
        {
            get => (LogLevel)_stackTraceMinLevel;
            set => _stackTraceMinLevel = (int)(value > LogLevel.Off ? LogLevel.Off : value);
        }

        public bool ShouldCaptureStackTrace(LogLevel level)
        {
            return (int)level >= _stackTraceMinLevel && _stackTraceMinLevel < (int)LogLevel.Off;
        }

        public int CachedFrameCount
        {
            get => _cachedFrameCount;
            set => _cachedFrameCount = value;
        }

        public RingBufferSink RingBuffer => _ringBufferSink;

        public string LogDirectory
        {
            get
            {
                if (!string.IsNullOrEmpty(_logDirectory))
                {
                    return _logDirectory;
                }

                return _platform != null ? _platform.GetLogDirectory() : string.Empty;
            }
        }

        public string CurrentLogFilePath => _currentLogFilePathProvider != null ? _currentLogFilePathProvider() : string.Empty;

        internal ILogPlatform Platform
        {
            get => _platform;
            set => _platform = value ?? CreateDefaultPlatform();
        }

        internal static bool IsReentering => _reentrancyDepth > 0;

        public bool IsEnabled(LogLevel level)
        {
            return (int)level >= _minLevel && level < LogLevel.Off;
        }

        /// <summary>
        /// 应用配置：启动前作为初始配置保存并立即同步 MinLevel；启动后热更新动态参数。
        /// </summary>
        public void ApplyConfig(MLogConfig config)
        {
            if (config == null)
            {
                return;
            }

            MLogConfig clamped = config.CloneAndClamp();
            Action<MLogConfig> dynamicCallback;
            Action<bool> consoleCallback;
            bool started;

            lock (_lifecycleLock)
            {
                _config = clamped;
                _minLevel = (int)clamped.MinLevel;
                _stackTraceMinLevel = (int)clamped.StackTraceMinLevel;
                started = _isStarted;
                dynamicCallback = _onDynamicConfigApplied;
                consoleCallback = _onConsoleVisibilityRequested;
            }

            if (started)
            {
                try
                {
                    dynamicCallback?.Invoke(clamped);
                }
                catch
                {
                    // 配置热更新回调异常绝不影响宿主
                }

                try
                {
                    consoleCallback?.Invoke(clamped.EnableConsoleOverlay);
                }
                catch
                {
                }
            }
        }

        /// <summary>
        /// 标记运行时管线启动并注册内置 Sink（由自动引导器或单元测试显式调用）。
        /// </summary>
        internal void StartWithSinks(
            string logDirectory,
            RingBufferSink ringBufferSink,
            ILogSink[] initialSinks,
            Func<string> currentLogFilePathProvider = null,
            Action<MLogConfig> onDynamicConfigApplied = null)
        {
            lock (_lifecycleLock)
            {
                if (_isStarted)
                {
                    return;
                }

                _isDisposed = false;
                _logDirectory = logDirectory ?? string.Empty;
                _ringBufferSink = ringBufferSink;
                _currentLogFilePathProvider = currentLogFilePathProvider;
                _onDynamicConfigApplied = onDynamicConfigApplied;

                // 合并在启动前通过 AddSink 提前注册的外部自定义 Sink
                ILogSink[] preExisting = _sinks;
                int initCount = initialSinks != null ? initialSinks.Length : 0;
                int mergedCount = initCount + preExisting.Length;
                if (mergedCount > 0)
                {
                    ILogSink[] merged = new ILogSink[mergedCount];
                    int idx = 0;
                    if (initialSinks != null)
                    {
                        for (int i = 0; i < initialSinks.Length; i++)
                        {
                            if (initialSinks[i] != null)
                            {
                                merged[idx++] = initialSinks[i];
                            }
                        }
                    }

                    for (int i = 0; i < preExisting.Length; i++)
                    {
                        if (preExisting[i] != null && !ContainsRef(merged, idx, preExisting[i]))
                        {
                            merged[idx++] = preExisting[i];
                        }
                    }

                    if (idx != merged.Length)
                    {
                        Array.Resize(ref merged, idx);
                    }

                    _sinks = merged;
                }

                _isStarted = true;
            }
        }

        internal void SetConsoleVisibilityHandler(Action<bool> handler)
        {
            lock (_lifecycleLock)
            {
                _onConsoleVisibilityRequested = handler;
            }
        }

        public void RequestConsoleVisible(bool visible)
        {
            Action<bool> handler;
            lock (_lifecycleLock)
            {
                _config.EnableConsoleOverlay = visible;
                handler = _onConsoleVisibilityRequested;
            }

            try
            {
                handler?.Invoke(visible);
            }
            catch
            {
            }
        }

        public void AddSink(ILogSink sink)
        {
            if (sink == null) return;
            lock (_lifecycleLock)
            {
                ILogSink[] current = _sinks;
                if (ContainsRef(current, current.Length, sink))
                {
                    return;
                }

                ILogSink[] next = new ILogSink[current.Length + 1];
                Array.Copy(current, next, current.Length);
                next[current.Length] = sink;
                _sinks = next;
            }
        }

        public bool RemoveSink(ILogSink sink)
        {
            if (sink == null) return false;
            lock (_lifecycleLock)
            {
                ILogSink[] current = _sinks;
                int found = -1;
                for (int i = 0; i < current.Length; i++)
                {
                    if (ReferenceEquals(current[i], sink))
                    {
                        found = i;
                        break;
                    }
                }

                if (found < 0)
                {
                    return false;
                }

                if (current.Length == 1)
                {
                    _sinks = Array.Empty<ILogSink>();
                    return true;
                }

                ILogSink[] next = new ILogSink[current.Length - 1];
                if (found > 0)
                {
                    Array.Copy(current, 0, next, 0, found);
                }

                if (found < current.Length - 1)
                {
                    Array.Copy(current, found + 1, next, found, current.Length - found - 1);
                }

                _sinks = next;
                return true;
            }
        }

        /// <summary>
        /// 业务层通过 <see cref="Log"/> 调用的核心格式化写入入口。
        /// </summary>
        public void WriteFormatted(LogLevel level, string messageOrFormat, in LogArgPack args, string stackTrace = null)
        {
            bool inCommand = CommandExecutionDepth > 0;
            // 命令执行期间的普通输出标记为 Cmd 且不受 MinLevel 过滤，确保输入命令总能看到回显与结果；
            // 命令内抛出的 Error/Fatal/Exception 保持红色 Error/Fatal 级别以醒目告警。
            bool isCommandEntry = inCommand && level < LogLevel.Error;

            if (!inCommand && !IsEnabled(level))
            {
                return;
            }

            if (_reentrancyDepth > 0)
            {
                return;
            }

            _reentrancyDepth++;
            try
            {
                Utf8LogFormatter formatter = Utf8LogFormatter.ThreadLocal;

                // 若未显式传入堆栈且当前级别达到 StackTraceMinLevel，自动采集调用堆栈（剥离内部框架帧）
                string effectiveStack = stackTrace;
#if UNITY_EDITOR
                bool autoCapturedStack = false;
#endif
                if (string.IsNullOrEmpty(effectiveStack) && ShouldCaptureStackTrace(level))
                {
                    effectiveStack = CaptureCallerStackTrace();
#if UNITY_EDITOR
                    autoCapturedStack = true;
#endif
                }

#if UNITY_EDITOR
                // 默认单例在 Editor 下不写文件，直接将原始格式化正文转发至 Unity Console
                if (_isDefaultInstance)
                {
                    string rawMsg = formatter.FormatRawMessageOnly(messageOrFormat, in args);
                    // 若是显式传入的异常堆栈（如 Log.Exception）则附带输出；自动采集的堆栈不重复拼入 Unity Console（Console 自带可点击堆栈）
                    if (!autoCapturedStack && !string.IsNullOrEmpty(effectiveStack))
                    {
                        rawMsg = string.IsNullOrEmpty(rawMsg) ? effectiveStack : rawMsg + "\n" + effectiveStack;
                    }

                    ForwardToUnityConsole(level, rawMsg);

                    // 若 Editor PlayMode 开启了纯内存 RingBufferSink / 外部 Sink，仍同步分发完整堆栈（零磁盘 I/O）
                    ILogSink[] editorSinks = _sinks;
                    if (editorSinks.Length > 0)
                    {
                        DispatchFormattedToSinks(formatter, editorSinks, level, messageOrFormat, in args, effectiveStack, isCommandEntry);
                    }

                    return;
                }
#endif

                ILogSink[] sinks = _sinks;
                if (sinks.Length == 0)
                {
                    return;
                }

                DispatchFormattedToSinks(formatter, sinks, level, messageOrFormat, in args, effectiveStack, isCommandEntry);
            }
            finally
            {
                _reentrancyDepth--;
            }
        }

        /// <summary>
        /// 由 <c>UnityLogBridge</c> 回调的原始日志入口（不反向写回 Unity Console，避免递归）。
        /// </summary>
        public void WriteFromUnityBridge(LogLevel level, string message, string stackTrace)
        {
            if (!IsEnabled(level))
            {
                return;
            }

            if (_reentrancyDepth > 0)
            {
                return;
            }

            ILogSink[] sinks = _sinks;
            if (sinks.Length == 0)
            {
                return;
            }

            _reentrancyDepth++;
            try
            {
                Utf8LogFormatter formatter = Utf8LogFormatter.ThreadLocal;
                DispatchFormattedToSinks(formatter, sinks, level, message, in LogArgPack.Empty, stackTrace);
            }
            finally
            {
                _reentrancyDepth--;
            }
        }

        private void DispatchFormattedToSinks(
            Utf8LogFormatter formatter,
            ILogSink[] sinks,
            LogLevel level,
            string messageOrFormat,
            in LogArgPack args,
            string stackTrace,
            bool isCommand = false)
        {
            DateTime utcNow = DateTime.UtcNow;
            DateTime localNow = utcNow.ToLocalTime();
            int frame = _cachedFrameCount;
            int threadId = Environment.CurrentManagedThreadId;

            formatter.FormatRecord(
                utcNow.Ticks,
                localNow.Ticks,
                frame,
                threadId,
                level,
                messageOrFormat,
                in args,
                stackTrace,
                out int msgOffset,
                out int msgLen,
                out int stackOffset,
                out int stackLen,
                out ulong collapseHash64,
                isCommand);

            Utf8BufferWriter writer = formatter.Writer;
            fixed (byte* pBase = writer.Buffer)
            {
                LogRecord record = new LogRecord(
                    utcNow.Ticks,
                    frame,
                    threadId,
                    level,
                    pBase,
                    writer.Length,
                    msgLen > 0 ? pBase + msgOffset : null,
                    msgLen,
                    stackLen > 0 ? pBase + stackOffset : null,
                    stackLen,
                    collapseHash64,
                    isCommand);

                for (int i = 0; i < sinks.Length; i++)
                {
                    try
                    {
                        sinks[i].Write(in record);
                    }
                    catch
                    {
                        // 单个 Sink 故障严格隔离，绝不影响其他 Sink 与宿主程序
                    }
                }
            }
        }

        internal void ResetForDomainReload()
        {
            lock (_lifecycleLock)
            {
                if (!_isStarted)
                {
                    _isDisposed = false;
                }
            }
        }

        public void Flush()
        {
            ILogSink[] sinks = _sinks;
            for (int i = 0; i < sinks.Length; i++)
            {
                try
                {
                    sinks[i].Flush();
                }
                catch
                {
                }
            }
        }

        public void Shutdown()
        {
            ILogSink[] toDispose;
            lock (_lifecycleLock)
            {
                toDispose = _sinks;
                _sinks = Array.Empty<ILogSink>();
                _ringBufferSink = null;
                _currentLogFilePathProvider = null;
                _onDynamicConfigApplied = null;
                _onConsoleVisibilityRequested = null;
                _logDirectory = string.Empty;
                _isStarted = false;
                _isDisposed = true;
            }

            for (int i = 0; i < toDispose.Length; i++)
            {
                try
                {
                    toDispose[i].Flush();
                }
                catch
                {
                }

                try
                {
                    toDispose[i].Dispose();
                }
                catch
                {
                }
            }
        }

        public void Dispose()
        {
            Shutdown();
        }

        private static string CaptureCallerStackTrace()
        {
            try
            {
                StackTrace trace = new StackTrace(2, true);
                StackFrame[] frames = trace.GetFrames();
                if (frames == null || frames.Length == 0)
                {
                    return StackTraceUtility.ExtractStackTrace();
                }

                StringBuilder sb = new StringBuilder(512);
                for (int i = 0; i < frames.Length; i++)
                {
                    StackFrame frame = frames[i];
                    MethodBase method = frame.GetMethod();
                    if (method == null)
                    {
                        continue;
                    }

                    Type declType = method.DeclaringType;
                    // 跳过 Nova.Log / Nova.MLog.LogHub 内部封装帧，让首行直指业务调用处
                    if (declType == typeof(Log) || declType == typeof(LogHub))
                    {
                        continue;
                    }

                    if (sb.Length > 0)
                    {
                        sb.Append('\n');
                    }

                    sb.Append("  at ");
                    if (declType != null)
                    {
                        sb.Append(declType.FullName);
                        sb.Append('.');
                    }

                    sb.Append(method.Name);
                    sb.Append("()");

                    string fileName = frame.GetFileName();
                    if (!string.IsNullOrEmpty(fileName))
                    {
                        int line = frame.GetFileLineNumber();
                        sb.Append(" (at ");
                        sb.Append(fileName);
                        if (line > 0)
                        {
                            sb.Append(':');
                            sb.Append(line);
                        }
                        sb.Append(')');
                    }
                }

                return sb.Length > 0 ? sb.ToString() : null;
            }
            catch
            {
                try
                {
                    return StackTraceUtility.ExtractStackTrace();
                }
                catch
                {
                    return null;
                }
            }
        }

        private static void ForwardToUnityConsole(LogLevel level, string message)
        {
            switch (level)
            {
                case LogLevel.Warning:
                    Debug.LogWarning(message);
                    break;
                case LogLevel.Error:
                case LogLevel.Fatal:
                    Debug.LogError(message);
                    break;
                default:
                    Debug.Log(message);
                    break;
            }
        }

        private static bool ContainsRef(ILogSink[] array, int count, ILogSink target)
        {
            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(array[i], target))
                {
                    return true;
                }
            }

            return false;
        }

        private static ILogPlatform CreateDefaultPlatform()
        {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
            return new WindowsLogPlatform();
#else
            return new DefaultLogPlatform();
#endif
        }
    }
}
