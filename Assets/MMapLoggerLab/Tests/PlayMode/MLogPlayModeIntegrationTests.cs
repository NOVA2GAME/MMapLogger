using System.Collections;
using System.Collections.Generic;
using Nova;
using Nova.MLog;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace Nova.MLog.Tests.PlayMode
{
    public class MLogPlayModeIntegrationTests
    {
        [UnityTest]
        public IEnumerator UnityBridge_CapturesDebugLog_AndPreventsReentrancyDuplicate()
        {
            // 等待 BeforeSceneLoad 与首帧执行完毕
            yield return null;

            RingBufferSink ring = Log.RingBuffer;
            Assert.IsNotNull(ring, "RingBufferSink should be active in PlayMode.");

            ring.Clear();
            Log.ApplyConfig(new MLogConfig { MinLevel = LogLevel.Debug, EnableConsoleOverlay = false });

            // 1) 原生 Debug.Log 应被 UnityLogBridge 捕获进内存环
            Debug.Log("PM_UNITY_DEBUG_MARKER");

            // 2) Log.Info 在 Editor 下会转发至 Unity Console，同时不得触发 UnityLogBridge 二次回流重复计数
            Log.Info("PM_MMAPLOG_MARKER_{0}", 777);

            yield return null;

            List<RingEntryView> views = new List<RingEntryView>();
            ring.CopySnapshotHeaders(views, out _);

            int unityHits = 0;
            int mmapHits = 0;
            for (int i = 0; i < views.Count; i++)
            {
                if (ring.TryReadMessageText(views[i].SequenceId, out string msg))
                {
                    if (msg == "PM_UNITY_DEBUG_MARKER") unityHits++;
                    if (msg == "PM_MMAPLOG_MARKER_777") mmapHits++;
                }
            }

            Assert.AreEqual(1, unityHits, "Unity Debug.Log should be captured exactly once.");
            Assert.AreEqual(1, mmapHits, "Log.Info should appear exactly once without reentrancy duplication.");
        }

        [UnityTest]
        public IEnumerator ApplyConfig_HotUpdatesMinLevel_InPlayMode()
        {
            yield return null;

            RingBufferSink ring = Log.RingBuffer;
            Assert.IsNotNull(ring);
            ring.Clear();

            Log.ApplyConfig(new MLogConfig { MinLevel = LogLevel.Warning, EnableConsoleOverlay = false });
            Log.Info("FILTERED_OUT_INFO");
            Log.Warning("KEPT_WARNING");

            Log.ApplyConfig(new MLogConfig { MinLevel = LogLevel.Info, EnableConsoleOverlay = false });
            Log.Info("NOW_ALLOWED_INFO");

            yield return null;

            List<RingEntryView> views = new List<RingEntryView>();
            ring.CopySnapshotHeaders(views, out _);

            bool foundFiltered = false;
            bool foundWarn = false;
            bool foundAllowed = false;
            for (int i = 0; i < views.Count; i++)
            {
                if (ring.TryReadMessageText(views[i].SequenceId, out string msg))
                {
                    if (msg == "FILTERED_OUT_INFO") foundFiltered = true;
                    if (msg == "KEPT_WARNING") foundWarn = true;
                    if (msg == "NOW_ALLOWED_INFO") foundAllowed = true;
                }
            }

            Assert.IsFalse(foundFiltered);
            Assert.IsTrue(foundWarn);
            Assert.IsTrue(foundAllowed);
        }
    }
}
