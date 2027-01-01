# Changelog

All notable changes to this package will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.1] - 2027-01-01

### Changed
- `System Info` 页签 `Network` 项升级为通过 `NetworkInterface` 精确识别物理网卡类型（`Ethernet` / `Wi-Fi` / `Cellular`）并展示本机 IPv4 地址（优先带默认网关的物理网卡，自动过滤回环与虚拟/代理 TUN 网卡，受限沙盒自动回退 Unity API）。

### Removed
- 移除插件包内的 `Assets/MMapLogger/Editor/` 目录及两个编辑器顶菜单（`Nova/MMapLogger/Open Persistent Log Directory`、`Export Recent Logs to Zip...`），收敛为纯净单程序集（`Nova.MMapLogger`）零菜单侵入包。

## [1.0.0] - 2027-01-01

### Added
- **零初始化核心入口（`Nova.Log`）**：业务层仅需 `using Nova;` 即可直接调用 `Log.Trace / Debug / Info / Warning / Error / Fatal / Exception`，提供 0~6 参数非泛型值类型联合体（`LogArg`）零装箱重载，支持通过 `Log.ApplyConfig(MLogConfig)` 在自动启动前全量定制或在运行期随时热更新动态参数。
- **Editor 与 Runtime 行为清晰分离**：
  * Editor（`UNITY_EDITOR`）下不写任何磁盘文件，`Log.*` 直接将原始正文转发至 Unity Console，PlayMode 仅启用纯内存环供控制台预览；
  * Player（`!UNITY_EDITOR`）下于 `BeforeSceneLoad`（或更早首次写日志时）自动启动双槽 MMap 落盘，自动接管存量 `Debug.Log`、`AppDomain.UnhandledException` 与 `TaskScheduler.UnobservedTaskException`（内置防递归守卫与后台线程安全帧号缓存）。
- **零 GC UTF-8 格式化引擎与按级自动堆栈**：基于 `[ThreadStatic]` 复用缓冲与 `.NET Framework 4.x` / `.NET Standard 2.1` 公共原生 BCL 实现，全称日志级别（`TRACE`/`DEBUG`/`INFO`/`WARNING`/`ERROR`/`FATAL`），热路径 0 B 托管分配，全环境兼容 `Mono` / `IL2CPP`；支持按 `StackTraceMinLevel`（默认 `Error`）自动采集并剥离框架内部帧的调用堆栈。
- **单文件双槽 Ping-Pong MMap 崩溃安全落盘（`MMapFileSink`）**：全平台固定持久化目录 `<Application.persistentDataPath>/Logs`，支持无阻塞双槽切换零拷贝刷盘、10 MB 滚动切分、超单槽巨型日志保序直写、Windows Win32 `CreateMutexW` 双开多开槽位隔离（全面兼容 Mono 与 IL2CPP）、启动 `FileShare.None` 独占探测自愈、三上限（7 天 / 50 文件 / 200 MB）历史自动清理、MMap 异常自动降级 `FileStreamFallbackSink` 及 Win32 `ShellExecuteW` 打开目录高亮选中当前日志。
- **现场一键 Zip 导出（含硬件环境报告）**：`LogExportUtility` 使用 `FileShare.ReadWrite | FileShare.Delete` 共享只读打包近期多开日志，并自动附带 `system_info.txt`。
- **双环零 GC 内存缓冲（`RingBufferSink`）**：主环默认 `16,384` 条 / `8 MB` 固定 Byte Arena，额外内置独立 `Error / Fatal` 保护副环（默认 `512` 条 / `512 KB`），确保高频 `Info` 刷屏永不冲走早期关键报错。
- **深色现代 DevTools 游戏内控制台（`MLogConsoleOverlay`）**：对齐 `Nova VFSRuntimeMonitor` 视觉规范（纯代码 9-Slice 抗锯齿圆角纹理 + Tailwind Slate 深灰蓝语义配色，零外部资源依赖，关闭态零开销）：
  * **Console 页签**：顶部折叠状态胶囊、最小化 `-` 与彻底关闭 `×`、全平台右上角 2 秒 5 连点暗门唤醒、全称级别筛选芯片 + 独立紫色 `Cmd` 胶囊筛选、搜索/正则、`Collapse` 64 位哈希折叠去重、`Auto-Scroll`、虚拟滚动列表、详情抽屉 `Locate` 一键还原上下文定位与 `Copy`；
  * **零反射控制台命令行**：支持 `Log.RegisterCommand` / `UnregisterCommand` / `ExecuteCommand`，内置 `help` / `clear` / `level` / `stacklevel` / `gc`，输入框支持 Enter 执行、↑/↓ 历史、Tab 补全；
  * **System Info 页签**：三联硬件摘要卡 + 4 组完整设备/CPU/内存/GPU/Shader/显示/场景/运行时长/网络信息（静态硬件仅采一次，动态指标 1 秒局部就地刷新）。
- **自动化验证与全环境契约门禁**：19 条自动化单元测试 + `Tools/Test-MMapLoggerSource.ps1` 严格 `-warnaserror+` 全矩阵校验（`.NET Standard 2.1` + `.NET Framework 4.x`、Legacy Input + 新版 Input System、Windows + Android、Mono + IL2CPP）。
