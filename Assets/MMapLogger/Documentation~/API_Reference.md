# Nova MMapLogger API 速查手册

> **适用版本**：`v1.0.1`（Unity 2022.3 LTS+，全面兼容 Mono / IL2CPP、`.NET Framework 4.x` / `.NET Standard 2.1`）  
> **命名空间约定**：核心静态入口位于 `Nova`（只需 `using Nova;`），配置/Sink/工具位于 `Nova.MLog`。

---

## 1. 基础日志输出（开箱即用，无需 Init）

```csharp
using Nova;

Log.Trace("Tick frame={0}", frame);
Log.Debug("[Net] Recv cmd={0}, len={1}", cmdId, len);
Log.Info("[Battle] Player {0} HP={1}/{2}", playerId, hp, maxHp);
Log.Warning("[Asset] Fallback texture: {0}", name);
Log.Error("[IO] Read failed: {0}", path);
Log.Fatal("[Boot] Fatal init error: {0}", errCode);
Log.Exception(ex, "[Boot] Unhandled exception");
```

* 提供 **0 ~ 6 个 `LogArg` 零装箱重载**（隐式支持 `bool`/`char`/`sbyte`/`byte`/`short`/`ushort`/`int`/`uint`/`long`/`ulong`/`float`/`double`/`string`），超过 6 个参数自动走 `params LogArg[]`；任意对象可通过 `LogArg.FromObject(obj)` 显式转换。
* **Editor 下**：不写任何磁盘文件，直接将原始格式化正文转发至 Unity Console。
* **Player 下**：自动在 `BeforeSceneLoad`（或更早首次调用时）启动双槽 MMap 落盘并自动接管 `Debug.Log` 与未捕获异常，统一落盘至 `<Application.persistentDataPath>/Logs`。

---

## 2. 配置定制与运行期热更新

```csharp
using Nova;
using Nova.MLog;

// 可在 BeforeSplashScreen 前置定制全部参数，也可在 Awake/运行期随时热修改动态参数
Log.ApplyConfig(new MLogConfig
{
    MinLevel = LogLevel.Info,
    StackTraceMinLevel = LogLevel.Error,      // Error/Fatal 自动附带调用栈，Info/Debug 保持零 GC
    MMapBufferSizeBytes = 256 * 1024,         // 单文件双槽总大小（64 KB ~ 4 MB）
    MaxLogFileBytes = 10L * 1024 * 1024,      // 单 .log 滚动切分阈值（默认 10 MB）
    MaxRetentionDays = 7,                     // 保留天数
    MaxRetentionFileCount = 50,               // 最大文件数
    MaxRetentionTotalBytes = 200L * 1024 * 1024,
    RingBufferMaxEntries = 16384,             // 主内存环条数
    RingBufferArenaBytes = 8 * 1024 * 1024,   // 主内存环字节池
    ErrorRingMaxEntries = 512,                // 独立 Error/Fatal 保护副环
    EnableConsoleOverlay = true,              // Release 默认 false
    EnableBackdoorGesture = true,             // 屏幕右上角 2 秒内连点 5 次唤醒控制台
});

// 快捷属性热修改
Log.MinLevel = LogLevel.Debug;
Log.StackTraceMinLevel = LogLevel.Warning;
```

---

## 3. 控制台显隐与自定义命令行（零反射）

```csharp
using Nova;

// 控制内置深色控制台显隐
Log.SetConsoleVisible(true);

// 注册无参 / 带参控制台命令（内置 help / clear / level / stacklevel / gc）
Log.RegisterCommand("godmode", "切换无敌模式", () => ToggleGodMode());
Log.RegisterCommand("spawn", "刷怪: spawn <name> <count>", args =>
{
    if (args.Length >= 2) Log.Info("Spawning {0} x{1}", args[0], args[1]);
});

// 主动执行或注销命令
Log.ExecuteCommand("spawn \"Boss Dragon\" 3");
Log.UnregisterCommand("godmode");
```

---

## 4. 现场排查工具与自定义 Sink 扩展

```csharp
using Nova;
using Nova.MLog;

// 强制刷盘 / 打开持久化日志目录（Windows 下高亮选中当前 .log）
Log.Flush();
Log.OpenLogDirectory();

// 共享只读一键导出近期日志 + system_info.txt 到单个 .zip
string zipPath = Log.ExportRecentLogsToZip();

// 挂载自定义扩展 Sink（如远端上报 / WebSocket 推流）
Log.AddSink(myCustomSink);
Log.RemoveSink(myCustomSink);
```
