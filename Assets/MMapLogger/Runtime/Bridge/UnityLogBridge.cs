using System;
using System.Threading.Tasks;
using UnityEngine;

namespace Nova.MLog
{
    /// <summary>
    /// Unity 日志与全局异常桥接器：
    /// 无侵入捕获存量 <see cref="Debug.Log"/> 系列输出、<see cref="AppDomain.UnhandledException"/>
    /// 与 <see cref="TaskScheduler.UnobservedTaskException"/>，并通过防递归守卫拦截回流。
    /// </summary>
    internal sealed class UnityLogBridge
    {
        private readonly object _sync = new object();
        private LogHub _hub;
        private Action _onQuitting;
        private bool _attached;

        public bool IsAttached
        {
            get
            {
                lock (_sync)
                {
                    return _attached;
                }
            }
        }

        public void Attach(LogHub hub, Action onQuitting = null)
        {
            if (hub == null) return;
            lock (_sync)
            {
                if (_attached)
                {
                    _hub = hub;
                    _onQuitting = onQuitting;
                    return;
                }

                _hub = hub;
                _onQuitting = onQuitting;
                Application.logMessageReceivedThreaded += OnUnityLogMessageReceived;
                AppDomain.CurrentDomain.UnhandledException += OnUnhandledException;
                TaskScheduler.UnobservedTaskException += OnUnobservedTaskException;
                Application.quitting += OnApplicationQuitting;
                _attached = true;
            }
        }

        public void Detach()
        {
            lock (_sync)
            {
                if (!_attached)
                {
                    return;
                }

                Application.logMessageReceivedThreaded -= OnUnityLogMessageReceived;
                AppDomain.CurrentDomain.UnhandledException -= OnUnhandledException;
                TaskScheduler.UnobservedTaskException -= OnUnobservedTaskException;
                Application.quitting -= OnApplicationQuitting;
                _hub = null;
                _onQuitting = null;
                _attached = false;
            }
        }

        internal static LogLevel MapUnityLogType(LogType type)
        {
            switch (type)
            {
                case LogType.Warning:
                    return LogLevel.Warning;
                case LogType.Assert:
                case LogType.Error:
                case LogType.Exception:
                    return LogLevel.Error;
                default:
                    return LogLevel.Info;
            }
        }

        private void OnUnityLogMessageReceived(string condition, string stackTrace, LogType type)
        {
            if (LogHub.IsReentering)
            {
                return;
            }

            LogHub hub = _hub;
            if (hub == null)
            {
                return;
            }

            LogLevel level = MapUnityLogType(type);
            // 按统一的 StackTraceMinLevel 决定是否保留 Unity 堆栈（默认 Error 及以上保留，可动态调低至 Warning/Info）
            string stack = hub.ShouldCaptureStackTrace(level) ? stackTrace : null;
            hub.WriteFromUnityBridge(level, condition, stack);
        }

        private void OnUnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            LogHub hub = _hub;
            if (hub == null)
            {
                return;
            }

            string msg = e.ExceptionObject is Exception ex
                ? "[UnhandledException] " + ex.GetType().Name + ": " + ex.Message
                : "[UnhandledException] " + (e.ExceptionObject != null ? e.ExceptionObject.ToString() : "Unknown");
            string stack = e.ExceptionObject is Exception ex2 ? ex2.ToString() : null;

            hub.WriteFromUnityBridge(LogLevel.Fatal, msg, stack);
            hub.Flush();
        }

        private void OnUnobservedTaskException(object sender, UnobservedTaskExceptionEventArgs e)
        {
            LogHub hub = _hub;
            if (hub == null || e.Exception == null)
            {
                return;
            }

            string msg = "[UnobservedTaskException] " + e.Exception.GetType().Name + ": " + e.Exception.Message;
            hub.WriteFromUnityBridge(LogLevel.Error, msg, e.Exception.ToString());
            hub.Flush();
        }

        private void OnApplicationQuitting()
        {
            Action quitting = _onQuitting;
            try
            {
                quitting?.Invoke();
            }
            catch
            {
            }
        }
    }
}
