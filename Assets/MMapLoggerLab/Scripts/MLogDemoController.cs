using System;
using System.Threading;
using Nova;
using Nova.MLog;
using UnityEngine;

namespace Nova.MLog.Lab
{
    /// <summary>
    /// 演示与压测验证组件：挂载到场景物体后提供快捷按钮验证各级日志、存量 Debug.Log、
    /// 后台线程日志、千条压测、崩溃模拟与现场导出能力。
    /// </summary>
    public sealed class MLogDemoController : MonoBehaviour
    {
        private int _counter;

        private void Start()
        {
            Log.ApplyConfig(new MLogConfig
            {
                MinLevel = LogLevel.Trace,
                EnableConsoleOverlay = true,
            });

            // 注册一条示例自定义命令（在控制台底部输入 "echo hello 123" 即可体验）
            Log.RegisterCommand("echo", "示例命令: echo <text...>", args =>
            {
                Log.Info("[DemoCmd] {0}", args.Length > 0 ? string.Join(" ", args) : "(empty)");
            });

            Log.Info("[Demo] MLogDemoController ready. LogDirectory={0}", Log.LogDirectory);
            Debug.Log("[Demo] Legacy Debug.Log captured automatically in Player & previewed in Editor.");
        }

        private void OnGUI()
        {
            GUILayout.BeginArea(new Rect(14f, 44f, 230f, 340f), "MMapLogger Demo", GUI.skin.window);

            if (GUILayout.Button("Log Info / Warn / Error"))
            {
                int id = ++_counter;
                Log.Trace("[Demo] Trace seq={0}", id);
                Log.Debug("[Demo] Debug seq={0} pi={1}", id, 3.14159f);
                Log.Info("[Demo] Player {0} logged in (ok={1})", id, true);
                Log.Warning("[Demo] Simulated warning #{0}", id);
                Log.Error("[Demo] Simulated error #{0}", id);
                Log.Fatal("[Demo] Simulated fatal #{0}", id);
            }

            if (GUILayout.Button("Emit Legacy Debug.Log"))
            {
                Debug.Log("[Legacy] UnityEngine.Debug.Log #" + (++_counter));
                Debug.LogWarning("[Legacy] UnityEngine.Debug.LogWarning #" + _counter);
            }

            if (GUILayout.Button("Emit Exception"))
            {
                try
                {
                    throw new InvalidOperationException("Simulated business exception #" + (++_counter));
                }
                catch (Exception ex)
                {
                    Log.Exception(ex, "[Demo] Caught exception");
                }
            }

            if (GUILayout.Button("Burst 1000 Logs (Multi-Thread)"))
            {
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    for (int i = 0; i < 1000; i++)
                    {
                        Log.Info("[Stress] Worker log #{0} tid={1}", i, Environment.CurrentManagedThreadId);
                    }
                });
            }

            if (GUILayout.Button("Toggle Console Overlay"))
            {
                Log.SetConsoleVisible(!Log.IsConsoleVisible);
            }

            if (GUILayout.Button("Open Log Directory"))
            {
                Log.OpenLogDirectory();
            }

            if (GUILayout.Button("Export Recent Logs Zip"))
            {
                string zip = Log.ExportRecentLogsToZip();
                Log.Info("[Demo] Zip exported: {0}", zip);
            }

            if (GUILayout.Button("Force Flush"))
            {
                Log.Flush();
            }

            GUILayout.EndArea();
        }
    }
}
