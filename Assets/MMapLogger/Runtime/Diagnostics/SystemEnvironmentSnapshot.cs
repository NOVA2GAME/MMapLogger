using System;
using System.Collections.Generic;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using UnityEngine;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Nova.MLog
{
    /// <summary>
    /// 系统与硬件环境信息分组条目（供运行时控制台 System Info 页签与纯文本报告共用）。
    /// </summary>
    internal readonly struct SystemInfoEntry
    {
        public readonly string Key;
        public readonly string Value;

        public SystemInfoEntry(string key, string value)
        {
            Key = key;
            Value = value ?? string.Empty;
        }
    }

    internal sealed class SystemInfoSection
    {
        public readonly string Title;
        public readonly List<SystemInfoEntry> Entries = new List<SystemInfoEntry>(16);

        public SystemInfoSection(string title)
        {
            Title = title;
        }

        public void Add(string key, string value)
        {
            Entries.Add(new SystemInfoEntry(key, value));
        }
    }

    /// <summary>
    /// Unity 运行时硬件、图形、内存与环境配置采集器（兼容 Mono / IL2CPP、.NET Framework 4.x / .NET Standard 2.1）。
    /// </summary>
    internal sealed class SystemEnvironmentSnapshot
    {
        public readonly DateTime CapturedLocalTime;
        public readonly List<SystemInfoSection> Sections = new List<SystemInfoSection>(4);

        // 顶部摘要卡片快速指标
        public string DeviceSummary { get; private set; }
        public string GpuSummary { get; private set; }
        public string RuntimeSummary { get; private set; }
        public int SystemMemoryMB { get; private set; }
        public int GraphicsMemoryMB { get; private set; }
        public int ProcessorCount { get; private set; }
        public int ShaderLevel { get; private set; }

        // 动态字段槽位缓存（仅更新变化项，静态硬件信息永不重复查询）
        private SystemInfoSection _appSection;
        private int _idxScene;
        private int _idxUptime;
        private int _idxNetwork;
        private int _idxQuality;
        private int _idxActiveLog;
        private SystemInfoSection _hwSection;
        private int _idxGcHeap;
        private int _idxMonoMem;
        private int _idxUnityMem;
        private int _idxBattery = -1;
        private SystemInfoSection _displaySection;
        private int _idxViewport;
        private int _idxFullscreen;
        private int _idxSafeArea;

        private string _lastSceneName;
        private int _lastSceneCount = -1;
        private int _lastUptimeSec = -1;
        private float _lastTimeScale = float.NaN;
        private NetworkReachability _lastNetwork = (NetworkReachability)(-1);
        private string _lastNetworkSummary;
        private int _networkRefreshTick;
        private int _lastQuality = -1;
        private int _lastVSync = -1;
        private int _lastTargetFps = int.MinValue;
        private string _lastActiveLog;
        private long _lastGcHeap = -1;
        private long _lastMonoUsed = -1;
        private long _lastMonoHeap = -1;
        private long _lastUnityAlloc = -1;
        private long _lastUnityReserved = -1;
        private int _lastWidth = -1;
        private int _lastHeight = -1;
        private FullScreenMode _lastFsMode;
        private bool _lastIsFullScreen;
        private Rect _lastSafeArea;

        private SystemEnvironmentSnapshot()
        {
            CapturedLocalTime = DateTime.Now;
        }

        /// <summary>
        /// 首次全量采集当前设备硬件、GPU/Shader 能力、显示与运行时快照。
        /// 注意：必须在 Unity 主线程调用。
        /// </summary>
        public static SystemEnvironmentSnapshot Capture()
        {
            SystemEnvironmentSnapshot snap = new SystemEnvironmentSnapshot();

            snap.SystemMemoryMB = SystemInfo.systemMemorySize;
            snap.GraphicsMemoryMB = SystemInfo.graphicsMemorySize;
            snap.ProcessorCount = SystemInfo.processorCount;
            snap.ShaderLevel = SystemInfo.graphicsShaderLevel;

            snap.DeviceSummary = SystemInfo.processorType;
            snap.GpuSummary = SystemInfo.graphicsDeviceName;
            snap.RuntimeSummary = GetScriptingBackendName() + " · " + GetDotNetProfileName();

            snap._appSection = snap.BuildApplicationSection();
            snap._hwSection = snap.BuildHardwareSection();
            SystemInfoSection gpuSection = BuildGraphicsSection();
            snap._displaySection = snap.BuildDisplaySection();

            snap.Sections.Add(snap._appSection);
            snap.Sections.Add(snap._hwSection);
            snap.Sections.Add(gpuSection);
            snap.Sections.Add(snap._displaySection);
            return snap;
        }

        /// <summary>
        /// 仅就地刷新运行期动态指标（内存、窗口/分辨率、画质、活跃日志与电量），静态硬件字段完全不重复查询。
        /// 原始数值未变化时跳过格式化以减少托管分配。
        /// </summary>
        public void RefreshDynamicMetrics()
        {
            // 1) Application 动态项：Active Scene、Uptime/TimeScale、Network、Quality/VSync、Active Log File
            Scene activeScene = SceneManager.GetActiveScene();
            string sceneName = string.IsNullOrEmpty(activeScene.name) ? "(Untitled)" : activeScene.name;
            int sceneCount = SceneManager.sceneCount;
            if (!string.Equals(sceneName, _lastSceneName, StringComparison.Ordinal) || sceneCount != _lastSceneCount)
            {
                _lastSceneName = sceneName;
                _lastSceneCount = sceneCount;
                _appSection.Entries[_idxScene] = new SystemInfoEntry("Active Scene", sceneName + "  (Loaded=" + sceneCount + ")");
            }

            int uptimeSec = Mathf.Max(0, Mathf.FloorToInt(Time.realtimeSinceStartup));
            float timeScale = Time.timeScale;
            if (uptimeSec != _lastUptimeSec || !Mathf.Approximately(timeScale, _lastTimeScale))
            {
                _lastUptimeSec = uptimeSec;
                _lastTimeScale = timeScale;
                _appSection.Entries[_idxUptime] = new SystemInfoEntry("Uptime / TimeScale", FormatUptime(uptimeSec) + "  ·  TimeScale=" + timeScale.ToString("0.##"));
            }

            NetworkReachability net = Application.internetReachability;
            _networkRefreshTick++;
            if (net != _lastNetwork || _networkRefreshTick >= 3)
            {
                _lastNetwork = net;
                _networkRefreshTick = 0;
                string netSummary = QueryNetworkSummary(net);
                if (!string.Equals(netSummary, _lastNetworkSummary, StringComparison.Ordinal))
                {
                    _lastNetworkSummary = netSummary;
                    _appSection.Entries[_idxNetwork] = new SystemInfoEntry("Network", netSummary);
                }
            }

            int qIdx = QualitySettings.GetQualityLevel();
            int vsync = QualitySettings.vSyncCount;
            int targetFps = Application.targetFrameRate;
            if (qIdx != _lastQuality || vsync != _lastVSync || targetFps != _lastTargetFps)
            {
                _lastQuality = qIdx;
                _lastVSync = vsync;
                _lastTargetFps = targetFps;
                _appSection.Entries[_idxQuality] = new SystemInfoEntry("Quality / VSync", FormatQualityValue(qIdx, vsync, targetFps));
            }

            string curLog = Log.CurrentLogFilePath;
            if (!string.Equals(curLog, _lastActiveLog, StringComparison.Ordinal))
            {
                _lastActiveLog = curLog;
                _appSection.Entries[_idxActiveLog] = new SystemInfoEntry(
                    "Active Log File",
                    string.IsNullOrEmpty(curLog) ? "(Editor - Console Only)" : curLog);
            }

            // 2) Hardware 动态项：实时内存与电量
            long gcHeap = GC.GetTotalMemory(false);
            if (gcHeap != _lastGcHeap)
            {
                _lastGcHeap = gcHeap;
                _hwSection.Entries[_idxGcHeap] = new SystemInfoEntry("Managed Heap (GC)", FormatBytes(gcHeap));
            }

            long monoUsed = Profiler.GetMonoUsedSizeLong();
            long monoHeap = Profiler.GetMonoHeapSizeLong();
            if (monoUsed != _lastMonoUsed || monoHeap != _lastMonoHeap)
            {
                _lastMonoUsed = monoUsed;
                _lastMonoHeap = monoHeap;
                _hwSection.Entries[_idxMonoMem] = new SystemInfoEntry("Mono Used / Heap", FormatBytes(monoUsed) + " / " + FormatBytes(monoHeap));
            }

            long unityAlloc = Profiler.GetTotalAllocatedMemoryLong();
            long unityReserved = Profiler.GetTotalReservedMemoryLong();
            if (unityAlloc != _lastUnityAlloc || unityReserved != _lastUnityReserved)
            {
                _lastUnityAlloc = unityAlloc;
                _lastUnityReserved = unityReserved;
                _hwSection.Entries[_idxUnityMem] = new SystemInfoEntry("Unity Alloc / Reserved", FormatBytes(unityAlloc) + " / " + FormatBytes(unityReserved));
            }

            if (_idxBattery >= 0)
            {
                BatteryStatus bs = SystemInfo.batteryStatus;
                string levelStr = SystemInfo.batteryLevel >= 0f
                    ? Mathf.RoundToInt(SystemInfo.batteryLevel * 100f) + "%"
                    : "N/A";
                _hwSection.Entries[_idxBattery] = new SystemInfoEntry("Battery", bs + " (" + levelStr + ")");
            }

            // 3) Display 动态项：视口尺寸、全屏模式、SafeArea
            int w = Screen.width;
            int h = Screen.height;
            if (w != _lastWidth || h != _lastHeight)
            {
                _lastWidth = w;
                _lastHeight = h;
                _displaySection.Entries[_idxViewport] = new SystemInfoEntry("Viewport Size", w + " x " + h + " px");
            }

            FullScreenMode fsMode = Screen.fullScreenMode;
            bool isFs = Screen.fullScreen;
            if (fsMode != _lastFsMode || isFs != _lastIsFullScreen)
            {
                _lastFsMode = fsMode;
                _lastIsFullScreen = isFs;
                _displaySection.Entries[_idxFullscreen] = new SystemInfoEntry("Fullscreen Mode", fsMode + "  (FullScreen=" + BoolStr(isFs) + ")");
            }

            Rect safe = Screen.safeArea;
            if (safe != _lastSafeArea)
            {
                _lastSafeArea = safe;
                _displaySection.Entries[_idxSafeArea] = new SystemInfoEntry(
                    "Safe Area",
                    string.Format("x={0:0}, y={1:0}, w={2:0}, h={3:0}", safe.x, safe.y, safe.width, safe.height));
            }
        }

        /// <summary>
        /// 生成纯文本格式的环境配置报告，便于一键复制到缺陷单或日志附件。
        /// </summary>
        public string ToPlainTextReport()
        {
            StringBuilder sb = new StringBuilder(2048);
            sb.Append("===== Nova MMapLogger System Environment Report (");
            sb.Append(CapturedLocalTime.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine(") =====");

            for (int i = 0; i < Sections.Count; i++)
            {
                SystemInfoSection sec = Sections[i];
                sb.AppendLine();
                sb.Append('[').Append(sec.Title).AppendLine("]");
                for (int j = 0; j < sec.Entries.Count; j++)
                {
                    SystemInfoEntry entry = sec.Entries[j];
                    sb.Append("  ").Append(entry.Key).Append(": ").AppendLine(entry.Value);
                }
            }

            return sb.ToString();
        }

        private SystemInfoSection BuildApplicationSection()
        {
            SystemInfoSection s = new SystemInfoSection("Application & Runtime");
            s.Add("Product", Application.productName + "  (" + Application.companyName + ")");
            s.Add("App Version", Application.version + "  [" + Application.identifier + "]");
            s.Add("Unity Version", Application.unityVersion + "  (" + (Debug.isDebugBuild ? "Development" : "Release") + ")");
            s.Add("Runtime Platform", Application.platform.ToString() + (Application.isEditor ? " (Editor)" : " (Player)"));
            s.Add("Scripting Backend", GetScriptingBackendName() + "  ·  " + (IntPtr.Size * 8) + "-bit");
            s.Add("API Compatibility", GetDotNetProfileName() + "  (CLR " + Environment.Version + ")");

            Scene activeScene = SceneManager.GetActiveScene();
            _lastSceneName = string.IsNullOrEmpty(activeScene.name) ? "(Untitled)" : activeScene.name;
            _lastSceneCount = SceneManager.sceneCount;
            _idxScene = s.Entries.Count;
            s.Add("Active Scene", _lastSceneName + "  (Loaded=" + _lastSceneCount + ")");

            _lastUptimeSec = Mathf.Max(0, Mathf.FloorToInt(Time.realtimeSinceStartup));
            _lastTimeScale = Time.timeScale;
            _idxUptime = s.Entries.Count;
            s.Add("Uptime / TimeScale", FormatUptime(_lastUptimeSec) + "  ·  TimeScale=" + _lastTimeScale.ToString("0.##"));

            _lastNetwork = Application.internetReachability;
            _lastNetworkSummary = QueryNetworkSummary(_lastNetwork);
            _idxNetwork = s.Entries.Count;
            s.Add("Network", _lastNetworkSummary);

            _lastQuality = QualitySettings.GetQualityLevel();
            _lastVSync = QualitySettings.vSyncCount;
            _lastTargetFps = Application.targetFrameRate;
            _idxQuality = s.Entries.Count;
            s.Add("Quality / VSync", FormatQualityValue(_lastQuality, _lastVSync, _lastTargetFps));

            RenderPipelineAsset rp = GraphicsSettings.currentRenderPipeline;
            s.Add("Render Pipeline", rp != null ? rp.name + " (" + rp.GetType().Name + ")" : "Built-in Render Pipeline");
            s.Add("System Language", Application.systemLanguage.ToString());
            s.Add("Log Directory", Log.LogDirectory);

            _lastActiveLog = Log.CurrentLogFilePath;
            _idxActiveLog = s.Entries.Count;
            s.Add("Active Log File", string.IsNullOrEmpty(_lastActiveLog) ? "(Editor - Console Only)" : _lastActiveLog);
            return s;
        }

        private SystemInfoSection BuildHardwareSection()
        {
            SystemInfoSection s = new SystemInfoSection("Device, CPU & Memory");
            s.Add("Device Model", SystemInfo.deviceModel + "  (" + SystemInfo.deviceType + ")");
            s.Add("Device Name", SystemInfo.deviceName);
            s.Add("Operating System", SystemInfo.operatingSystem + "  (" + SystemInfo.operatingSystemFamily + ")");
            s.Add("CPU", SystemInfo.processorType);
            s.Add("CPU Cores / Freq", SystemInfo.processorCount + " logical cores  ·  " + SystemInfo.processorFrequency + " MHz");
            s.Add("System RAM", FormatMegabytes(SystemInfo.systemMemorySize));

            _lastGcHeap = GC.GetTotalMemory(false);
            _lastUnityAlloc = Profiler.GetTotalAllocatedMemoryLong();
            _lastUnityReserved = Profiler.GetTotalReservedMemoryLong();
            _lastMonoUsed = Profiler.GetMonoUsedSizeLong();
            _lastMonoHeap = Profiler.GetMonoHeapSizeLong();

            _idxGcHeap = s.Entries.Count;
            s.Add("Managed Heap (GC)", FormatBytes(_lastGcHeap));
            _idxMonoMem = s.Entries.Count;
            s.Add("Mono Used / Heap", FormatBytes(_lastMonoUsed) + " / " + FormatBytes(_lastMonoHeap));
            _idxUnityMem = s.Entries.Count;
            s.Add("Unity Alloc / Reserved", FormatBytes(_lastUnityAlloc) + " / " + FormatBytes(_lastUnityReserved));

            if (SystemInfo.batteryStatus != BatteryStatus.Unknown)
            {
                string levelStr = SystemInfo.batteryLevel >= 0f
                    ? Mathf.RoundToInt(SystemInfo.batteryLevel * 100f) + "%"
                    : "N/A";
                _idxBattery = s.Entries.Count;
                s.Add("Battery", SystemInfo.batteryStatus + " (" + levelStr + ")");
            }

            return s;
        }

        private static SystemInfoSection BuildGraphicsSection()
        {
            SystemInfoSection s = new SystemInfoSection("Graphics, GPU & Shader");
            s.Add("GPU Name", SystemInfo.graphicsDeviceName);
            s.Add("GPU Vendor / ID", SystemInfo.graphicsDeviceVendor + "  (VendorId=0x" + SystemInfo.graphicsDeviceVendorID.ToString("X") + ", DeviceId=0x" + SystemInfo.graphicsDeviceID.ToString("X") + ")");
            s.Add("Graphics API", SystemInfo.graphicsDeviceType + "  ·  " + SystemInfo.graphicsDeviceVersion);
            s.Add("VRAM", FormatMegabytes(SystemInfo.graphicsMemorySize));
            s.Add("Shader Model", FormatShaderLevel(SystemInfo.graphicsShaderLevel) + "  (raw=" + SystemInfo.graphicsShaderLevel + ")");
            s.Add("MT Rendering", SystemInfo.graphicsMultiThreaded ? "Supported (Multi-Threaded)" : "Single-Threaded");
            s.Add("Max Texture / Cubemap", SystemInfo.maxTextureSize + " px  /  " + SystemInfo.maxCubemapSize + " px");
            s.Add("Render Targets / MSAA", "MRT=" + SystemInfo.supportedRenderTargetCount + "  ·  ReversedZ=" + BoolStr(SystemInfo.usesReversedZBuffer) + "  ·  CopyTex=" + SystemInfo.copyTextureSupport);
            s.Add("Compute / Instancing", "Compute=" + BoolStr(SystemInfo.supportsComputeShaders) + "  ·  Instancing=" + BoolStr(SystemInfo.supportsInstancing) + "  ·  AsyncReadback=" + BoolStr(SystemInfo.supportsAsyncGPUReadback));
            s.Add("Shadows / RayTracing", "Shadows=" + BoolStr(SystemInfo.supportsShadows) + "  ·  RawShadowDepth=" + BoolStr(SystemInfo.supportsRawShadowDepthSampling) + "  ·  RayTracing=" + BoolStr(SystemInfo.supportsRayTracing));
            s.Add("Texture Arrays / 3D", "2DArray=" + BoolStr(SystemInfo.supports2DArrayTextures) + "  ·  3DTex=" + BoolStr(SystemInfo.supports3DTextures) + "  ·  CubemapArray=" + BoolStr(SystemInfo.supportsCubemapArrayTextures));

            string texFormats = string.Format(
                "DXT5={0}  BC7={1}  ETC2={2}  ASTC6x6={3}",
                BoolStr(SystemInfo.SupportsTextureFormat(TextureFormat.DXT5)),
                BoolStr(SystemInfo.SupportsTextureFormat(TextureFormat.BC7)),
                BoolStr(SystemInfo.SupportsTextureFormat(TextureFormat.ETC2_RGBA8)),
                BoolStr(SystemInfo.SupportsTextureFormat(TextureFormat.ASTC_6x6)));
            s.Add("Texture Compression", texFormats);

            string rtFormats = string.Format(
                "ARGBHalf={0}  RGB111110Float={1}  Depth={2}",
                BoolStr(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)),
                BoolStr(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.RGB111110Float)),
                BoolStr(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.Depth)));
            s.Add("RenderTexture Formats", rtFormats);

            return s;
        }

        private SystemInfoSection BuildDisplaySection()
        {
            SystemInfoSection s = new SystemInfoSection("Display & Screen");
            Resolution res = Screen.currentResolution;
            double hz = res.refreshRateRatio.denominator > 0
                ? res.refreshRateRatio.value
                : 0d;

            _lastWidth = Screen.width;
            _lastHeight = Screen.height;
            _idxViewport = s.Entries.Count;
            s.Add("Viewport Size", _lastWidth + " x " + _lastHeight + " px");
            s.Add("Monitor Resolution", string.Format("{0} x {1} @ {2:0.#} Hz", res.width, res.height, hz));

            _lastFsMode = Screen.fullScreenMode;
            _lastIsFullScreen = Screen.fullScreen;
            _idxFullscreen = s.Entries.Count;
            s.Add("Fullscreen Mode", _lastFsMode + "  (FullScreen=" + BoolStr(_lastIsFullScreen) + ")");
            s.Add("DPI / Orientation", (Screen.dpi > 0f ? Screen.dpi.ToString("0.#") : "Unknown") + "  ·  " + Screen.orientation);

            _lastSafeArea = Screen.safeArea;
            _idxSafeArea = s.Entries.Count;
            s.Add("Safe Area", string.Format("x={0:0}, y={1:0}, w={2:0}, h={3:0}", _lastSafeArea.x, _lastSafeArea.y, _lastSafeArea.width, _lastSafeArea.height));
            return s;
        }

        private static string FormatQualityValue(int qIdx, int vsync, int targetFps)
        {
            string[] qualityNames = QualitySettings.names;
            string qualityName = qualityNames != null && qIdx >= 0 && qIdx < qualityNames.Length
                ? qualityNames[qIdx]
                : qIdx.ToString();
            return qualityName + "  ·  VSync=" + vsync + "  ·  TargetFPS=" + targetFps;
        }

        internal static string GetScriptingBackendName()
        {
#if ENABLE_IL2CPP
            return "IL2CPP";
#elif ENABLE_MONO
            return "Mono";
#else
            return "Unknown";
#endif
        }

        internal static string GetDotNetProfileName()
        {
#if NET_STANDARD_2_1 || NETSTANDARD2_1
            return ".NET Standard 2.1";
#elif NET_4_6 || NET_UNITY_4_8
            return ".NET Framework 4.x";
#else
            return ".NET";
#endif
        }

        internal static string FormatShaderLevel(int level)
        {
            if (level <= 0) return "Unknown";
            int major = level / 10;
            int minor = level % 10;
            return "Shader Model " + major + "." + minor;
        }

        internal static string FormatMegabytes(int mb)
        {
            if (mb <= 0) return "Unknown";
            if (mb >= 1024)
            {
                return string.Format("{0:0.0} GB ({1} MB)", mb / 1024f, mb);
            }

            return mb + " MB";
        }

        internal static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "0 B";
            if (bytes < 1024L) return bytes + " B";
            if (bytes < 1024L * 1024L) return string.Format("{0:0.0} KB", bytes / 1024f);
            if (bytes < 1024L * 1024L * 1024L) return string.Format("{0:0.0} MB", bytes / (1024f * 1024f));
            return string.Format("{0:0.00} GB", bytes / (1024f * 1024f * 1024f));
        }

        internal static string FormatUptime(int totalSeconds)
        {
            if (totalSeconds < 0) totalSeconds = 0;
            int hours = totalSeconds / 3600;
            int minutes = (totalSeconds % 3600) / 60;
            int seconds = totalSeconds % 60;
            return string.Format("{0:D2}:{1:D2}:{2:D2}", hours, minutes, seconds);
        }

        internal static string FormatNetworkReachability(NetworkReachability reachability)
        {
            switch (reachability)
            {
                case NetworkReachability.ReachableViaLocalAreaNetwork:
                    return "LAN / Wi-Fi";
                case NetworkReachability.ReachableViaCarrierDataNetwork:
                    return "Cellular (Mobile Data)";
                default:
                    return "Offline (NotReachable)";
            }
        }

        /// <summary>
        /// 结合网卡物理类型（Ethernet / Wi-Fi / Cellular）与本机 IPv4 地址生成准确网络状态，
        /// 优先展示带默认网关的物理网卡（过滤 Loopback / APIPA / 虚拟 TUN 网卡干扰），受限平台自动回退 Unity API。
        /// </summary>
        internal static string QueryNetworkSummary(NetworkReachability reachability)
        {
            List<string> primaryPhysical = new List<string>(2);
            List<string> secondaryPhysical = new List<string>(2);
            List<string> virtualFallback = new List<string>(2);

            try
            {
                NetworkInterface[] nics = NetworkInterface.GetAllNetworkInterfaces();
                for (int i = 0; i < nics.Length; i++)
                {
                    NetworkInterface nic = nics[i];
                    if (nic == null || nic.OperationalStatus != OperationalStatus.Up)
                    {
                        continue;
                    }

                    NetworkInterfaceType nicType = nic.NetworkInterfaceType;
                    if (nicType == NetworkInterfaceType.Loopback || nicType == NetworkInterfaceType.Tunnel)
                    {
                        continue;
                    }

                    string ipv4 = ExtractValidIPv4(nic, out bool hasGateway);
                    if (string.IsNullOrEmpty(ipv4))
                    {
                        continue;
                    }

                    string kindLabel = ClassifyNicKind(nic, out bool isPhysical);
                    string formatted = kindLabel + "  ·  " + ipv4;

                    if (isPhysical)
                    {
                        if (hasGateway)
                        {
                            primaryPhysical.Add(formatted);
                        }
                        else
                        {
                            secondaryPhysical.Add(formatted);
                        }
                    }
                    else
                    {
                        virtualFallback.Add(formatted);
                    }
                }
            }
            catch
            {
                // Android/iOS 受限沙盒或不支持网卡枚举时静默回退
            }

            if (primaryPhysical.Count > 0)
            {
                return JoinNicList(primaryPhysical);
            }

            if (secondaryPhysical.Count > 0)
            {
                return JoinNicList(secondaryPhysical);
            }

            if (virtualFallback.Count > 0)
            {
                return JoinNicList(virtualFallback);
            }

            // 兜底：回退 Unity Reachability + Dns 本机 IPv4
            string baseLabel = FormatNetworkReachability(reachability);
            if (reachability == NetworkReachability.NotReachable)
            {
                return baseLabel;
            }

            string dnsIp = TryGetDnsIPv4();
            return string.IsNullOrEmpty(dnsIp) ? baseLabel : (baseLabel + "  ·  " + dnsIp);
        }

        private static string ExtractValidIPv4(NetworkInterface nic, out bool hasIpv4Gateway)
        {
            hasIpv4Gateway = false;
            try
            {
                IPInterfaceProperties props = nic.GetIPProperties();
                if (props == null) return string.Empty;

                GatewayIPAddressInformationCollection gateways = props.GatewayAddresses;
                if (gateways != null)
                {
                    for (int g = 0; g < gateways.Count; g++)
                    {
                        IPAddress gwAddr = gateways[g]?.Address;
                        if (gwAddr != null && gwAddr.AddressFamily == AddressFamily.InterNetwork && !IPAddress.Any.Equals(gwAddr))
                        {
                            hasIpv4Gateway = true;
                            break;
                        }
                    }
                }

                UnicastIPAddressInformationCollection unicasts = props.UnicastAddresses;
                if (unicasts != null)
                {
                    for (int u = 0; u < unicasts.Count; u++)
                    {
                        IPAddress addr = unicasts[u]?.Address;
                        if (addr == null || addr.AddressFamily != AddressFamily.InterNetwork)
                        {
                            continue;
                        }

                        byte[] b = addr.GetAddressBytes();
                        // 排除 127.x.x.x 回环与 169.254.x.x 无效自动分配地址
                        if (b.Length == 4 && b[0] != 127 && !(b[0] == 169 && b[1] == 254))
                        {
                            return addr.ToString();
                        }
                    }
                }
            }
            catch
            {
            }

            return string.Empty;
        }

        private static string ClassifyNicKind(NetworkInterface nic, out bool isPhysical)
        {
            string desc = nic.Description ?? string.Empty;
            string name = nic.Name ?? string.Empty;

            // 过滤常见虚拟网卡/TUN/代理适配器，避免覆盖真实物理有线/无线状态
            if (ContainsVirtualHint(desc) || ContainsVirtualHint(name))
            {
                isPhysical = false;
                return "Virtual";
            }

            switch (nic.NetworkInterfaceType)
            {
                case NetworkInterfaceType.Ethernet:
                case NetworkInterfaceType.GigabitEthernet:
                case NetworkInterfaceType.FastEthernetT:
                case NetworkInterfaceType.FastEthernetFx:
                case NetworkInterfaceType.Ethernet3Megabit:
                    isPhysical = true;
                    return "Ethernet";
                case NetworkInterfaceType.Wireless80211:
                    isPhysical = true;
                    return "Wi-Fi";
                case NetworkInterfaceType.Wwanpp:
                case NetworkInterfaceType.Wwanpp2:
                    isPhysical = true;
                    return "Cellular";
                default:
                    isPhysical = false;
                    return "Virtual";
            }
        }

        private static bool ContainsVirtualHint(string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            return text.IndexOf("virtual", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("vmware", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("hyper-v", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("vethernet", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("wintun", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("wireguard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("tap-windows", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("mihomo", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("clash", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   text.IndexOf("vpn", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string JoinNicList(List<string> items)
        {
            if (items.Count == 1)
            {
                return items[0];
            }

            int limit = Math.Min(items.Count, 2);
            StringBuilder sb = new StringBuilder(64);
            for (int i = 0; i < limit; i++)
            {
                if (i > 0) sb.Append("  /  ");
                sb.Append(items[i]);
            }

            return sb.ToString();
        }

        private static string TryGetDnsIPv4()
        {
            try
            {
                IPHostEntry host = Dns.GetHostEntry(Dns.GetHostName());
                if (host?.AddressList != null)
                {
                    for (int i = 0; i < host.AddressList.Length; i++)
                    {
                        IPAddress addr = host.AddressList[i];
                        if (addr.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(addr))
                        {
                            return addr.ToString();
                        }
                    }
                }
            }
            catch
            {
            }

            return string.Empty;
        }

        private static string BoolStr(bool value) => value ? "Yes" : "No";
    }
}
