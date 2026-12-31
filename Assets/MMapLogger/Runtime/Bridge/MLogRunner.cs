using System;
using UnityEngine;

namespace Nova.MLog
{
    /// <summary>
    /// 轻量隐藏运行时驱动组件：
    /// 1) 每帧在主线程同步 <see cref="Time.frameCount"/> 至无锁缓存，确保后台线程日志帧号安全；
    /// 2) 监听移动端切后台（<see cref="OnApplicationPause"/>）立即触发刷盘；
    /// 3) 全平台统一暗门呼出：屏幕右上角（100x100 px）2 秒内连续点击 5 次唤醒控制台；
    /// 4) 退出 PlayMode / Player 时协助收尾清理。
    /// </summary>
    internal sealed class MLogRunner : MonoBehaviour
    {
        private static MLogRunner _instance;
        internal Action OnRunnerDestroyed;
        internal Action OnBackdoorTriggered;
        internal bool BackdoorEnabled = true;

#if ENABLE_LEGACY_INPUT_MANAGER
        private const int BackdoorRequiredTaps = 5;
        private const float BackdoorWindowSeconds = 2.0f;
        private const float BackdoorCornerPixels = 100f;
        private int _cornerTapCount;
        private float _cornerTapWindowStart;
#endif

        public static MLogRunner EnsureCreated(Action onDestroyed, Action onBackdoorTriggered, bool backdoorEnabled)
        {
            if (_instance != null)
            {
                _instance.OnRunnerDestroyed = onDestroyed;
                _instance.OnBackdoorTriggered = onBackdoorTriggered;
                _instance.BackdoorEnabled = backdoorEnabled;
                return _instance;
            }

            GameObject go = new GameObject("[Nova.MLog.Runner]");
            go.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(go);
            _instance = go.AddComponent<MLogRunner>();
            _instance.OnRunnerDestroyed = onDestroyed;
            _instance.OnBackdoorTriggered = onBackdoorTriggered;
            _instance.BackdoorEnabled = backdoorEnabled;
            LogHub.Default.CachedFrameCount = Time.frameCount;
            return _instance;
        }

        public static void SetBackdoorEnabled(bool enabled)
        {
            if (_instance != null)
            {
                _instance.BackdoorEnabled = enabled;
            }
        }

        public static void DestroyIfExists()
        {
            if (_instance != null)
            {
                MLogRunner inst = _instance;
                _instance = null;
                inst.OnRunnerDestroyed = null;
                inst.OnBackdoorTriggered = null;
                if (inst.gameObject != null)
                {
                    Destroy(inst.gameObject);
                }
            }
        }

        private void Update()
        {
            LogHub.Default.CachedFrameCount = Time.frameCount;

            if (BackdoorEnabled && OnBackdoorTriggered != null && !MLogConsoleOverlay.IsExpanded)
            {
                CheckCornerTapBackdoor();
            }
        }

        private void CheckCornerTapBackdoor()
        {
#if ENABLE_LEGACY_INPUT_MANAGER
            // 全平台统一暗门（PC 鼠标点击 / 移动端触控点击）：屏幕右上角 100x100 px 内 2 秒连点 5 次
            if (!Input.GetMouseButtonDown(0))
            {
                return;
            }

            Vector3 pos = Input.mousePosition;
            if (pos.x >= Screen.width - BackdoorCornerPixels && pos.y >= Screen.height - BackdoorCornerPixels)
            {
                float now = Time.realtimeSinceStartup;
                if (_cornerTapCount == 0 || now - _cornerTapWindowStart > BackdoorWindowSeconds)
                {
                    _cornerTapWindowStart = now;
                    _cornerTapCount = 1;
                }
                else
                {
                    _cornerTapCount++;
                    if (_cornerTapCount >= BackdoorRequiredTaps)
                    {
                        _cornerTapCount = 0;
                        try
                        {
                            OnBackdoorTriggered?.Invoke();
                        }
                        catch
                        {
                        }
                    }
                }
            }
            else
            {
                _cornerTapCount = 0;
            }
#endif
        }

        private void OnApplicationPause(bool pauseStatus)
        {
            if (pauseStatus)
            {
                LogHub.Default.Flush();
            }
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(_instance, this))
            {
                _instance = null;
                Action cb = OnRunnerDestroyed;
                OnRunnerDestroyed = null;
                OnBackdoorTriggered = null;
                try
                {
                    cb?.Invoke();
                }
                catch
                {
                }
            }
        }
    }
}
