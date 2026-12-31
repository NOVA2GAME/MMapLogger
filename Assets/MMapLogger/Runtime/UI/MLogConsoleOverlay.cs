using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Nova.MLog
{
    /// <summary>
    /// 深色现代 DevTools 风格纯代码游戏内运行时日志控制台（视觉规范对齐 Nova VFSRuntimeMonitor）：
    /// - 纯代码 9-slice 抗锯齿圆角纹理 + Tailwind Slate 深灰蓝语义配色，零外部资源依赖；
    /// - 禁用态零 OnGUI 开销；折叠态为顶部紧凑状态胶囊（带语义高亮顶线与错误/告警徽标）；
    /// - 展开态提供完整级别全称筛选芯片（Trace / Debug / Info / Warning / Error / Fatal）、搜索/正则、
    ///   64 位哈希折叠去重、虚拟滚动列表、详情抽屉复制、一键打开目录与共享只读 Zip 导出。
    /// </summary>
    internal sealed class MLogConsoleOverlay : MonoBehaviour
    {
        private struct DisplayRow
        {
            public RingEntryView Meta;
            public int RepeatCount;
        }

        private const int WindowId = 0x4D4C4F47; // 'MLOG'
        private const string CommandControlName = "NovaMLogCommandInput";
        private const float RowHeight = 26f;
        private const float PillHeight = 28f;
        private const float MinWinWidth = 700f;
        private const float MinWinHeight = 420f;
        private const int MaxTextCacheEntries = 320;
        private const int MaxCommandHistory = 50;

        // 深色现代 DevTools 调色板（与 VFSRuntimeMonitor 完全同源：Tailwind Slate + 语义高亮）
        private static readonly Color ColWindowBg = new Color(0.06f, 0.08f, 0.12f, 0.96f);
        private static readonly Color ColWindowBorder = new Color(0.18f, 0.24f, 0.34f, 1f);
        private static readonly Color ColHeaderBg = new Color(0.09f, 0.12f, 0.18f, 1f);
        private static readonly Color ColCardBg = new Color(0.10f, 0.14f, 0.21f, 0.98f);
        private static readonly Color ColCardBorder = new Color(0.17f, 0.23f, 0.33f, 1f);
        private static readonly Color ColRowEven = new Color(0.08f, 0.11f, 0.17f, 0.95f);
        private static readonly Color ColRowOdd = new Color(0.10f, 0.14f, 0.21f, 0.95f);
        private static readonly Color ColRowSelected = new Color(0.11f, 0.22f, 0.36f, 0.96f);
        private static readonly Color ColRowSelectedBorder = new Color(0.24f, 0.64f, 0.92f, 0.92f);
        private static readonly Color ColRowInset = new Color(0.06f, 0.09f, 0.14f, 1f);
        private static readonly Color ColBtnNormal = new Color(0.14f, 0.19f, 0.28f, 1f);
        private static readonly Color ColBtnHover = new Color(0.20f, 0.27f, 0.39f, 1f);
        private static readonly Color ColBtnActive = new Color(0.12f, 0.34f, 0.52f, 1f);
        private static readonly Color ColBtnBorder = new Color(0.24f, 0.32f, 0.44f, 1f);
        private static readonly Color ColInputBg = new Color(0.06f, 0.09f, 0.14f, 1f);

        private static readonly Color ColTextPrimary = new Color(0.90f, 0.93f, 0.97f, 1f);
        private static readonly Color ColTextSecondary = new Color(0.60f, 0.67f, 0.77f, 1f);
        private static readonly Color ColTextMuted = new Color(0.42f, 0.49f, 0.60f, 1f);

        private static readonly Color ColSlate = new Color(0.58f, 0.64f, 0.74f, 1f);
        private static readonly Color ColSlateBg = new Color(0.14f, 0.18f, 0.26f, 1f);
        private static readonly Color ColSky = new Color(0.22f, 0.74f, 0.97f, 1f);
        private static readonly Color ColSkyBg = new Color(0.08f, 0.20f, 0.30f, 1f);
        private static readonly Color ColEmerald = new Color(0.20f, 0.83f, 0.60f, 1f);
        private static readonly Color ColEmeraldBg = new Color(0.07f, 0.24f, 0.18f, 1f);
        private static readonly Color ColAmber = new Color(0.98f, 0.75f, 0.18f, 1f);
        private static readonly Color ColAmberBg = new Color(0.27f, 0.20f, 0.07f, 1f);
        private static readonly Color ColRose = new Color(0.98f, 0.35f, 0.46f, 1f);
        private static readonly Color ColRoseBg = new Color(0.29f, 0.10f, 0.14f, 1f);
        private static readonly Color ColFuchsia = new Color(0.95f, 0.35f, 0.78f, 1f);
        private static readonly Color ColFuchsiaBg = new Color(0.28f, 0.10f, 0.24f, 1f);
        private static readonly Color ColViolet = new Color(0.67f, 0.55f, 0.98f, 1f);
        private static readonly Color ColVioletBg = new Color(0.18f, 0.14f, 0.30f, 1f);

        private static MLogConsoleOverlay _instance;

        private RingBufferSink _ring;
        private bool _isExpanded;
        private bool _isOverlayEnabled;

        private Rect _windowRect = new Rect(32f, 32f, 980f, 620f);
        private bool _windowInitialized;
        private bool _isResizing;
        private Vector2 _resizeStartMouse;
        private Vector2 _resizeStartSize;

        private int _selectedTab; // 0 = Console, 1 = System Info
        private SystemEnvironmentSnapshot _envSnapshot;
        private float _envDynamicTimer;
        private Vector2 _envScroll;

        private readonly bool[] _levelFilter = { true, true, true, true, true, true };
        private bool _showCommands = true;
        private string _searchText = string.Empty;
        private bool _useRegex;
        private bool _collapseDuplicates;
        private bool _autoScroll = true;
        private bool _filterDirty = true;
        private long _lastSyncedRevision = -1;

        private readonly List<RingEntryView> _rawSnapshot = new List<RingEntryView>(512);
        private readonly List<DisplayRow> _displayRows = new List<DisplayRow>(512);
        private readonly Dictionary<ulong, int> _collapseMap = new Dictionary<ulong, int>(256);
        private readonly Dictionary<long, string> _messageCache = new Dictionary<long, string>(256);
        private readonly GUIContent _measureContent = new GUIContent();

        private long _selectedSequenceId = -1;
        private string _selectedMessage = string.Empty;
        private string _selectedStack = string.Empty;
        private RingEntryView _selectedMeta;
        private bool _hasSelection;

        private Vector2 _listScroll;
        private Vector2 _detailScroll;
        private float _lastListViewportHeight = 260f;
        private string _commandInput = string.Empty;
        private readonly List<string> _commandHistory = new List<string>(32);
        private int _commandHistoryIndex = -1;
        private string _toastMessage = string.Empty;
        private float _toastExpireTime;

        // 轻量 FPS 采样（仅在 Overlay 激活时更新）
        private float _fpsTimer;
        private int _fpsFrames;
        private float _currentFps;

        // 托管自绘 9-slice 圆角纹理（OnDestroy 时统一释放）
        private readonly List<Texture2D> _createdTextures = new List<Texture2D>();
        private Texture2D _texSolidWhite;
        private Texture2D _texWindow;
        private Texture2D _texHeader;
        private Texture2D _texCard;
        private Texture2D _texInset;
        private Texture2D _texRowEven;
        private Texture2D _texRowOdd;
        private Texture2D _texRowSelected;
        private Texture2D _texBtnNormal;
        private Texture2D _texBtnHover;
        private Texture2D _texBtnActive;
        private Texture2D _texBtnDanger;
        private Texture2D _texInput;
        private Texture2D _texTopPill;
        private Texture2D _texTopPillHover;

        private Texture2D _texPillSlate;
        private Texture2D _texPillSky;
        private Texture2D _texPillEmerald;
        private Texture2D _texPillAmber;
        private Texture2D _texPillRose;
        private Texture2D _texPillFuchsia;
        private Texture2D _texPillViolet;
        private Texture2D _texPillMutedOff;

        private bool _stylesReady;
        private GUIStyle _windowStyle;
        private GUIStyle _headerBarStyle;
        private GUIStyle _cardStyle;
        private GUIStyle _insetBoxStyle;
        private GUIStyle _titleStyle;
        private GUIStyle _boldTextStyle;
        private GUIStyle _mutedTextStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _buttonActiveStyle;
        private GUIStyle _dangerButtonStyle;
        private GUIStyle _tabStyle;
        private GUIStyle _tabActiveStyle;
        private GUIStyle _kpiTitleStyle;
        private GUIStyle _kpiValueStyle;
        private GUIStyle _searchFieldStyle;
        private GUIStyle _topPillStyle;
        private GUIStyle _rowEvenStyle;
        private GUIStyle _rowOddStyle;
        private GUIStyle _rowSelectedStyle;
        private GUIStyle _rowTextStyle;
        private GUIStyle _rowTextSelectedStyle;
        private GUIStyle _rowTimeSelectedStyle;
        private GUIStyle _detailTextStyle;

        private GUIStyle _pillSlateStyle;
        private GUIStyle _pillSkyStyle;
        private GUIStyle _pillEmeraldStyle;
        private GUIStyle _pillAmberStyle;
        private GUIStyle _pillRoseStyle;
        private GUIStyle _pillFuchsiaStyle;
        private GUIStyle _pillVioletStyle;
        private GUIStyle _pillOffStyle;

        public static bool IsExpanded => _instance != null && _instance._isExpanded;
        public static bool IsOverlayEnabled => _instance != null && _instance._isOverlayEnabled;

        internal static void Attach(RingBufferSink ring, bool initiallyEnabled)
        {
            if (ring == null || !Application.isPlaying)
            {
                return;
            }

            if (_instance == null)
            {
                GameObject go = new GameObject("[Nova.MLog.ConsoleOverlay]");
                go.hideFlags = HideFlags.HideAndDontSave;
                DontDestroyOnLoad(go);
                _instance = go.AddComponent<MLogConsoleOverlay>();
            }

            _instance._ring = ring;
            _instance._lastSyncedRevision = -1;
            _instance._filterDirty = true;
            _instance.SetOverlayEnabled(initiallyEnabled);
            LogHub.Default.SetConsoleVisibilityHandler(SetVisible);
        }

        internal static void DetachAndDestroy()
        {
            LogHub.Default.SetConsoleVisibilityHandler(null);
            if (_instance != null)
            {
                MLogConsoleOverlay inst = _instance;
                _instance = null;
                if (inst.gameObject != null)
                {
                    Destroy(inst.gameObject);
                }
            }
        }

        public static void SetVisible(bool visible)
        {
            if (_instance == null)
            {
                RingBufferSink ring = LogHub.Default.RingBuffer;
                if (visible && ring != null && Application.isPlaying)
                {
                    Attach(ring, initiallyEnabled: true);
                }
                return;
            }

            _instance.SetOverlayEnabled(visible);
        }

        public static void SetExpanded(bool expanded)
        {
            if (_instance != null)
            {
                if (expanded && !_instance._isOverlayEnabled)
                {
                    _instance.SetOverlayEnabled(true);
                }
                _instance._isExpanded = expanded;
            }
        }

        private void SetOverlayEnabled(bool value)
        {
            _isOverlayEnabled = value;
            enabled = value; // 禁用态零 Update / OnGUI 开销
            if (!value)
            {
                _isExpanded = false;
                _isResizing = false;
            }
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            _fpsFrames++;
            _fpsTimer += dt;
            if (_fpsTimer >= 0.5f)
            {
                _currentFps = _fpsFrames / _fpsTimer;
                _fpsFrames = 0;
                _fpsTimer = 0f;
            }

            // 仅在展开且停留于 System Info 页签时，每 1 秒局部刷新动态指标（静态硬件信息永不重复查询）
            if (_isExpanded && _selectedTab == 1 && _envSnapshot != null)
            {
                _envDynamicTimer += dt;
                if (_envDynamicTimer >= 1.0f)
                {
                    _envDynamicTimer = 0f;
                    _envSnapshot.RefreshDynamicMetrics();
                }
            }
        }

        private void OnGUI()
        {
            if (!_isOverlayEnabled || _ring == null)
            {
                return;
            }

            EnsureStyles();

            if (!_isExpanded)
            {
                DrawCollapsedTopPill();
                return;
            }

            EnsureWindowInitialized();
            HandleWindowResize();
            ClampRectToScreen(ref _windowRect, MinWinWidth, MinWinHeight);
            SyncFromRingIfNeeded();
            _windowRect = GUI.Window(WindowId, _windowRect, DrawFullWindow, GUIContent.none, _windowStyle);
        }

        // =====================================================================
        // 顶部折叠态状态胶囊（与 VFSRuntimeMonitor 同款设计语言）
        // =====================================================================

        private void DrawCollapsedTopPill()
        {
            LogLevelCounts counts = _ring.GetLevelCounts();
            int errCount = counts.Error + counts.Fatal;
            int warnCount = counts.Warning;

            Color dotColor = errCount > 0 ? ColRose : (warnCount > 0 ? ColAmber : ColEmerald);
            Color accentBarColor = errCount > 0 ? ColRose : (warnCount > 0 ? ColAmber : ColSky);

            string summary;
            if (errCount > 0 && warnCount > 0)
            {
                summary = string.Format("Nova Log · {0} Entries · {1} Error · {2} Warning · {3:F0} FPS", counts.Total, errCount, warnCount, _currentFps);
            }
            else if (errCount > 0)
            {
                summary = string.Format("Nova Log · {0} Entries · {1} Error · {2:F0} FPS", counts.Total, errCount, _currentFps);
            }
            else if (warnCount > 0)
            {
                summary = string.Format("Nova Log · {0} Entries · {1} Warning · {2:F0} FPS", counts.Total, warnCount, _currentFps);
            }
            else
            {
                summary = string.Format("Nova Log · {0} Entries · {1:F0} FPS", counts.Total, _currentFps);
            }

            _measureContent.text = summary;
            float measuredW = _boldTextStyle.CalcSize(_measureContent).x;
            float maxPillW = Mathf.Max(220f, Screen.width - 16f);
            float pillW = Mathf.Clamp(measuredW + 42f, 220f, Mathf.Min(520f, maxPillW));
            float x = Mathf.Max(8f, (Screen.width - pillW) * 0.5f);
            Rect pillRect = new Rect(x, 8f, pillW, PillHeight);

            if (GUI.Button(pillRect, GUIContent.none, _topPillStyle))
            {
                _isExpanded = true;
                _filterDirty = true;
            }

            // 顶部 2px 语义高亮装饰线 + 状态圆点 + 摘要文案
            DrawSolidRect(new Rect(pillRect.x + 12f, pillRect.y + 1f, pillRect.width - 24f, 2f), accentBarColor);

            Color prev = GUI.contentColor;
            GUI.contentColor = dotColor;
            GUI.Label(new Rect(pillRect.x + 11f, pillRect.y + 5f, 16f, 18f), "●", _boldTextStyle);
            GUI.contentColor = ColTextPrimary;
            GUI.Label(new Rect(pillRect.x + 26f, pillRect.y + 5f, pillRect.width - 34f, 18f), summary, _boldTextStyle);
            GUI.contentColor = prev;
        }

        // =====================================================================
        // 展开态深色 DevTools 窗口
        // =====================================================================

        private void DrawFullWindow(int id)
        {
            LogLevelCounts counts = _ring.GetLevelCounts();
            int errCount = counts.Error + counts.Fatal;

            // 顶部 2px 主题装饰线
            DrawSolidRect(new Rect(1f, 1f, _windowRect.width - 2f, 2f), errCount > 0 ? ColRose : ColSky);

            DrawHeaderBar(counts);
            GUILayout.Space(6f);
            DrawTabBar(counts);
            GUILayout.Space(6f);

            if (_selectedTab == 0)
            {
                DrawConsoleTab(counts);
            }
            else
            {
                DrawSystemInfoTab();
            }

            DrawFooterBar();

            // 右下角缩放手柄
            Rect resizeRect = new Rect(_windowRect.width - 18f, _windowRect.height - 18f, 16f, 16f);
            Color prev = GUI.contentColor;
            GUI.contentColor = ColTextMuted;
            GUI.Label(resizeRect, "◢", _mutedTextStyle);
            GUI.contentColor = prev;

            // 标题栏左侧拖拽窗口，避开右侧操作按钮
            float dragW = Mathf.Max(140f, _windowRect.width - 390f);
            GUI.DragWindow(new Rect(0f, 0f, dragW, 42f));
        }

        private void DrawTabBar(LogLevelCounts counts)
        {
            int errCount = counts.Error + counts.Fatal;
            string consoleTabLabel = errCount > 0
                ? string.Format("Console ({0} · {1} Error)", counts.Total, errCount)
                : string.Format("Console ({0})", counts.Total);

            GUILayout.BeginHorizontal(GUILayout.Height(28f));

            if (GUILayout.Button(consoleTabLabel, _selectedTab == 0 ? _tabActiveStyle : _tabStyle, GUILayout.Height(26f)))
            {
                _selectedTab = 0;
            }

            GUILayout.Space(6f);

            if (GUILayout.Button("System Info", _selectedTab == 1 ? _tabActiveStyle : _tabStyle, GUILayout.Height(26f)))
            {
                if (_selectedTab != 1)
                {
                    _selectedTab = 1;
                    _envDynamicTimer = 0f;
                    if (_envSnapshot == null)
                    {
                        _envSnapshot = SystemEnvironmentSnapshot.Capture();
                    }
                    else
                    {
                        _envSnapshot.RefreshDynamicMetrics();
                    }
                }
            }

            GUILayout.EndHorizontal();
        }

        private void DrawConsoleTab(LogLevelCounts counts)
        {
            DrawLevelFilterRow(counts);
            GUILayout.Space(5f);
            DrawSearchAndModeToolbar();
            GUILayout.Space(6f);

            // 主体区域：虚拟滚动列表 + 可选详情抽屉 + 底部命令行输入栏
            float reservedTop = 182f;
            float reservedBottom = 58f; // Command Bar (28) + spacing (6) + Footer (24)
            float bodyH = Mathf.Max(140f, _windowRect.height - reservedTop - reservedBottom);
            float detailH = _hasSelection ? Mathf.Clamp(bodyH * 0.34f, 128f, 240f) : 0f;
            float listH = Mathf.Max(100f, bodyH - detailH - (_hasSelection ? 6f : 0f));

            Rect listRect = GUILayoutUtility.GetRect(_windowRect.width - 20f, listH, GUILayout.ExpandWidth(true), GUILayout.Height(listH));
            DrawVirtualizedLogList(listRect);

            if (_hasSelection)
            {
                GUILayout.Space(6f);
                Rect detailRect = GUILayoutUtility.GetRect(_windowRect.width - 20f, detailH, GUILayout.ExpandWidth(true), GUILayout.Height(detailH));
                DrawDetailDrawer(detailRect);
            }

            GUILayout.Space(6f);
            DrawCommandBar();
        }

        private void DrawCommandBar()
        {
            Event e = Event.current;
            bool cmdFocused = string.Equals(GUI.GetNameOfFocusedControl(), CommandControlName, StringComparison.Ordinal);
            if (cmdFocused && e != null && e.type == EventType.KeyDown)
            {
                if (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
                {
                    e.Use();
                    SubmitCommand();
                }
                else if (e.keyCode == KeyCode.UpArrow)
                {
                    e.Use();
                    NavigateCommandHistory(-1);
                }
                else if (e.keyCode == KeyCode.DownArrow)
                {
                    e.Use();
                    NavigateCommandHistory(1);
                }
                else if (e.keyCode == KeyCode.Tab)
                {
                    e.Use();
                    string completed = MLogCommandRegistry.Default.AutoComplete(_commandInput);
                    if (!string.IsNullOrEmpty(completed))
                    {
                        _commandInput = completed + " ";
                    }
                }
            }

            GUILayout.BeginHorizontal(GUILayout.Height(26f));
            GUILayout.Label("CMD:", _mutedTextStyle, GUILayout.Width(42f), GUILayout.Height(24f));

            GUI.SetNextControlName(CommandControlName);
            _commandInput = GUILayout.TextField(_commandInput ?? string.Empty, _searchFieldStyle, GUILayout.ExpandWidth(true), GUILayout.Height(24f));

            GUILayout.Space(4f);
            if (GUILayout.Button("Run", _buttonActiveStyle, GUILayout.Width(54f), GUILayout.Height(24f)))
            {
                SubmitCommand();
            }

            if (GUILayout.Button("Help", _buttonStyle, GUILayout.Width(50f), GUILayout.Height(24f)))
            {
                ExecuteCommandWithEcho("help");
            }

            GUILayout.EndHorizontal();
        }

        private void SubmitCommand()
        {
            if (string.IsNullOrWhiteSpace(_commandInput))
            {
                return;
            }

            string cmd = _commandInput.Trim();
            _commandInput = string.Empty;

            if (_commandHistory.Count == 0 || !string.Equals(_commandHistory[_commandHistory.Count - 1], cmd, StringComparison.Ordinal))
            {
                _commandHistory.Add(cmd);
                if (_commandHistory.Count > MaxCommandHistory)
                {
                    _commandHistory.RemoveAt(0);
                }
            }
            _commandHistoryIndex = _commandHistory.Count;

            ExecuteCommandWithEcho(cmd);
        }

        private void ExecuteCommandWithEcho(string cmd)
        {
            LogHub.CommandExecutionDepth++;
            try
            {
                Log.Info("> {0}", cmd);
            }
            finally
            {
                LogHub.CommandExecutionDepth--;
            }

            Log.ExecuteCommand(cmd);
            _autoScroll = true;
            _filterDirty = true;
        }

        private void NavigateCommandHistory(int delta)
        {
            if (_commandHistory.Count == 0) return;

            if (_commandHistoryIndex < 0)
            {
                _commandHistoryIndex = _commandHistory.Count;
            }

            _commandHistoryIndex = Mathf.Clamp(_commandHistoryIndex + delta, 0, _commandHistory.Count);
            _commandInput = _commandHistoryIndex < _commandHistory.Count
                ? _commandHistory[_commandHistoryIndex]
                : string.Empty;
        }

        private void DrawSystemInfoTab()
        {
            if (_envSnapshot == null)
            {
                _envSnapshot = SystemEnvironmentSnapshot.Capture();
            }

            SystemEnvironmentSnapshot env = _envSnapshot;

            // 顶部三联摘要卡（对齐 VFSRuntimeMonitor KPI 卡片视觉）
            float cardW = Mathf.Max(180f, (_windowRect.width - 36f) / 3f);
            GUILayout.BeginHorizontal(GUILayout.Height(74f));

            DrawEnvKpiCard(ColEmerald, cardW, "CPU & MEMORY",
                string.Format("{0} Cores · {1}", env.ProcessorCount, SystemEnvironmentSnapshot.FormatMegabytes(env.SystemMemoryMB)),
                env.DeviceSummary);
            GUILayout.Space(8f);

            DrawEnvKpiCard(ColSky, cardW, "GPU & SHADER",
                string.Format("{0} · {1}", SystemEnvironmentSnapshot.FormatMegabytes(env.GraphicsMemoryMB), SystemEnvironmentSnapshot.FormatShaderLevel(env.ShaderLevel)),
                env.GpuSummary);
            GUILayout.Space(8f);

            DrawEnvKpiCard(ColViolet, cardW, "RUNTIME & DISPLAY",
                env.RuntimeSummary,
                string.Format("Unity {0} · {1}x{2}", Application.unityVersion, Screen.width, Screen.height));

            GUILayout.EndHorizontal();

            GUILayout.Space(6f);

            // 分组详细信息滚动区
            _envScroll = GUILayout.BeginScrollView(_envScroll, _insetBoxStyle, GUILayout.ExpandHeight(true));

            Color[] sectionAccents = { ColSky, ColEmerald, ColViolet, ColAmber };
            for (int sIdx = 0; sIdx < env.Sections.Count; sIdx++)
            {
                SystemInfoSection section = env.Sections[sIdx];

                GUILayout.BeginVertical(_cardStyle);
                Rect secHeaderRect = GUILayoutUtility.GetRect(100f, 22f, GUILayout.ExpandWidth(true));
                Color accent = sectionAccents[sIdx % sectionAccents.Length];
                DrawSolidRect(new Rect(secHeaderRect.x, secHeaderRect.y + 3f, 3f, secHeaderRect.height - 6f), accent);
                GUI.Label(new Rect(secHeaderRect.x + 10f, secHeaderRect.y, secHeaderRect.width - 10f, secHeaderRect.height), section.Title.ToUpperInvariant(), _kpiTitleStyle);

                for (int eIdx = 0; eIdx < section.Entries.Count; eIdx++)
                {
                    SystemInfoEntry entry = section.Entries[eIdx];
                    Rect r = GUILayoutUtility.GetRect(100f, 23f, GUILayout.ExpandWidth(true));
                    GUI.Box(r, GUIContent.none, (eIdx & 1) == 0 ? _rowEvenStyle : _rowOddStyle);
                    GUI.Label(new Rect(r.x + 10f, r.y, 175f, r.height), entry.Key, _mutedTextStyle);
                    GUI.Label(new Rect(r.x + 190f, r.y, Mathf.Max(80f, r.width - 200f), r.height), entry.Value, _rowTextStyle);
                }

                GUILayout.EndVertical();
                GUILayout.Space(6f);
            }

            GUILayout.EndScrollView();
        }

        private void DrawEnvKpiCard(Color accent, float width, string title, string primaryValue, string subText)
        {
            GUILayout.BeginVertical(_cardStyle, GUILayout.Width(width), GUILayout.ExpandHeight(true));
            Rect topLine = GUILayoutUtility.GetRect(width - 20f, 2f);
            DrawSolidRect(topLine, accent);
            GUILayout.Space(3f);
            GUILayout.Label(title, _kpiTitleStyle);
            GUILayout.Label(primaryValue, _kpiValueStyle);
            GUILayout.Label(subText ?? string.Empty, _mutedTextStyle);
            GUILayout.EndVertical();
        }

        private void DrawHeaderBar(LogLevelCounts counts)
        {
            GUILayout.BeginHorizontal(_headerBarStyle, GUILayout.Height(36f));

            int errCount = counts.Error + counts.Fatal;
            Color dotColor = errCount > 0 ? ColRose : (counts.Warning > 0 ? ColAmber : ColEmerald);
            Color prev = GUI.contentColor;
            GUI.contentColor = dotColor;
            GUILayout.Label("●", _boldTextStyle, GUILayout.Width(14f));
            GUI.contentColor = prev;

            GUILayout.Label("NOVA LOG CONSOLE", _titleStyle, GUILayout.ExpandWidth(false));
            GUILayout.Space(8f);

            DrawPill(string.Format("Entries {0}/{1}", _ring.Count, _ring.Capacity), _pillSkyStyle);
            DrawPill(string.Format("{0:F0} FPS", _currentFps), _pillEmeraldStyle);

            GUILayout.FlexibleSpace();

            if (GUILayout.Button("Clear", _buttonStyle, GUILayout.Width(54f), GUILayout.Height(24f)))
            {
                _ring.Clear();
                _messageCache.Clear();
                _hasSelection = false;
                _selectedSequenceId = -1;
                _filterDirty = true;
            }

            if (GUILayout.Button("Open Dir", _buttonStyle, GUILayout.Width(72f), GUILayout.Height(24f)))
            {
                bool ok = Log.OpenLogDirectory();
                ShowToast(ok ? "已打开持久化日志目录" : "日志目录: " + Log.LogDirectory);
            }

            if (GUILayout.Button("Export Zip", _buttonStyle, GUILayout.Width(82f), GUILayout.Height(24f)))
            {
                string zip = Log.ExportRecentLogsToZip();
                ShowToast(string.IsNullOrEmpty(zip) ? "目录暂无可导出的 .log 文件" : "已导出归档: " + zip);
            }

            GUILayout.Space(4f);
            if (GUILayout.Button("-", _buttonStyle, GUILayout.Width(26f), GUILayout.Height(24f)))
            {
                _isExpanded = false;
            }

            if (GUILayout.Button("×", _dangerButtonStyle, GUILayout.Width(26f), GUILayout.Height(24f)))
            {
                SetOverlayEnabled(false);
            }

            GUILayout.EndHorizontal();
        }

        private void DrawLevelFilterRow(LogLevelCounts counts)
        {
            GUILayout.BeginHorizontal(_cardStyle, GUILayout.Height(34f));

            GUILayout.Label("Levels", _mutedTextStyle, GUILayout.Width(44f));
            DrawLevelFilterChip(LogLevel.Trace, counts.Trace);
            GUILayout.Space(4f);
            DrawLevelFilterChip(LogLevel.Debug, counts.Debug);
            GUILayout.Space(4f);
            DrawLevelFilterChip(LogLevel.Info, counts.Info);
            GUILayout.Space(4f);
            DrawLevelFilterChip(LogLevel.Warning, counts.Warning);
            GUILayout.Space(4f);
            DrawLevelFilterChip(LogLevel.Error, counts.Error);
            GUILayout.Space(4f);
            DrawLevelFilterChip(LogLevel.Fatal, counts.Fatal);
            GUILayout.Space(4f);
            DrawCommandFilterChip(counts.Command);

            GUILayout.FlexibleSpace();

            if (GUILayout.Button("All", _buttonStyle, GUILayout.Width(40f), GUILayout.Height(22f)))
            {
                for (int i = 0; i < _levelFilter.Length; i++) _levelFilter[i] = true;
                _showCommands = true;
                _filterDirty = true;
            }

            if (GUILayout.Button("Warn+", _buttonStyle, GUILayout.Width(52f), GUILayout.Height(22f)))
            {
                for (int i = 0; i < _levelFilter.Length; i++) _levelFilter[i] = i >= (int)LogLevel.Warning;
                _showCommands = false;
                _filterDirty = true;
            }

            GUILayout.EndHorizontal();
        }

        private void DrawCommandFilterChip(int count)
        {
            string label = string.Format("Cmd ({0})", count);
            GUIStyle chipStyle = _showCommands ? _pillVioletStyle : _pillOffStyle;
            _measureContent.text = label;
            float w = Mathf.Max(64f, chipStyle.CalcSize(_measureContent).x + 12f);

            if (GUILayout.Button(label, chipStyle, GUILayout.Width(w), GUILayout.Height(22f)))
            {
                _showCommands = !_showCommands;
                _filterDirty = true;
            }
        }

        private void DrawLevelFilterChip(LogLevel level, int count)
        {
            int idx = (int)level;
            bool active = _levelFilter[idx];
            string label = string.Format("{0} ({1})", Utf8LogFormatter.GetLevelDisplayName(level), count);
            GUIStyle chipStyle = active ? GetLevelPillStyle(level) : _pillOffStyle;

            _measureContent.text = label;
            float w = Mathf.Max(68f, chipStyle.CalcSize(_measureContent).x + 12f);

            if (GUILayout.Button(label, chipStyle, GUILayout.Width(w), GUILayout.Height(22f)))
            {
                _levelFilter[idx] = !active;
                _filterDirty = true;
            }
        }

        private void DrawSearchAndModeToolbar()
        {
            GUILayout.BeginHorizontal(GUILayout.Height(26f));

            GUILayout.Label("Search", _mutedTextStyle, GUILayout.Width(46f));
            string newSearch = GUILayout.TextField(_searchText ?? string.Empty, _searchFieldStyle, GUILayout.ExpandWidth(true), GUILayout.Height(24f));
            if (!string.Equals(newSearch, _searchText, StringComparison.Ordinal))
            {
                _searchText = newSearch;
                _filterDirty = true;
            }

            if (!string.IsNullOrEmpty(_searchText))
            {
                if (GUILayout.Button("×", _buttonStyle, GUILayout.Width(24f), GUILayout.Height(24f)))
                {
                    _searchText = string.Empty;
                    _filterDirty = true;
                }
            }

            GUILayout.Space(8f);

            if (GUILayout.Button(_useRegex ? "Regex: ON" : "Regex", _useRegex ? _buttonActiveStyle : _buttonStyle, GUILayout.Width(76f), GUILayout.Height(24f)))
            {
                _useRegex = !_useRegex;
                _filterDirty = true;
            }

            if (GUILayout.Button(_collapseDuplicates ? "Collapse: ON" : "Collapse", _collapseDuplicates ? _buttonActiveStyle : _buttonStyle, GUILayout.Width(90f), GUILayout.Height(24f)))
            {
                _collapseDuplicates = !_collapseDuplicates;
                _filterDirty = true;
            }

            if (GUILayout.Button(_autoScroll ? "Auto-Scroll: ON" : "Auto-Scroll", _autoScroll ? _buttonActiveStyle : _buttonStyle, GUILayout.Width(104f), GUILayout.Height(24f)))
            {
                _autoScroll = !_autoScroll;
            }

            GUILayout.EndHorizontal();
        }

        private void DrawVirtualizedLogList(Rect outerRect)
        {
            GUI.Box(outerRect, GUIContent.none, _insetBoxStyle);

            int totalRows = _displayRows.Count;
            float innerPad = 4f;
            Rect scrollViewport = new Rect(
                outerRect.x + innerPad,
                outerRect.y + innerPad,
                outerRect.width - innerPad * 2f,
                outerRect.height - innerPad * 2f);
            if (scrollViewport.height > 20f)
            {
                _lastListViewportHeight = scrollViewport.height;
            }

            float contentHeight = totalRows * RowHeight;
            Rect viewRect = new Rect(0f, 0f, Mathf.Max(100f, scrollViewport.width - 18f), Mathf.Max(scrollViewport.height, contentHeight));

            if (_autoScroll && Event.current.type == EventType.Layout)
            {
                _listScroll.y = Mathf.Max(0f, contentHeight - scrollViewport.height);
            }

            Vector2 prevScroll = _listScroll;
            _listScroll = GUI.BeginScrollView(scrollViewport, _listScroll, viewRect);

            if (Event.current.type == EventType.ScrollWheel && _listScroll.y < prevScroll.y - 1f)
            {
                _autoScroll = false;
            }

            if (totalRows == 0)
            {
                GUI.Label(new Rect(12f, 12f, viewRect.width - 24f, 22f), "暂无匹配的日志条目", _mutedTextStyle);
            }
            else
            {
                int first = Mathf.Max(0, Mathf.FloorToInt(_listScroll.y / RowHeight) - 1);
                int last = Mathf.Min(totalRows - 1, Mathf.CeilToInt((_listScroll.y + scrollViewport.height) / RowHeight) + 1);

                for (int i = first; i <= last; i++)
                {
                    DisplayRow row = _displayRows[i];
                    Rect rowRect = new Rect(0f, i * RowHeight + 1f, viewRect.width, RowHeight - 2f);
                    bool selected = _hasSelection && row.Meta.SequenceId == _selectedSequenceId;

                    // 使用 GUI.Box 正确执行 9-Slice 圆角缩放（避免 GUI.DrawTexture 拉伸圆角变形）+ 左侧 3px 语义色条
                    GUIStyle rowBgStyle = selected ? _rowSelectedStyle : ((i & 1) == 0 ? _rowEvenStyle : _rowOddStyle);
                    GUI.Box(rowRect, GUIContent.none, rowBgStyle);
                    Color rowAccent = row.Meta.IsCommand ? ColViolet : GetLevelAccentColor(row.Meta.Level);
                    DrawSolidRect(new Rect(rowRect.x + 2f, rowRect.y + 4f, 3f, rowRect.height - 8f), rowAccent);

                    // 全行点击选择
                    if (GUI.Button(rowRect, GUIContent.none, GUIStyle.none))
                    {
                        SelectRow(row.Meta);
                    }

                    float x = rowRect.x + 11f;

                    // 1) 时间戳（选中行提亮对比度）
                    DateTime local = new DateTime(row.Meta.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime();
                    string timeStr = local.ToString("HH:mm:ss.fff");
                    GUI.Label(new Rect(x, rowRect.y, 76f, rowRect.height), timeStr, selected ? _rowTimeSelectedStyle : _mutedTextStyle);
                    x += 80f;

                    // 2) 全称语义胶囊（Cmd 或 Trace / Debug / Info / Warning / Error / Fatal）
                    string badgeName = row.Meta.IsCommand ? "Cmd" : Utf8LogFormatter.GetLevelDisplayName(row.Meta.Level);
                    GUIStyle badgePill = row.Meta.IsCommand ? _pillVioletStyle : GetLevelPillStyle(row.Meta.Level);
                    const float levelPillW = 64f;
                    GUI.Label(new Rect(x, rowRect.y + 3f, levelPillW, rowRect.height - 6f), badgeName, badgePill);
                    x += levelPillW + 8f;

                    // 3) 右侧折叠次数胶囊（开启 Collapse 且重复 > 1 时显示）
                    float rightReserve = 8f;
                    if (row.RepeatCount > 1)
                    {
                        string countText = "×" + row.RepeatCount;
                        float badgeW = Mathf.Max(34f, _pillVioletStyle.CalcSize(new GUIContent(countText)).x + 8f);
                        GUI.Label(new Rect(rowRect.width - badgeW - 6f, rowRect.y + 3f, badgeW, rowRect.height - 6f), countText, _pillVioletStyle);
                        rightReserve = badgeW + 14f;
                    }

                    // 4) 日志正文单行预览
                    string msg = GetCachedMessage(row.Meta.SequenceId);
                    string singleLine = MakeSingleLinePreview(msg, 240);
                    Color prevColor = GUI.contentColor;
                    GUI.contentColor = row.Meta.IsCommand
                        ? new Color(0.84f, 0.78f, 1.00f, 1f)
                        : (row.Meta.Level >= LogLevel.Warning ? GetLevelTextTint(row.Meta.Level) : ColTextPrimary);
                    GUI.Label(
                        new Rect(x, rowRect.y, Mathf.Max(40f, rowRect.width - x - rightReserve), rowRect.height),
                        singleLine,
                        selected ? _rowTextSelectedStyle : _rowTextStyle);
                    GUI.contentColor = prevColor;
                }
            }

            GUI.EndScrollView();
        }

        private void DrawDetailDrawer(Rect rect)
        {
            GUI.Box(rect, GUIContent.none, _cardStyle);
            // 左侧 3px 级别主题色条
            Color detailAccent = _selectedMeta.IsCommand ? ColViolet : GetLevelAccentColor(_selectedMeta.Level);
            DrawSolidRect(new Rect(rect.x + 1f, rect.y + 4f, 3f, rect.height - 8f), detailAccent);

            float padX = 12f;
            float topY = rect.y + 6f;

            // 头部信息：全称语义胶囊 + 完整时间 + 帧号 + 线程号 + Locate / Copy / Close
            string detailBadge = _selectedMeta.IsCommand ? "Cmd" : Utf8LogFormatter.GetLevelDisplayName(_selectedMeta.Level);
            GUIStyle detailPill = _selectedMeta.IsCommand ? _pillVioletStyle : GetLevelPillStyle(_selectedMeta.Level);
            GUI.Label(new Rect(rect.x + padX, topY + 2f, 66f, 20f), detailBadge, detailPill);

            DateTime local = new DateTime(_selectedMeta.TimestampUtcTicks, DateTimeKind.Utc).ToLocalTime();
            string metaText = string.Format(
                "{0:yyyy-MM-dd HH:mm:ss.fff}   ·   Frame {1}   ·   Thread {2}",
                local,
                _selectedMeta.FrameCount,
                _selectedMeta.ThreadId);
            GUI.Label(new Rect(rect.x + padX + 74f, topY, rect.width - 290f, 24f), metaText, _boldTextStyle);

            if (GUI.Button(new Rect(rect.x + rect.width - 186f, topY, 60f, 22f), "Locate", _buttonActiveStyle))
            {
                LocateSelectedInContext();
            }

            if (GUI.Button(new Rect(rect.x + rect.width - 122f, topY, 56f, 22f), "Copy", _buttonStyle))
            {
                string full = string.IsNullOrEmpty(_selectedStack)
                    ? _selectedMessage
                    : _selectedMessage + "\n" + _selectedStack;
                GUIUtility.systemCopyBuffer = full;
                ShowToast("已复制完整日志与堆栈到剪贴板");
            }

            if (GUI.Button(new Rect(rect.x + rect.width - 62f, topY, 52f, 22f), "Close", _buttonStyle))
            {
                _hasSelection = false;
                _selectedSequenceId = -1;
                return;
            }

            // 内容区
            Rect bodyOuter = new Rect(rect.x + padX, topY + 28f, rect.width - padX - 10f, rect.height - 40f);
            GUI.Box(bodyOuter, GUIContent.none, _insetBoxStyle);

            string body = string.IsNullOrEmpty(_selectedStack)
                ? _selectedMessage
                : _selectedMessage + "\n\n--- StackTrace ---\n" + _selectedStack;

            Rect scrollOuter = new Rect(bodyOuter.x + 4f, bodyOuter.y + 4f, bodyOuter.width - 8f, bodyOuter.height - 8f);
            float contentW = Mathf.Max(100f, scrollOuter.width - 18f);
            float contentH = Mathf.Max(scrollOuter.height, _detailTextStyle.CalcHeight(new GUIContent(body), contentW) + 8f);

            _detailScroll = GUI.BeginScrollView(scrollOuter, _detailScroll, new Rect(0f, 0f, contentW, contentH));
            GUI.TextArea(new Rect(0f, 0f, contentW, contentH), body, _detailTextStyle);
            GUI.EndScrollView();
        }

        private void DrawFooterBar()
        {
            GUILayout.Space(4f);
            GUILayout.BeginHorizontal(GUILayout.Height(18f));

            bool hasToast = !string.IsNullOrEmpty(_toastMessage) && Time.realtimeSinceStartup <= _toastExpireTime;
            if (hasToast)
            {
                Color prev = GUI.contentColor;
                GUI.contentColor = ColSky;
                GUILayout.Label("● " + _toastMessage, _boldTextStyle);
                GUI.contentColor = prev;
            }
            else
            {
                string activePath = Log.CurrentLogFilePath;
                string footerText = string.IsNullOrEmpty(activePath)
                    ? "Editor Preview Mode (No Disk Write)  ·  Persistent Dir: " + Log.LogDirectory
                    : "Active Log: " + activePath;
                GUILayout.Label(footerText, _mutedTextStyle);
            }

            GUILayout.FlexibleSpace();
            GUILayout.Label("Drag header to move · Drag corner to resize", _mutedTextStyle, GUILayout.ExpandWidth(false));
            GUILayout.Space(18f);
            GUILayout.EndHorizontal();
        }

        // =====================================================================
        // 数据同步与筛选
        // =====================================================================

        private void SelectRow(RingEntryView meta)
        {
            _selectedSequenceId = meta.SequenceId;
            _selectedMeta = meta;
            _hasSelection = _ring.TryReadEntryText(meta.SequenceId, out _selectedMessage, out _selectedStack);
            _detailScroll = Vector2.zero;
        }

        /// <summary>
        /// 清除级别/搜索/折叠过滤并关闭自动滚底，立即将列表滚动居中定位到当前选中日志的完整上下文。
        /// </summary>
        private void LocateSelectedInContext()
        {
            if (!_hasSelection) return;

            for (int i = 0; i < _levelFilter.Length; i++)
            {
                _levelFilter[i] = true;
            }
            _showCommands = true;

            _searchText = string.Empty;
            _collapseDuplicates = false;
            _autoScroll = false;
            _filterDirty = true;
            SyncFromRingIfNeeded();

            int targetIdx = -1;
            for (int i = 0; i < _displayRows.Count; i++)
            {
                if (_displayRows[i].Meta.SequenceId == _selectedSequenceId)
                {
                    targetIdx = i;
                    break;
                }
            }

            if (targetIdx >= 0)
            {
                float maxScroll = Mathf.Max(0f, _displayRows.Count * RowHeight - _lastListViewportHeight);
                float centered = targetIdx * RowHeight - (_lastListViewportHeight * 0.5f) + (RowHeight * 0.5f);
                _listScroll.y = Mathf.Clamp(centered, 0f, maxScroll);

                if (_ring.IsProtectedErrorOnly(_selectedSequenceId))
                {
                    ShowToast("已定位（该错误来自保护环，周围早期普通日志已滚动覆盖）");
                }
                else
                {
                    ShowToast(string.Format("已还原上下文并定位（第 {0} / {1} 条）", targetIdx + 1, _displayRows.Count));
                }
            }
            else
            {
                ShowToast("该条日志已被环形缓冲覆盖");
            }
        }

        private void SyncFromRingIfNeeded()
        {
            long rev = _ring.Revision;
            if (rev == _lastSyncedRevision && !_filterDirty)
            {
                return;
            }

            if (rev != _lastSyncedRevision)
            {
                _ring.CopySnapshotHeaders(_rawSnapshot, out _lastSyncedRevision);
                if (_rawSnapshot.Count == 0)
                {
                    _messageCache.Clear();
                    _hasSelection = false;
                    _selectedSequenceId = -1;
                }
            }

            _filterDirty = false;
            _displayRows.Clear();
            _collapseMap.Clear();

            bool hasSearch = !string.IsNullOrEmpty(_searchText);
            Regex regex = null;
            if (hasSearch && _useRegex)
            {
                try
                {
                    regex = new Regex(_searchText, RegexOptions.IgnoreCase);
                }
                catch
                {
                    regex = null;
                }
            }

            for (int i = 0; i < _rawSnapshot.Count; i++)
            {
                RingEntryView item = _rawSnapshot[i];
                if (item.IsCommand)
                {
                    if (!_showCommands)
                    {
                        continue;
                    }
                }
                else
                {
                    int lvlIdx = (int)item.Level;
                    if (lvlIdx < 0 || lvlIdx >= _levelFilter.Length || !_levelFilter[lvlIdx])
                    {
                        continue;
                    }
                }

                if (hasSearch)
                {
                    string msg = GetCachedMessage(item.SequenceId);
                    if (regex != null)
                    {
                        if (!regex.IsMatch(msg)) continue;
                    }
                    else
                    {
                        if (msg.IndexOf(_searchText, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    }
                }

                if (_collapseDuplicates)
                {
                    if (_collapseMap.TryGetValue(item.CollapseHash64, out int existingIdx))
                    {
                        DisplayRow existing = _displayRows[existingIdx];
                        existing.Meta = item;
                        existing.RepeatCount++;
                        _displayRows[existingIdx] = existing;
                    }
                    else
                    {
                        _collapseMap[item.CollapseHash64] = _displayRows.Count;
                        _displayRows.Add(new DisplayRow { Meta = item, RepeatCount = 1 });
                    }
                }
                else
                {
                    _displayRows.Add(new DisplayRow { Meta = item, RepeatCount = 1 });
                }
            }
        }

        private string GetCachedMessage(long sequenceId)
        {
            if (_messageCache.TryGetValue(sequenceId, out string cached))
            {
                return cached;
            }

            if (_messageCache.Count >= MaxTextCacheEntries)
            {
                _messageCache.Clear();
            }

            string decoded = _ring.TryReadMessageText(sequenceId, out string msg) ? msg : string.Empty;
            _messageCache[sequenceId] = decoded;
            return decoded;
        }

        private static string MakeSingleLinePreview(string text, int maxChars)
        {
            if (string.IsNullOrEmpty(text)) return string.Empty;
            int nl = text.IndexOf('\n');
            int len = nl >= 0 ? nl : text.Length;
            if (len > 0 && text[len - 1] == '\r') len--;
            bool clipped = len > maxChars || nl >= 0;
            if (len > maxChars) len = maxChars;
            return clipped ? text.Substring(0, len) + "..." : (len == text.Length ? text : text.Substring(0, len));
        }

        private void ShowToast(string msg)
        {
            _toastMessage = msg;
            _toastExpireTime = Time.realtimeSinceStartup + 3.5f;
        }

        // =====================================================================
        // 窗口尺寸与缩放
        // =====================================================================

        private void EnsureWindowInitialized()
        {
            if (_windowInitialized) return;
            _windowInitialized = true;
            float w = Mathf.Clamp(Screen.width * 0.84f, MinWinWidth, 1140f);
            float h = Mathf.Clamp(Screen.height * 0.74f, MinWinHeight, 700f);
            _windowRect = new Rect((Screen.width - w) * 0.5f, Mathf.Max(18f, (Screen.height - h) * 0.35f), w, h);
        }

        private void HandleWindowResize()
        {
            Event e = Event.current;
            if (e == null) return;

            Rect resizeHandle = new Rect(_windowRect.xMax - 20f, _windowRect.yMax - 20f, 20f, 20f);
            if (e.type == EventType.MouseDown && e.button == 0 && resizeHandle.Contains(e.mousePosition))
            {
                _isResizing = true;
                _resizeStartMouse = e.mousePosition;
                _resizeStartSize = _windowRect.size;
                e.Use();
            }
            else if (_isResizing && e.type == EventType.MouseDrag)
            {
                Vector2 delta = e.mousePosition - _resizeStartMouse;
                _windowRect.width = Mathf.Max(MinWinWidth, _resizeStartSize.x + delta.x);
                _windowRect.height = Mathf.Max(MinWinHeight, _resizeStartSize.y + delta.y);
                e.Use();
            }
            else if (_isResizing && e.type == EventType.MouseUp)
            {
                _isResizing = false;
            }
        }

        private static void ClampRectToScreen(ref Rect rect, float minW, float minH)
        {
            float availW = Mathf.Max(360f, Screen.width - 16f);
            float availH = Mathf.Max(260f, Screen.height - 16f);
            float effectiveMinW = Mathf.Min(minW, availW);
            float effectiveMinH = Mathf.Min(minH, availH);
            rect.width = Mathf.Clamp(rect.width, effectiveMinW, availW);
            rect.height = Mathf.Clamp(rect.height, effectiveMinH, availH);
            rect.x = Mathf.Clamp(rect.x, 4f, Mathf.Max(4f, Screen.width - rect.width - 4f));
            rect.y = Mathf.Clamp(rect.y, 4f, Mathf.Max(4f, Screen.height - rect.height - 4f));
        }

        // =====================================================================
        // 语义配色与 9-Slice 圆角纹理样式初始化（对齐 VFSRuntimeMonitor）
        // =====================================================================

        private void DrawPill(string text, GUIStyle style)
        {
            GUILayout.Label(text, style, GUILayout.ExpandWidth(false), GUILayout.Height(20f));
        }

        private void DrawSolidRect(Rect rect, Color color)
        {
            Color prev = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(rect, _texSolidWhite);
            GUI.color = prev;
        }

        private GUIStyle GetLevelPillStyle(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Trace:   return _pillSlateStyle;
                case LogLevel.Debug:   return _pillSkyStyle;
                case LogLevel.Info:    return _pillEmeraldStyle;
                case LogLevel.Warning: return _pillAmberStyle;
                case LogLevel.Error:   return _pillRoseStyle;
                case LogLevel.Fatal:   return _pillFuchsiaStyle;
                default:               return _pillSlateStyle;
            }
        }

        private static Color GetLevelAccentColor(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Trace:   return ColSlate;
                case LogLevel.Debug:   return ColSky;
                case LogLevel.Info:    return ColEmerald;
                case LogLevel.Warning: return ColAmber;
                case LogLevel.Error:   return ColRose;
                case LogLevel.Fatal:   return ColFuchsia;
                default:               return ColSlate;
            }
        }

        private static Color GetLevelTextTint(LogLevel level)
        {
            switch (level)
            {
                case LogLevel.Warning: return new Color(0.99f, 0.87f, 0.55f, 1f);
                case LogLevel.Error:   return new Color(1.00f, 0.68f, 0.72f, 1f);
                case LogLevel.Fatal:   return new Color(1.00f, 0.62f, 0.88f, 1f);
                default:               return ColTextPrimary;
            }
        }

        private void EnsureStyles()
        {
            if (_stylesReady) return;
            _stylesReady = true;

            _texSolidWhite = CreateSolidTexture(Color.white);
            _texWindow = CreateRoundedTexture(16, ColWindowBg, ColWindowBorder, 5);
            _texHeader = CreateRoundedTexture(16, ColHeaderBg, ColCardBorder, 4);
            _texCard = CreateRoundedTexture(16, ColCardBg, ColCardBorder, 5);
            _texInset = CreateRoundedTexture(12, ColRowInset, ColCardBorder, 4);
            _texRowEven = CreateRoundedTexture(12, ColRowEven, new Color(0.13f, 0.17f, 0.25f, 0.45f), 3);
            _texRowOdd = CreateRoundedTexture(12, ColRowOdd, new Color(0.15f, 0.20f, 0.29f, 0.55f), 3);
            _texRowSelected = CreateRoundedTexture(12, ColRowSelected, ColRowSelectedBorder, 3);
            _texBtnNormal = CreateRoundedTexture(12, ColBtnNormal, ColBtnBorder, 4);
            _texBtnHover = CreateRoundedTexture(12, ColBtnHover, ColSky, 4);
            _texBtnActive = CreateRoundedTexture(12, ColBtnActive, ColSky, 4);
            _texBtnDanger = CreateRoundedTexture(12, ColRoseBg, ColRose, 4);
            _texInput = CreateRoundedTexture(12, ColInputBg, ColBtnBorder, 4);
            _texTopPill = CreateRoundedTexture(16, new Color(0.08f, 0.11f, 0.17f, 0.94f), ColWindowBorder, 6);
            _texTopPillHover = CreateRoundedTexture(16, new Color(0.12f, 0.17f, 0.26f, 0.98f), ColSky, 6);

            _texPillSlate = CreateRoundedTexture(12, ColSlateBg, new Color(ColSlate.r, ColSlate.g, ColSlate.b, 0.45f), 4);
            _texPillSky = CreateRoundedTexture(12, ColSkyBg, new Color(ColSky.r, ColSky.g, ColSky.b, 0.45f), 4);
            _texPillEmerald = CreateRoundedTexture(12, ColEmeraldBg, new Color(ColEmerald.r, ColEmerald.g, ColEmerald.b, 0.45f), 4);
            _texPillAmber = CreateRoundedTexture(12, ColAmberBg, new Color(ColAmber.r, ColAmber.g, ColAmber.b, 0.50f), 4);
            _texPillRose = CreateRoundedTexture(12, ColRoseBg, new Color(ColRose.r, ColRose.g, ColRose.b, 0.55f), 4);
            _texPillFuchsia = CreateRoundedTexture(12, ColFuchsiaBg, new Color(ColFuchsia.r, ColFuchsia.g, ColFuchsia.b, 0.55f), 4);
            _texPillViolet = CreateRoundedTexture(12, ColVioletBg, new Color(ColViolet.r, ColViolet.g, ColViolet.b, 0.50f), 4);
            _texPillMutedOff = CreateRoundedTexture(12, new Color(0.09f, 0.12f, 0.17f, 0.85f), new Color(0.18f, 0.23f, 0.32f, 0.65f), 4);

            _windowStyle = new GUIStyle
            {
                normal = { background = _texWindow, textColor = ColTextPrimary },
                border = new RectOffset(6, 6, 6, 6),
                padding = new RectOffset(10, 10, 8, 8),
            };

            _headerBarStyle = new GUIStyle
            {
                normal = { background = _texHeader, textColor = ColTextPrimary },
                border = new RectOffset(5, 5, 5, 5),
                padding = new RectOffset(10, 8, 5, 5),
                alignment = TextAnchor.MiddleLeft,
            };

            _cardStyle = new GUIStyle
            {
                normal = { background = _texCard, textColor = ColTextPrimary },
                border = new RectOffset(6, 6, 6, 6),
                padding = new RectOffset(10, 10, 5, 5),
            };

            _insetBoxStyle = new GUIStyle
            {
                normal = { background = _texInset, textColor = ColTextSecondary },
                border = new RectOffset(5, 5, 5, 5),
                padding = new RectOffset(4, 4, 4, 4),
            };

            _titleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                normal = { textColor = ColTextPrimary },
                alignment = TextAnchor.MiddleLeft,
            };

            _boldTextStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                normal = { textColor = ColTextPrimary },
                alignment = TextAnchor.MiddleLeft,
            };

            _mutedTextStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                normal = { textColor = ColTextMuted },
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
            };

            _buttonStyle = new GUIStyle
            {
                normal = { background = _texBtnNormal, textColor = ColTextPrimary },
                hover = { background = _texBtnHover, textColor = Color.white },
                active = { background = _texBtnActive, textColor = Color.white },
                border = new RectOffset(5, 5, 5, 5),
                padding = new RectOffset(8, 8, 2, 2),
                margin = new RectOffset(2, 2, 1, 1),
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
            };

            _buttonActiveStyle = new GUIStyle(_buttonStyle)
            {
                normal = { background = _texBtnActive, textColor = Color.white },
                hover = { background = _texBtnActive, textColor = Color.white },
            };

            _dangerButtonStyle = new GUIStyle(_buttonStyle)
            {
                normal = { background = _texBtnNormal, textColor = ColTextSecondary },
                hover = { background = _texBtnDanger, textColor = ColRose },
                active = { background = _texBtnDanger, textColor = Color.white },
            };

            _tabStyle = new GUIStyle(_buttonStyle)
            {
                fontSize = 11,
                normal = { background = _texHeader, textColor = ColTextSecondary },
                hover = { background = _texBtnHover, textColor = ColTextPrimary },
            };

            _tabActiveStyle = new GUIStyle(_tabStyle)
            {
                normal = { background = _texBtnActive, textColor = Color.white },
                hover = { background = _texBtnActive, textColor = Color.white },
            };

            _kpiTitleStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                normal = { textColor = ColTextSecondary },
                margin = new RectOffset(0, 0, 0, 2),
            };

            _kpiValueStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 13,
                fontStyle = FontStyle.Bold,
                normal = { textColor = ColTextPrimary },
                clipping = TextClipping.Clip,
                wordWrap = false,
                margin = new RectOffset(0, 0, 0, 2),
            };

            _searchFieldStyle = new GUIStyle(GUI.skin.textField)
            {
                normal = { background = _texInput, textColor = ColTextPrimary },
                focused = { background = _texInput, textColor = Color.white },
                border = new RectOffset(5, 5, 5, 5),
                padding = new RectOffset(8, 8, 4, 4),
                fontSize = 11,
            };

            _topPillStyle = new GUIStyle
            {
                normal = { background = _texTopPill, textColor = ColTextPrimary },
                hover = { background = _texTopPillHover, textColor = Color.white },
                active = { background = _texBtnActive, textColor = Color.white },
                border = new RectOffset(7, 7, 7, 7),
            };

            _rowEvenStyle = new GUIStyle
            {
                normal = { background = _texRowEven },
                border = new RectOffset(4, 4, 4, 4),
            };

            _rowOddStyle = new GUIStyle
            {
                normal = { background = _texRowOdd },
                border = new RectOffset(4, 4, 4, 4),
            };

            _rowSelectedStyle = new GUIStyle
            {
                normal = { background = _texRowSelected },
                border = new RectOffset(4, 4, 4, 4),
            };

            _rowTextStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                alignment = TextAnchor.MiddleLeft,
                clipping = TextClipping.Clip,
                wordWrap = false,
                normal = { textColor = ColTextPrimary },
                padding = new RectOffset(2, 4, 0, 0),
            };

            _rowTextSelectedStyle = new GUIStyle(_rowTextStyle)
            {
                fontStyle = FontStyle.Bold,
            };

            _rowTimeSelectedStyle = new GUIStyle(_mutedTextStyle)
            {
                normal = { textColor = new Color(0.78f, 0.88f, 0.98f, 1f) },
            };

            _detailTextStyle = new GUIStyle(GUI.skin.textArea)
            {
                fontSize = 11,
                wordWrap = true,
                normal = { background = _texInset, textColor = ColTextPrimary },
                focused = { background = _texInset, textColor = Color.white },
                padding = new RectOffset(6, 6, 4, 4),
            };

            _pillSlateStyle = CreatePillStyle(_texPillSlate, ColSlate);
            _pillSkyStyle = CreatePillStyle(_texPillSky, ColSky);
            _pillEmeraldStyle = CreatePillStyle(_texPillEmerald, ColEmerald);
            _pillAmberStyle = CreatePillStyle(_texPillAmber, ColAmber);
            _pillRoseStyle = CreatePillStyle(_texPillRose, ColRose);
            _pillFuchsiaStyle = CreatePillStyle(_texPillFuchsia, ColFuchsia);
            _pillVioletStyle = CreatePillStyle(_texPillViolet, ColViolet);
            _pillOffStyle = CreatePillStyle(_texPillMutedOff, ColTextMuted);
        }

        private static GUIStyle CreatePillStyle(Texture2D bg, Color textColor)
        {
            return new GUIStyle
            {
                normal = { background = bg, textColor = textColor },
                hover = { background = bg, textColor = Color.white },
                active = { background = bg, textColor = Color.white },
                border = new RectOffset(5, 5, 5, 5),
                padding = new RectOffset(7, 7, 2, 2),
                margin = new RectOffset(2, 2, 1, 1),
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
            };
        }

        private Texture2D CreateSolidTexture(Color color)
        {
            Texture2D tex = new Texture2D(2, 2, TextureFormat.RGBA32, mipChain: false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point,
            };
            Color[] pixels = { color, color, color, color };
            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            _createdTextures.Add(tex);
            return tex;
        }

        private Texture2D CreateRoundedTexture(int size, Color fill, Color border, int radius)
        {
            Texture2D tex = new Texture2D(size, size, TextureFormat.RGBA32, mipChain: false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };

            Color[] pixels = new Color[size * size];
            float r = Mathf.Max(1f, radius);
            float maxCoord = size - 1f;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x < r ? (r - x) : (x > maxCoord - r ? (x - (maxCoord - r)) : 0f);
                    float dy = y < r ? (r - y) : (y > maxCoord - r ? (y - (maxCoord - r)) : 0f);
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);

                    Color c;
                    if (dist > r + 0.5f)
                    {
                        c = Color.clear;
                    }
                    else if (dist > r - 1.1f || x == 0 || y == 0 || x == size - 1 || y == size - 1)
                    {
                        float aa = dist > r - 0.5f ? Mathf.Clamp01(r + 0.5f - dist) : 1f;
                        c = new Color(border.r, border.g, border.b, border.a * aa);
                    }
                    else
                    {
                        c = fill;
                    }

                    pixels[y * size + x] = c;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(updateMipmaps: false, makeNoLongerReadable: true);
            _createdTextures.Add(tex);
            return tex;
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(_instance, this))
            {
                _instance = null;
            }

            for (int i = 0; i < _createdTextures.Count; i++)
            {
                if (_createdTextures[i] != null)
                {
                    Destroy(_createdTextures[i]);
                }
            }
            _createdTextures.Clear();
            _stylesReady = false;
        }
    }
}
