# Nova MMapLogger

面向 Unity 2022.3 LTS+（全面兼容 `Mono` / `IL2CPP`、`.NET Framework 4.x` / `.NET Standard 2.1`）的轻量级、零外部依赖、高性能、崩溃安全且自带深色 DevTools 运行时控制台的日志基础设施。

## 命名空间约定

- **核心入口 API**：`Nova`（`Log`、`LogLevel`、`LogArg` — 业务层仅需 `using Nova;` 即可调用）
- **配置与扩展**：`Nova.MLog`（`MLogConfig`、`ILogSink`、`LogRecord`、`RingBufferSink`、`RingEntryView`、`LogLevelCounts`）

## 核心特性

- **零初始化开箱即用**：无需调用 `Init()`；Editor 下自动将原始格式化正文转发至 Unity Console（不写磁盘文件），Player 下自动开启 `Debug.Log` / 未捕获异常接管与双槽 MMap 落盘。支持在任意时机调用 `Log.ApplyConfig(config)` 前置定制或后置热修改参数。
- **全环境广覆盖、零外部 DLL 依赖**：主干基于 `.NET Framework 4.x` 与 `.NET Standard 2.1` 公共原生 BCL 实现，Windows 平台原生 Win32 封装全面兼容 Mono 与 IL2CPP。
- **零 GC 格式化与双环内存缓冲**：非泛型 `LogArg` 值类型联合体 + `[ThreadStatic]` UTF-8 格式化缓冲 + `RingBufferSink`（默认 `16,384` 条 / `8 MB` 主环 + `512` 条独立 `Error / Fatal` 保护副环），高频 `Info` 热路径 0 字节分配且永不冲走早期报错；支持 `StackTraceMinLevel` 按级自动采集并剥离框架内部帧的调用堆栈。
- **单文件双槽 Ping-Pong MMap 崩溃安全落盘**：全平台固定持久化目录 `<Application.persistentDataPath>/Logs`，支持明文 UTF-8 滚动归档、Windows Win32 `CreateMutexW` 双开隔离、启动独占探测自愈、三上限历史清理、MMap 异常自动降级以及共享只读一键 Zip 导出（自动附带 `system_info.txt` 硬件环境报告）。
- **内置深色 DevTools 运行时控制台**：纯代码 9-Slice 圆角 IMGUI（零 Prefab / 字体 / Canvas 依赖，关闭态零开销），内置 **`Console`**（全称级别筛选 + 独立紫色 `Cmd` 胶囊、搜索/正则、折叠去重、虚拟滚动、`Locate` 上下文定位、零反射命令行）与 **`System Info`**（静态硬件快照 + 动态内存/场景/时长/网络 1 秒局部刷新）双页签；支持 `-` 最小化回胶囊、`×` 彻底关闭与全平台**右上角 2 秒 5 连点暗门唤醒**。

## 安装方式（UPM via Git）

本仓库纯净插件包位于子目录 `Assets/MMapLogger`，通过 Unity Package Manager（`Add package from git URL...`）按包安装，不会引入仓库内的测试与演示工程（`Assets/MMapLoggerLab`）：

```text
https://github.com/NOVA2GAME/MMapLogger.git?path=/Assets/MMapLogger
```

或直接在目标工程 `Packages/manifest.json` 中添加：

```json
{
  "dependencies": {
    "cn.nova2.mlog": "https://github.com/NOVA2GAME/MMapLogger.git?path=/Assets/MMapLogger#v1.0.0"
  }
}
```

## 快速开始

```csharp
using Nova;
using Nova.MLog;

// 开箱即用（无需 Init）
Log.Info("[Net] Connected to {0}:{1}", host, port);
Log.Warning("[Asset] Fallback texture: {0}", texName);
Log.Error("[IO] Failed with code={0}", errCode);
Log.Exception(ex, "[Boot] Unexpected error");

// 可选：任意时机前置定制或运行期热修改配置
Log.ApplyConfig(new MLogConfig
{
    MinLevel = LogLevel.Info,
    StackTraceMinLevel = LogLevel.Error,
    EnableConsoleOverlay = true,
});

// 注册零反射控制台命令
Log.RegisterCommand("echo", "回显测试", args => Log.Info(string.Join(" ", args)));

// 现场排查工具
Log.OpenLogDirectory();
string zipPath = Log.ExportRecentLogsToZip();
```

详细 API 说明请查阅 [API_Reference.md](Assets/MMapLogger/Documentation~/API_Reference.md)。

## 工程结构

- `Assets/MMapLogger/`：纯净 UPM 插件包（`cn.nova2.mlog` v1.0.0，程序集 `Nova.MMapLogger` / `Nova.MMapLogger.Editor`）。
- `Assets/MMapLoggerLab/`：独立验证工程、演示脚本、Windows 双开构建辅助与 EditMode / PlayMode 自动化测试套件（不随 UPM 包导出）。
- `Tools/`：严格 `-warnaserror+` 全矩阵编译契约与自动化测试脚本（`Test-MMapLoggerSource.ps1`）。

## License

MIT License. 详见 [LICENSE](LICENSE)。
