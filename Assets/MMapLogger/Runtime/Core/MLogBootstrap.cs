using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace Nova.MLog
{
    /// <summary>
    /// 零初始化自动引导器：
    /// - Player（!UNITY_EDITOR）在 BeforeSceneLoad（或更早首次写日志时）自动启动 MMap 落盘、UnityLogBridge 接管与内存环；
    /// - Editor（UNITY_EDITOR）绝不写任何磁盘文件，PlayMode 仅按需初始化纯内存 RingBufferSink 与控制台预览。
    /// </summary>
    internal static class MLogBootstrap
    {
        private static readonly object BootLock = new object();
        private static readonly UnityLogBridge Bridge = new UnityLogBridge();

        private static int _mainThreadId;
        private static string _cachedSystemInfoReport = string.Empty;

        internal static Action<RingBufferSink, bool> EnsureConsoleOverlayHook;
        internal static Action DestroyConsoleOverlayHook;

        static MLogBootstrap()
        {
            RegisterStaticHooks();
        }

        private static void RegisterStaticHooks()
        {
            Log.EnsureRuntimeStartedHook = EnsureRuntimeStarted;
            Log.ShutdownHook = ShutdownRuntime;
            Log.ExportRecentLogsHook = (outputZipPath, maxFiles) =>
                LogExportUtility.ExportRecentLogsToZip(
                    Log.LogDirectory,
                    outputZipPath,
                    maxFiles,
                    CaptureSystemInfoReportSafe());
            EnsureConsoleOverlayHook = MLogConsoleOverlay.Attach;
            DestroyConsoleOverlayHook = MLogConsoleOverlay.DetachAndDestroy;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void OnSubsystemRegistration()
        {
            // 适配 Editor 关闭 Domain Reload：每次进入 PlayMode 复位静态钩子并确保干净状态
            _mainThreadId = Environment.CurrentManagedThreadId;
            RegisterStaticHooks();
            Bridge.Detach();
            LogHub.Default.ResetForDomainReload();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void OnBeforeSceneLoad()
        {
            _mainThreadId = Environment.CurrentManagedThreadId;
            EnsureRuntimeStarted();
        }

        /// <summary>
        /// 线程安全获取当前系统环境纯文本报告（主线程实时采集并刷新缓存，子线程安全返回最新缓存）。
        /// </summary>
        internal static string CaptureSystemInfoReportSafe()
        {
            if (_mainThreadId == 0 || Environment.CurrentManagedThreadId == _mainThreadId)
            {
                try
                {
                    string fresh = SystemEnvironmentSnapshot.Capture().ToPlainTextReport();
                    _cachedSystemInfoReport = fresh;
                    return fresh;
                }
                catch
                {
                }
            }

            return _cachedSystemInfoReport ?? string.Empty;
        }

        internal static void EnsureRuntimeStarted()
        {
            if (LogHub.Default.IsStarted)
            {
                return;
            }

            lock (BootLock)
            {
                if (LogHub.Default.IsStarted)
                {
                    return;
                }

                RegisterStaticHooks();
                MLogConfig cfg = LogHub.Default.ConfigSnapshot.CloneAndClamp();
                ILogPlatform platform = LogHub.Default.Platform;
                string logDir = platform != null ? platform.GetLogDirectory() : string.Empty;

                RingBufferSink ringSink = cfg.EnableRingBufferSink
                    ? new RingBufferSink(
                        cfg.RingBufferMaxEntries,
                        cfg.RingBufferArenaBytes,
                        cfg.ErrorRingMaxEntries,
                        cfg.ErrorRingArenaBytes)
                    : null;

                List<ILogSink> sinks = new List<ILogSink>(2);
                if (ringSink != null)
                {
                    sinks.Add(ringSink);
                }

                Func<string> currentLogPathProvider = null;
                Action<MLogConfig> fileDynamicHandler = null;
                bool fellBack = false;

#if !UNITY_EDITOR
                // 仅在真实运行 Player 启用磁盘 MMap 落盘（Editor 不写文件）
                if (!string.IsNullOrEmpty(logDir))
                {
                    string appKey = string.IsNullOrEmpty(Application.productName)
                        ? "UnityApp"
                        : Application.productName;

                    ILogSink fileSink = MMapFileSink.CreateOrFallback(
                        logDir,
                        cfg,
                        platform,
                        appKey,
                        out currentLogPathProvider,
                        out fileDynamicHandler,
                        out fellBack);

                    if (fileSink != null)
                    {
                        sinks.Add(fileSink);
                    }
                }
#endif

                Action<MLogConfig> dynamicConfigHandler = updatedCfg =>
                {
                    fileDynamicHandler?.Invoke(updatedCfg);
                    MLogRunner.SetBackdoorEnabled(updatedCfg.EnableBackdoorGesture);
                };

                LogHub.Default.StartWithSinks(
                    logDir,
                    ringSink,
                    sinks.ToArray(),
                    currentLogPathProvider,
                    dynamicConfigHandler);

                if (fellBack)
                {
                    LogHub.Default.WriteFromUnityBridge(
                        LogLevel.Warning,
                        "[Nova.MLog] MemoryMappedFile unavailable on current environment; fell back to FileStreamFallbackSink.",
                        null);
                }

                // Player 始终自动接管存量 Debug.Log 与全局异常；
                // Editor 下若启用了纯内存 RingBufferSink 则同步捕获供游戏内控制台预览（零磁盘 I/O）
#if !UNITY_EDITOR
                Bridge.Attach(LogHub.Default, ShutdownRuntime);
#else
                if (ringSink != null)
                {
                    Bridge.Attach(LogHub.Default, ShutdownRuntime);
                }
#endif

                if (Application.isPlaying)
                {
                    // 在主线程预先缓存一份系统环境报告，供后台线程导出 Zip 时安全使用
                    CaptureSystemInfoReportSafe();

                    MLogRunner.EnsureCreated(
                        ShutdownRuntime,
                        HandleBackdoorTriggered,
                        cfg.EnableBackdoorGesture);

                    if (ringSink != null)
                    {
                        EnsureConsoleOverlayHook?.Invoke(ringSink, cfg.EnableConsoleOverlay);
                    }
                }
            }
        }

        private static void HandleBackdoorTriggered()
        {
            if (MLogConsoleOverlay.IsExpanded)
            {
                MLogConsoleOverlay.SetExpanded(false);
            }
            else
            {
                MLogConsoleOverlay.SetExpanded(true);
            }
        }

        internal static void ShutdownRuntime()
        {
            lock (BootLock)
            {
                Bridge.Detach();
                try
                {
                    DestroyConsoleOverlayHook?.Invoke();
                }
                catch
                {
                }

                MLogRunner.DestroyIfExists();
                LogHub.Default.Shutdown();
            }
        }
    }
}
