using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace UniLex;

public sealed partial class MainWindow : Window
{
    private const string RepoOwner = "IASUI";
    private const string RepoName = "UniLex";
    private const int MinWindowWidth = 880;
    private const int MinWindowHeight = 620;

    private static string CurrentVersion
    {
        get
        {
            var infoVer = typeof(MainWindow).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(infoVer))
            {
                return infoVer.Split('+')[0].Trim();
            }
            var v = typeof(MainWindow).Assembly.GetName().Version;
            return v is null ? "1.5.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    private readonly string _installRoot;
    private readonly bool _isPortableMode;
    private readonly string _storagePointerPath;
    private string? _customDataDir;
    private string? _customCacheDir;
    private string _cacheDir = "";
    private string _dataDir = "";
    private LocalStoreService _store = null!;

    private UserSettings _settings = new();
    private List<ManagedGameRecord> _gamesHistory = [];
    private GameInfoDto? _lastGameInfo;
    private GameIniConfigDto? _lastGameIni;
    private AppUpdateDto? _pendingAppUpdate;
    private List<IniEntryDto> _loadedIniEntries = [];
    private readonly Dictionary<string, IniEntryDto> _modifiedExtraIni = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IniEntryDto> _modifiedGlobalExtraIni = new(StringComparer.OrdinalIgnoreCase);
    private bool _editingGlobalScope = true;
    private int _activeConfigTab = 0;
    private bool _isBusy;
    private bool _isInitializing = true;
    private readonly TranslationBridgeService _bridge = new();
    private readonly LocalAiModelService _localAi = new();
    private CancellationTokenSource? _modelOpCts;
    private SubclassProc? _subclassProc;

    private const uint WM_GETMINMAXINFO = 0x0024;
    private const nuint MinSizeSubclassId = 1001;

    private delegate nint SubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam, nuint uIdSubclass, nuint dwRefData);

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT ptReserved;
        public POINT ptMaxSize;
        public POINT ptMaxPosition;
        public POINT ptMinTrackSize;
        public POINT ptMaxTrackSize;
    }

    [DllImport("comctl32.dll", SetLastError = true)]
    private static extern bool SetWindowSubclass(nint hWnd, SubclassProc pfnSubclass, nuint uIdSubclass, nuint dwRefData);

    [DllImport("comctl32.dll")]
    private static extern nint DefSubclassProc(nint hWnd, uint uMsg, nuint wParam, nint lParam);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(nint hWnd);

    public MainWindow()
    {
        this.InitializeComponent();

        _installRoot = ResolveInstallRoot();
        bool hasPortableMarker = File.Exists(Path.Combine(_installRoot, ".portable"));
        bool isSetupInstalled = File.Exists(Path.Combine(_installRoot, "unins000.exe"));
        // Setup 安装版始终保持标准模式；清理旧版自更新误带入的 .portable 标记
        if (isSetupInstalled && hasPortableMarker)
        {
            try { File.Delete(Path.Combine(_installRoot, ".portable")); } catch { }
            hasPortableMarker = false;
        }
        _isPortableMode = !isSetupInstalled && (hasPortableMarker || Directory.Exists(Path.Combine(_installRoot, "data")));

        var roamingRoot = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        _storagePointerPath = _isPortableMode
            ? Path.Combine(_installRoot, "storage.json")
            : Path.Combine(roamingRoot, "UniLex", "storage.json");

        (_customDataDir, _customCacheDir) = ReadCustomStorageDirs(_storagePointerPath);
        ResolveActiveStoragePaths();

        if (!_isPortableMode && string.IsNullOrWhiteSpace(_customDataDir) && string.IsNullOrWhiteSpace(_customCacheDir))
        {
            MigrateLegacyInstallDataIfNeeded(_installRoot, _dataDir, _cacheDir);
        }

        _store = new LocalStoreService(_dataDir);

        VersionBadge.Text = $"v{CurrentVersion}";
        AboutTitleText.Text = $"UniLex · 译典 v{CurrentVersion}";
        UpdateStorageModeUi();

        LoadLocalState();
        ConfigureWindowChrome();
        ApplyThemeFromSettings();
        ApplyConfigScopeVisuals();
        UpdateConfigPageHeader();
        RenderAllIniEntries("");
        UpdateAdvancedSummary();
        _isInitializing = false;

        RootGrid.ActualThemeChanged += (_, _) => SyncTitleBarColors();
        SyncTitleBarColors();

        // 启动时兜底清理上次自更新临时目录，并同步 Windows「已安装的应用」版本号
        SelfUpdateService.CleanupResidualUpdateTemp(_cacheDir);
        SelfUpdateService.SyncInstalledAppVersion(CurrentVersion);

        NativeCore.EnableProgressCallback();
        NativeCore.ProgressChanged += OnNativeProgressChanged;
        _bridge.StatsChanged += OnBridgeStatsChanged;
        this.Closed += (_, _) =>
        {
            NativeCore.ProgressChanged -= OnNativeProgressChanged;
            _bridge.StatsChanged -= OnBridgeStatsChanged;
            try { _modelOpCts?.Cancel(); } catch { }
            _bridge.Dispose();
            _localAi.Dispose();
            SaveWindowSizeIfNormal();
        };

        ApplyBridgeModeVisuals();
        RenderLocalModelsList();
        if (_settings.BridgeAutoStart)
        {
            _ = EnsureBridgeStartedAsync(startLocalModelIfConfigured: false);
        }

        _ = RefreshCacheInfoAsync();
        RenderGamesHistory();
        _ = CheckAppUpdateAsync(silentIfLatest: true);
    }

    private static string ResolveInstallRoot()
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var parent = Directory.GetParent(baseDir)?.FullName;
        if (parent is not null &&
            (File.Exists(Path.Combine(parent, "UniLex.exe")) ||
             Directory.Exists(Path.Combine(parent, "native"))))
        {
            return parent;
        }
        return baseDir;
    }

    private void SaveWindowSizeIfNormal()
    {
        try
        {
            if (this.AppWindow.Presenter is OverlappedPresenter op && op.State == OverlappedPresenterState.Restored)
            {
                var sz = this.AppWindow.Size;
                if (sz.Width >= MinWindowWidth && sz.Height >= MinWindowHeight)
                {
                    _settings.WindowWidth = sz.Width;
                    _settings.WindowHeight = sz.Height;
                    _store.SaveSettings(_settings);
                }
            }
        }
        catch { }
    }

    private void ConfigureWindowChrome()
    {
        this.ExtendsContentIntoTitleBar = true;
        this.SetTitleBar(AppTitleBar);

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            var tb = this.AppWindow.TitleBar;
            tb.ExtendsContentIntoTitleBar = true;
            tb.PreferredHeightOption = TitleBarHeightOption.Standard;
            tb.ButtonBackgroundColor = Colors.Transparent;
            tb.ButtonInactiveBackgroundColor = Colors.Transparent;
        }

        int w = Math.Max(MinWindowWidth, _settings.WindowWidth > 0 ? _settings.WindowWidth : 1120);
        int h = Math.Max(MinWindowHeight, _settings.WindowHeight > 0 ? _settings.WindowHeight : 760);
        this.AppWindow.Resize(new SizeInt32(w, h));

        // 用 Win32 WM_GETMINMAXINFO 原生拦截最小尺寸（彻底消除拖窄闪烁）
        InstallMinWindowSizeHook();

        var icoPath = Path.Combine(AppContext.BaseDirectory, "Assets", "UniLex.ico");
        if (File.Exists(icoPath))
        {
            this.AppWindow.SetIcon(icoPath);
        }

        var pngPath = Path.Combine(AppContext.BaseDirectory, "Assets", "UniLex.png");
        if (File.Exists(pngPath))
        {
            var bmp = new BitmapImage(new Uri(pngPath));
            TitleBarIcon.Source = bmp;
            AboutIcon.Source = bmp;
        }
    }

    private void InstallMinWindowSizeHook()
    {
        try
        {
            nint hwnd = WindowNative.GetWindowHandle(this);
            if (hwnd == 0) return;
            _subclassProc = (hWnd, uMsg, wParam, lParam, _, _) =>
            {
                if (uMsg == WM_GETMINMAXINFO && lParam != 0)
                {
                    uint dpi = GetDpiForWindow(hWnd);
                    double scale = dpi > 0 ? dpi / 96.0 : 1.0;
                    var mmi = Marshal.PtrToStructure<MINMAXINFO>(lParam);
                    mmi.ptMinTrackSize.X = (int)Math.Ceiling(MinWindowWidth * scale);
                    mmi.ptMinTrackSize.Y = (int)Math.Ceiling(MinWindowHeight * scale);
                    Marshal.StructureToPtr(mmi, lParam, true);
                    return 0;
                }
                return DefSubclassProc(hWnd, uMsg, wParam, lParam);
            };
            SetWindowSubclass(hwnd, _subclassProc, MinSizeSubclassId, 0);
        }
        catch { }
    }

    private void SyncTitleBarColors()
    {
        if (!AppWindowTitleBar.IsCustomizationSupported()) return;

        var tb = this.AppWindow.TitleBar;
        bool isDark = RootGrid.ActualTheme == ElementTheme.Dark;

        tb.ButtonBackgroundColor = Colors.Transparent;
        tb.ButtonInactiveBackgroundColor = Colors.Transparent;

        if (isDark)
        {
            tb.ButtonForegroundColor = Colors.White;
            tb.ButtonHoverForegroundColor = Colors.White;
            tb.ButtonPressedForegroundColor = Colors.White;
            tb.ButtonHoverBackgroundColor = Color.FromArgb(24, 255, 255, 255);
            tb.ButtonPressedBackgroundColor = Color.FromArgb(42, 255, 255, 255);
            tb.ButtonInactiveForegroundColor = Color.FromArgb(140, 255, 255, 255);
        }
        else
        {
            var darkText = Color.FromArgb(255, 26, 26, 26);
            tb.ButtonForegroundColor = darkText;
            tb.ButtonHoverForegroundColor = darkText;
            tb.ButtonPressedForegroundColor = darkText;
            tb.ButtonHoverBackgroundColor = Color.FromArgb(16, 0, 0, 0);
            tb.ButtonPressedBackgroundColor = Color.FromArgb(32, 0, 0, 0);
            tb.ButtonInactiveForegroundColor = Color.FromArgb(140, 26, 26, 26);
        }
    }

    private void OnNativeProgressChanged(string stage, ulong downloaded, ulong total, ulong speedBps)
    {
        this.DispatcherQueue.TryEnqueue(() =>
        {
            if (!_isBusy) return;

            TaskProgressBanner.Visibility = Visibility.Visible;
            TaskStageText.Text = string.IsNullOrEmpty(stage) ? "正在处理..." : stage;

            if (total > 0)
            {
                double pct = Math.Min(100.0, downloaded * 100.0 / total);
                TaskProgressBar.IsIndeterminate = false;
                TaskProgressBar.Value = pct;
                WorkProgress.IsIndeterminate = false;
                WorkProgress.Value = pct;

                if (stage.Contains("解压", StringComparison.Ordinal))
                {
                    TaskStatsText.Text = $"{downloaded} / {total} 项  ·  {pct:F0}%";
                }
                else
                {
                    var speedPart = speedBps > 0 ? $"  ·  {FormatBytes(speedBps)}/s" : "";
                    TaskStatsText.Text = $"{FormatBytes(downloaded)} / {FormatBytes(total)}  ·  {pct:F0}%{speedPart}";
                }
            }
            else
            {
                TaskProgressBar.IsIndeterminate = true;
                WorkProgress.IsIndeterminate = true;
                if (downloaded > 0)
                {
                    var speedPart = speedBps > 0 ? $"  ·  {FormatBytes(speedBps)}/s" : "";
                    TaskStatsText.Text = $"已下载 {FormatBytes(downloaded)}{speedPart}";
                }
                else
                {
                    TaskStatsText.Text = "正在连接服务器（已自动启用 Windows 系统代理与自动重试）";
                }
            }
        });
    }

    private void CancelTask_Click(object sender, RoutedEventArgs e)
    {
        CancelTaskBtn.IsEnabled = false;
        TaskStageText.Text = "正在取消当前操作...";
        NativeCore.CancelCurrentOperation();
        try { _modelOpCts?.Cancel(); } catch { }
        AppendLog("正在取消当前下载/部署任务...");
    }

    private void RootGrid_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (LeftColDef is null || RightColDef is null || DeployRightColumn is null || DeployLayoutGrid is null) return;

        bool wide = e.NewSize.Width >= 900;
        if (wide)
        {
            DeployLayoutGrid.ColumnSpacing = 14;
            LeftColDef.Width = new GridLength(1.25, GridUnitType.Star);
            RightColDef.Width = new GridLength(1.0, GridUnitType.Star);
            Grid.SetColumn(DeployRightColumn, 1);
            Grid.SetRow(DeployRightColumn, 0);
        }
        else
        {
            DeployLayoutGrid.ColumnSpacing = 0;
            LeftColDef.Width = new GridLength(1.0, GridUnitType.Star);
            RightColDef.Width = new GridLength(0);
            Grid.SetColumn(DeployRightColumn, 0);
            Grid.SetRow(DeployRightColumn, 1);
        }

        if (StatCol2 is not null && StatCol3 is not null && StatCard2 is not null && StatCard3 is not null)
        {
            if (wide)
            {
                StatCol2.Width = new GridLength(1, GridUnitType.Star);
                StatCol3.Width = new GridLength(1, GridUnitType.Star);
                Grid.SetColumn(StatCard2, 2);
                Grid.SetRow(StatCard2, 0);
                Grid.SetColumn(StatCard3, 3);
                Grid.SetRow(StatCard3, 0);
            }
            else
            {
                StatCol2.Width = new GridLength(0);
                StatCol3.Width = new GridLength(0);
                Grid.SetColumn(StatCard2, 0);
                Grid.SetRow(StatCard2, 1);
                Grid.SetColumn(StatCard3, 1);
                Grid.SetRow(StatCard3, 1);
            }
        }
    }

    private void MainNav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (DeployPage is null || ConfigPage is null || BridgePage is null || CachePage is null || SettingsPage is null) return;
        if (args.SelectedItemContainer?.Tag is not string tag) return;

        DeployPage.Visibility = tag == "deploy" ? Visibility.Visible : Visibility.Collapsed;
        ConfigPage.Visibility = tag == "config" ? Visibility.Visible : Visibility.Collapsed;
        BridgePage.Visibility = tag == "bridge" ? Visibility.Visible : Visibility.Collapsed;
        CachePage.Visibility = tag == "cache" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "config")
        {
            ApplyConfigScopeVisuals();
            UpdateConfigPageHeader();
            if (!_editingGlobalScope)
            {
                RenderAllIniEntries(IniSearchBox?.Text ?? "");
            }
        }
        else if (tag == "bridge")
        {
            ApplyBridgeModeVisuals();
            RenderLocalModelsList();
            UpdateBridgeStatusUi(_bridge.GetStats());
        }
        else if (tag == "cache")
        {
            _ = RefreshCacheInfoAsync();
            RenderGamesHistory();
        }
    }

    private void OpenConfigPage_Click(object sender, RoutedEventArgs e)
    {
        MainNav.SelectedItem = NavConfigItem;
    }

    private void OpenCachePage_Click(object sender, RoutedEventArgs e)
    {
        MainNav.SelectedItem = NavCacheItem;
    }

    private void HelpInfo_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement anchor || anchor.Tag is not string rawTag) return;
        var parts = rawTag.Split('|', 2);
        var section = parts.Length > 0 ? parts[0] : "";
        var key = parts.Length > 1 ? parts[1] : rawTag;
        var desc = XUnityIniMetadata.GetDescription(section, key);

        var content = new StackPanel { Spacing = 8, MaxWidth = 300 };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        if (!string.IsNullOrEmpty(section))
        {
            header.Children.Add(MakePill(section, Color.FromArgb(36, 59, 130, 246), Color.FromArgb(255, 96, 165, 250)));
        }
        header.Children.Add(new TextBlock
        {
            Text = key,
            FontSize = 12,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
            VerticalAlignment = VerticalAlignment.Center
        });
        content.Children.Add(header);
        content.Children.Add(new TextBlock
        {
            Text = desc,
            FontSize = 12,
            Opacity = 0.88,
            TextWrapping = TextWrapping.Wrap
        });

        var flyout = new Flyout { Content = content };
        flyout.ShowAt(anchor);
    }

    private void RootGrid_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
            e.DragUIOverride.Caption = "释放以自动识别 Unity 游戏目录";
            e.DragUIOverride.IsCaptionVisible = true;
            e.DragUIOverride.IsGlyphVisible = true;
        }
    }

    private async void RootGrid_Drop(object sender, DragEventArgs e)
    {
        if (_isBusy || !e.DataView.Contains(StandardDataFormats.StorageItems)) return;

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var first = items.FirstOrDefault();
            if (first is null) return;

            string? targetDir = first switch
            {
                StorageFolder folder => folder.Path,
                StorageFile file => Path.GetDirectoryName(file.Path),
                _ => null
            };

            if (!string.IsNullOrEmpty(targetDir))
            {
                MainNav.SelectedItem = NavDeployItem;
                GameDirBox.Text = targetDir;
                await RunDetectAsync(targetDir);
            }
        }
        catch (Exception ex)
        {
            AppendLog($"读取拖放路径失败: {ex.Message}");
        }
    }

    private async void PickFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));

            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;

            GameDirBox.Text = folder.Path;
            await RunDetectAsync(folder.Path);
        }
        catch (Exception ex)
        {
            AppendLog($"打开目录选择器失败: {ex.Message}");
        }
    }

    private async void Detect_Click(object sender, RoutedEventArgs e)
    {
        await RunDetectAsync(GameDirBox.Text);
    }

    private async void GameDirBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter && !_isBusy)
        {
            await RunDetectAsync(GameDirBox.Text);
        }
    }

    private async Task RunDetectAsync(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            ResetStatusTiles();
            DetectBar.IsOpen = true;
            DetectBar.Severity = InfoBarSeverity.Warning;
            DetectBar.Title = "未选择目录";
            DetectBar.Message = "请选择或直接拖入 Unity 游戏根目录。";
            UpdateQuickButtons(null);
            return;
        }

        try
        {
            var res = await Task.Run(() => NativeCore.DetectGame(dir));

            if (res.Ok && res.Data is not null)
            {
                _lastGameInfo = res.Data;
                var info = res.Data;
                var verLabel = string.IsNullOrEmpty(info.UnityVersion) ? "" : $" · {info.UnityVersion}";

                StatBackendText.Text = info.Backend switch
                {
                    "Mono" => $"Mono{verLabel}",
                    "IL2CPP" => $"IL2CPP{verLabel}",
                    _ => "非 Unity"
                };
                StatArchText.Text = string.IsNullOrEmpty(info.ExeName)
                    ? info.Arch
                    : $"{info.Arch} · {info.ExeName}";

                bool loaderInstalled = info.ActiveLoader != "None";
                StatBepInExText.Text = loaderInstalled
                    ? $"{info.ActiveLoader} · 已装"
                    : (info.RecommendedLoader != "None" ? $"推荐 {info.RecommendedLoader}" : "未安装");
                SetBadgeTone(StatLoaderBadge, StatLoaderIcon, loaderInstalled);

                var tmpSuffix = info.HasTmp ? " · 含 TMP" : "";
                StatXUnityText.Text = (info.HasXUnity ? "XUnity 已装" : "尚未部署") + tmpSuffix;
                SetBadgeTone(StatXUnityBadge, StatXUnityIcon, info.HasXUnity);

                DetectBar.IsOpen = true;
                if (info.Backend == "NotUnity")
                {
                    DetectBar.Severity = InfoBarSeverity.Warning;
                    DetectBar.Title = "未检测到 Unity 游戏特征";
                    DetectBar.Message = "请确认选择的是包含游戏主 .exe 与 *_Data 文件夹的根目录。";
                }
                else
                {
                    DetectBar.Severity = InfoBarSeverity.Success;
                    DetectBar.Title = info.HasTmp ? "识别成功（检测到 TextMeshPro 组件）" : "识别成功";
                    var tmpHint = info.HasTmp
                        ? "（若中文显示方块字，请在高级设置填入 TMP 回退中文字体名）"
                        : "";
                    if (info.HasXUnity)
                    {
                        DetectBar.Message = $"已通过 {info.ActiveLoader} 部署汉化，已自动回读当前配置。{tmpHint}";
                    }
                    else if (!string.IsNullOrEmpty(info.RecommendationReason))
                    {
                        DetectBar.Message = $"{info.RecommendationReason}{tmpHint}";
                    }
                    else
                    {
                        DetectBar.Message = $"已就绪（推荐 {info.RecommendedLoader}），点击底部「一键部署 / 更新汉化」即可。{tmpHint}";
                    }

                    var gameLabel = string.IsNullOrEmpty(info.ExeName) ? Path.GetFileName(info.GameDir.TrimEnd('\\', '/')) : info.ExeName;
                    FooterHintText.Text = info.HasXUnity
                        ? $"已就绪：{gameLabel}（{info.ActiveLoader}）· 改完点「仅保存配置」，游戏内 ALT+R 热重载"
                        : $"已就绪：{gameLabel} · 推荐 {info.RecommendedLoader} · 点击右侧一键部署";

                    UpsertGameHistory(info);

                    // 两级配置逻辑：已有 Config.ini 读游戏独立配置；新游戏自动套用全局默认模板
                    if (info.HasConfig)
                    {
                        _editingGlobalScope = false;
                        await LoadExistingGameIniAsync(info.GameDir);
                        DeployScopeHintText.Text = "已加载当前游戏独立配置（修改仅影响本游戏，不改动全局默认）";
                    }
                    else
                    {
                        _lastGameIni = null;
                        _loadedIniEntries = [];
                        _modifiedExtraIni.Clear();
                        _editingGlobalScope = false;
                        ApplySettingsToConfigControls(_settings, includeWorkbenchCombos: true);
                        DeployScopeHintText.Text = "新游戏：已自动套用全局默认模板，选好语言即可一键部署";
                    }
                    ApplyConfigScopeVisuals();
                    UpdateConfigPageHeader();

                    var loaderDesc = info.ActiveLoader != "None"
                        ? $"{info.ActiveLoader}（已安装）"
                        : $"{info.RecommendedLoader}（自动推荐）";
                    if (info.HasXUnity)
                    {
                        SetUserStatus(
                            "success",
                            $"已汉化就绪 · {gameLabel}",
                            "已自动读取该游戏独立配置，可直接启动或微调参数",
                            $"✓ 引擎识别：{info.Backend}{verLabel} ({info.Arch})",
                            $"✓ 加载框架：{loaderDesc}",
                            info.HasTmp ? "✓ 字体组件：检测到 TextMeshPro（支持自动防方块字）" : "✓ 字体组件：标准 UI 文本渲染",
                            "→ 点上方「启动游戏」即可游玩，改完参数点「仅保存配置」游戏内 ALT+R 生效"
                        );
                    }
                    else
                    {
                        SetUserStatus(
                            "info",
                            $"已识别游戏 · {gameLabel}",
                            "尚未部署汉化，确认语言后点击底部「一键部署」",
                            $"✓ 引擎识别：{info.Backend}{verLabel} ({info.Arch})",
                            $"✓ 推荐方案：{loaderDesc}",
                            info.HasTmp ? "✓ 检测到 TextMeshPro：部署时将自动安装适配中文回退字体" : "✓ 已套用全局默认排版模板（自动换行防溢出）",
                            "→ 点击右下角蓝色「一键部署 / 更新汉化」即可完成安装"
                        );
                    }
                }

                UpdateQuickButtons(info);
                AppendLog($"识别目录: {info.GameDir} -> {info.Backend}{verLabel} ({info.Arch}), 加载器={info.ActiveLoader} (推荐 {info.RecommendedLoader}), TMP={(info.HasTmp ? "是" : "否")}");
            }
            else
            {
                _lastGameInfo = null;
                ResetStatusTiles();
                DetectBar.IsOpen = true;
                DetectBar.Severity = InfoBarSeverity.Error;
                DetectBar.Title = "识别失败";
                DetectBar.Message = res.Error ?? "未知错误";
                UpdateQuickButtons(null);
                AppendLog($"识别失败: {res.Error}");
            }
        }
        catch (Exception ex)
        {
            _lastGameInfo = null;
            ResetStatusTiles();
            DetectBar.IsOpen = true;
            DetectBar.Severity = InfoBarSeverity.Error;
            DetectBar.Title = "内核调用异常";
            DetectBar.Message = ex.Message;
            UpdateQuickButtons(null);
            AppendLog($"调用内核异常: {ex.Message}");
        }
    }

    private void ApplySettingsToConfigControls(UserSettings s, bool includeWorkbenchCombos)
    {
        _isInitializing = true;
        try
        {
            if (includeWorkbenchCombos)
            {
                SelectComboValue(EndpointBox, s.Endpoint);
                SelectComboValue(FromLangBox, s.FromLang);
                SelectComboValue(TargetLangBox, s.TargetLang);
            }

            CfgBatchingToggle.IsOn = s.EnableBatching;
            CfgIgnoreWhitespaceToggle.IsOn = s.IgnoreWhitespaceInDialogue;
            CfgMaxCharsBox.Value = s.MaxCharsPerTranslation;
            CfgMinDialogueBox.Value = s.MinDialogueChars;
            CfgReloadOnChangeToggle.IsOn = s.ReloadTranslationsOnFileChange;
            CfgForceWrapToggle.IsOn = s.ForceUiResizing;
            CfgSplitCharsBox.Value = s.ForceSplitChars;
            CfgLineSpacingBox.Text = s.LineSpacingScale;
            CfgOverrideFontBox.Text = s.OverrideFont;
            CfgTmpFontBox.Text = s.FallbackTmpFont;
            CfgAutoTmpFontToggle.IsOn = s.AutoInstallTmpFont;
            CfgTextGetterToggle.IsOn = s.TextGetterCompat;
            CfgImguiToggle.IsOn = s.EnableImgui;
            CfgUguiToggle.IsOn = s.EnableUgui;
            CfgTmpToggle.IsOn = s.EnableTmp;
            CfgNguiToggle.IsOn = s.EnableNgui;
            CfgTextMeshToggle.IsOn = s.EnableTextMesh;
            CfgCustomUrlBox.Text = s.CustomEndpointUrl;
            CfgDeepLKeyBox.Text = s.DeepLAuthKey;
            CfgBaiduAppIdBox.Text = s.BaiduAppId;
            CfgBaiduSecretBox.Text = s.BaiduAppSecret;
            CfgGoogleKeyBox.Text = s.GoogleApiKey;
        }
        finally
        {
            _isInitializing = false;
        }
        UpdateAdvancedSummary();
    }

    private void ApplyGameIniToConfigControls(GameIniConfigDto c)
    {
        _isInitializing = true;
        try
        {
            if (c.Endpoint.Equals("CustomTranslate", StringComparison.OrdinalIgnoreCase)
                && c.CustomEndpointUrl.Contains($"127.0.0.1:{_settings.BridgePort}", StringComparison.OrdinalIgnoreCase))
            {
                SelectComboValue(EndpointBox, "UniLexBridge (内置高速网关)");
            }
            else
            {
                SelectComboValue(EndpointBox, c.Endpoint);
            }
            SelectComboValue(FromLangBox, c.FromLang);
            SelectComboValue(TargetLangBox, c.TargetLang);

            CfgBatchingToggle.IsOn = c.EnableBatching;
            CfgIgnoreWhitespaceToggle.IsOn = c.IgnoreWhitespaceInDialogue;
            CfgMaxCharsBox.Value = c.MaxCharsPerTranslation;
            CfgMinDialogueBox.Value = c.MinDialogueChars;
            CfgReloadOnChangeToggle.IsOn = c.ReloadTranslationsOnFileChange;
            CfgForceWrapToggle.IsOn = c.ForceUiResizing;
            CfgSplitCharsBox.Value = c.ForceSplitChars;
            CfgLineSpacingBox.Text = c.LineSpacingScale;
            CfgOverrideFontBox.Text = c.OverrideFont;
            CfgTmpFontBox.Text = c.FallbackTmpFont;
            CfgTextGetterToggle.IsOn = c.TextGetterCompat;
            CfgImguiToggle.IsOn = c.EnableImgui;
            CfgUguiToggle.IsOn = c.EnableUgui;
            CfgTmpToggle.IsOn = c.EnableTmp;
            CfgNguiToggle.IsOn = c.EnableNgui;
            CfgTextMeshToggle.IsOn = c.EnableTextMesh;
            CfgCustomUrlBox.Text = c.CustomEndpointUrl;
            CfgDeepLKeyBox.Text = c.DeepLAuthKey;
            CfgBaiduAppIdBox.Text = c.BaiduAppId;
            CfgBaiduSecretBox.Text = c.BaiduAppSecret;
            CfgGoogleKeyBox.Text = c.GoogleApiKey;
        }
        finally
        {
            _isInitializing = false;
        }
        UpdateAdvancedSummary();
    }

    private async Task LoadExistingGameIniAsync(string dir)
    {
        try
        {
            var cfgRes = await Task.Run(() => NativeCore.ReadGameConfig(dir));
            if (cfgRes.Ok && cfgRes.Data is not null)
            {
                _lastGameIni = cfgRes.Data;
                _modifiedExtraIni.Clear();
                _loadedIniEntries = cfgRes.Data.AllEntries ?? [];
                if (!_editingGlobalScope)
                {
                    ApplyGameIniToConfigControls(cfgRes.Data);
                }
                UpdateConfigPageHeader();
                RefreshConfigCardInheritanceBadges();
                RenderAllIniEntries(IniSearchBox?.Text ?? "");
            }
        }
        catch { }
    }

    private void ScopeGame_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGameInfo is null)
        {
            ConfigFooterStatusText.Text = "请先在「汉化工作台」选择游戏目录，才能编辑单游戏独立配置。";
            return;
        }
        _editingGlobalScope = false;
        if (_lastGameIni is not null)
        {
            ApplyGameIniToConfigControls(_lastGameIni);
        }
        else
        {
            ApplySettingsToConfigControls(_settings, includeWorkbenchCombos: false);
        }
        ApplyConfigScopeVisuals();
        UpdateConfigPageHeader();
        RenderAllIniEntries(IniSearchBox?.Text ?? "");
    }

    private void ScopeGlobal_Click(object sender, RoutedEventArgs e)
    {
        _editingGlobalScope = true;
        ApplySettingsToConfigControls(_settings, includeWorkbenchCombos: false);
        ApplyConfigScopeVisuals();
        UpdateConfigPageHeader();
        RenderAllIniEntries(IniSearchBox?.Text ?? "");
    }

    private void ApplyConfigScopeVisuals()
    {
        if (ScopeGameBtn is null || ScopeGlobalBtn is null || ConfigSaveBtnText is null) return;

        bool hasGame = _lastGameInfo is not null;
        if (!hasGame) _editingGlobalScope = true;

        var accentStyle = (Style)Application.Current.Resources["AccentButtonStyle"];
        var defaultStyle = (Style)Application.Current.Resources["DefaultButtonStyle"];

        ScopeGameBtn.IsEnabled = hasGame;
        ScopeGameBtn.Style = !_editingGlobalScope ? accentStyle : defaultStyle;
        ScopeGlobalBtn.Style = _editingGlobalScope ? accentStyle : defaultStyle;

        if (hasGame)
        {
            var name = Path.GetFileName(_lastGameInfo!.GameDir.TrimEnd('\\', '/'));
            var ovCount = GetGameRecord(_lastGameInfo.GameDir)?.OverriddenKeys?.Count ?? 0;
            ScopeGameBtnText.Text = ovCount > 0
                ? $"当前游戏 · {name}（已覆盖 {ovCount} 项）"
                : $"当前游戏 · {name}（跟随全局）";
        }
        else
        {
            ScopeGameBtnText.Text = "当前游戏独立配置（未选游戏）";
        }

        // 全部 INI（专家）标签在全局默认与单游戏模式下均常驻可见
        if (CfgTabExpertBtn is not null)
        {
            CfgTabExpertBtn.Visibility = Visibility.Visible;
        }
        if (ApplyGlobalToGameBtn is not null)
            ApplyGlobalToGameBtn.Visibility = _editingGlobalScope ? Visibility.Collapsed : Visibility.Visible;
        if (SaveAsGlobalBtn is not null)
            SaveAsGlobalBtn.Visibility = _editingGlobalScope ? Visibility.Collapsed : Visibility.Visible;
        if (ReloadIniBtn is not null)
            ReloadIniBtn.Visibility = _editingGlobalScope ? Visibility.Collapsed : Visibility.Visible;

        ConfigSaveBtnText.Text = _editingGlobalScope ? "保存为全局默认" : "保存到当前游戏";
        ConfigFooterStatusText.Text = _editingGlobalScope
            ? "当前编辑：全局默认模板（保存后将自动同步更新所有跟随全局的游戏 Config.ini）"
            : "当前编辑：单游戏独立配置（仅改动项标记为单游戏覆盖，其余项随全局自动同步）";

        RefreshConfigCardInheritanceBadges();
    }

    private void CfgTabCommon_Click(object sender, RoutedEventArgs e) => SelectConfigTab(0);
    private void CfgTabLayout_Click(object sender, RoutedEventArgs e) => SelectConfigTab(1);
    private void CfgTabCapture_Click(object sender, RoutedEventArgs e) => SelectConfigTab(2);
    private void CfgTabExpert_Click(object sender, RoutedEventArgs e) => SelectConfigTab(3);

    private void SelectConfigTab(int index)
    {
        if (CfgPanelCommon is null || CfgPanelLayout is null || CfgPanelCapture is null || CfgPanelExpert is null) return;
        _activeConfigTab = index;

        var accentStyle = (Style)Application.Current.Resources["AccentButtonStyle"];
        var defaultStyle = (Style)Application.Current.Resources["DefaultButtonStyle"];

        CfgTabCommonBtn.Style = index == 0 ? accentStyle : defaultStyle;
        CfgTabLayoutBtn.Style = index == 1 ? accentStyle : defaultStyle;
        CfgTabCaptureBtn.Style = index == 2 ? accentStyle : defaultStyle;
        CfgTabExpertBtn.Style = index == 3 ? accentStyle : defaultStyle;

        CfgPanelCommon.Visibility = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        CfgPanelLayout.Visibility = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        CfgPanelCapture.Visibility = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        CfgPanelExpert.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ApplyGlobalToGame_Click(object sender, RoutedEventArgs e)
    {
        _modifiedExtraIni.Clear();
        ApplySettingsToConfigControls(_settings, includeWorkbenchCombos: true);
        if (_lastGameInfo is not null)
        {
            var rec = GetGameRecord(_lastGameInfo.GameDir);
            if (rec is not null)
            {
                rec.OverriddenKeys.Clear();
                SaveGamesHistory();
            }
        }
        ApplyConfigScopeVisuals();
        UpdateConfigPageHeader();
        RenderAllIniEntries(IniSearchBox?.Text ?? "");
        ConfigFooterStatusText.Text = "已恢复全部参数跟随全局默认，点击右侧「保存到当前游戏」写入 INI。";
    }

    private async void SaveAsGlobal_Click(object sender, RoutedEventArgs e)
    {
        SaveControlsIntoGlobalDefaults();
        var synced = await SyncGlobalDefaultsToManagedGamesAsync();
        ConfigFooterStatusText.Text = synced > 0
            ? $"[{DateTime.Now:HH:mm:ss}] 全局默认已保存，已自动同步更新 {synced} 款跟随全局的游戏！"
            : $"[{DateTime.Now:HH:mm:ss}] 已将当前参数存为全局默认模板（.\\data\\settings.json）。";
        AppendLog($"已更新全局默认参数模板（自动同步 {synced} 款游戏）。");
    }

    private async void ConfigPageSave_Click(object sender, RoutedEventArgs e)
    {
        if (_editingGlobalScope)
        {
            SaveControlsIntoGlobalDefaults();
            var synced = await SyncGlobalDefaultsToManagedGamesAsync();
            ConfigFooterStatusText.Text = synced > 0
                ? $"[{DateTime.Now:HH:mm:ss}] 全局默认已保存，已自动同步更新 {synced} 款跟随全局的游戏 Config.ini！"
                : $"[{DateTime.Now:HH:mm:ss}] 全局默认模板已保存，新游戏首次部署将自动套用！";
            AppendLog($"已保存全局默认参数模板（自动同步 {synced} 款游戏）。");
            UpdateConfigPageHeader();
            RenderAllIniEntries(IniSearchBox?.Text ?? "");
        }
        else
        {
            await SaveToCurrentGameIniAsync();
        }
    }

    private async void ReloadIni_Click(object sender, RoutedEventArgs e)
    {
        var dir = GameDirBox.Text.Trim();
        if (string.IsNullOrEmpty(dir))
        {
            ConfigFooterStatusText.Text = "请先在「汉化工作台」选择或拖入游戏目录。";
            return;
        }
        await LoadExistingGameIniAsync(dir);
        ConfigFooterStatusText.Text = $"已重新读取该游戏 Config.ini（共 {_loadedIniEntries.Count} 项键值）。";
    }

    private void UpdateConfigPageHeader()
    {
        if (ConfigPageGameSubtitle is null || AllIniCountText is null) return;
        if (_editingGlobalScope)
        {
            var tplCount = XUnityIniMetadata.GetGlobalTemplateEntries().Count;
            var customCount = _settings.ExtraIniDefaults?.Count ?? 0;
            ConfigPageGameSubtitle.Text = customCount > 0
                ? $"全局默认模板 · 已自定义 {customCount} 项专家 INI；保存时自动同步所有跟随全局的游戏"
                : "全局默认模板 · 保存于 .\\data\\settings.json，修改保存时自动同步所有跟随全局的游戏";
            AllIniCountText.Text = $"({tplCount} 项)";
            return;
        }

        var ovCount = _lastGameInfo is not null ? (GetGameRecord(_lastGameInfo.GameDir)?.OverriddenKeys?.Count ?? 0) : 0;
        var inheritHint = ovCount == 0
            ? "全部跟随全局（改全局自动同步）"
            : $"已独立覆盖 {ovCount} 项，其余跟随全局";

        if (_lastGameInfo is not null && !string.IsNullOrEmpty(_lastGameInfo.ConfigPath))
        {
            ConfigPageGameSubtitle.Text = $"单游戏配置 · {inheritHint} · {_lastGameInfo.ConfigPath}";
            AllIniCountText.Text = _loadedIniEntries.Count > 0 ? $"({_loadedIniEntries.Count} 项)" : "";
        }
        else if (_lastGameInfo is not null)
        {
            ConfigPageGameSubtitle.Text = $"该游戏尚未部署汉化 · {inheritHint}";
            AllIniCountText.Text = $"({XUnityIniMetadata.GetGlobalTemplateEntries().Count} 项)";
        }
    }

    private void CfgVisualControl_Changed(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        UpdateAdvancedSummary();
        RefreshConfigCardInheritanceBadges();
    }

    private void CfgSplitCharsBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isInitializing) return;
        UpdateAdvancedSummary();
        RefreshConfigCardInheritanceBadges();
    }

    private void CfgLineSpacingBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;
        UpdateAdvancedSummary();
        RefreshConfigCardInheritanceBadges();
    }

    private void RefreshConfigCardInheritanceBadges()
    {
        if (CfgPanelCommon is null || CfgPanelLayout is null || CfgPanelCapture is null) return;

        bool showBadges = !_editingGlobalScope && _lastGameInfo is not null;
        HashSet<string>? overridden = null;
        if (showBadges)
        {
            var req = BuildInstallRequest(_lastGameInfo!.GameDir);
            overridden = new HashSet<string>(ComputeOverriddenKeysAgainstGlobal(req), StringComparer.OrdinalIgnoreCase);
            if (CfgAutoTmpFontToggle is not null && CfgAutoTmpFontToggle.IsOn != _settings.AutoInstallTmpFont)
            {
                overridden.Add("UniLex|AutoInstallTmpFont");
            }
        }

        UpdateInheritanceBadgesInTree(CfgPanelCommon, showBadges, overridden);
        UpdateInheritanceBadgesInTree(CfgPanelLayout, showBadges, overridden);
        UpdateInheritanceBadgesInTree(CfgPanelCapture, showBadges, overridden);
    }

    private static void UpdateInheritanceBadgesInTree(DependencyObject parent, bool showBadges, HashSet<string>? overridden)
    {
        if (parent is StackPanel sp && sp.Orientation == Orientation.Horizontal)
        {
            Button? helpBtn = null;
            Border? existingBadge = null;
            foreach (var child in sp.Children)
            {
                if (child is Button b && b.Tag is string tag && tag.Contains('|'))
                {
                    helpBtn = b;
                }
                else if (child is Border br && br.Tag is string btag && btag == "InheritanceBadge")
                {
                    existingBadge = br;
                }
            }

            if (helpBtn?.Tag is string keyTag)
            {
                if (!showBadges)
                {
                    if (existingBadge is not null) existingBadge.Visibility = Visibility.Collapsed;
                }
                else
                {
                    bool isOv = overridden is not null && overridden.Contains(keyTag);
                    if (existingBadge is null)
                    {
                        existingBadge = new Border
                        {
                            Tag = "InheritanceBadge",
                            CornerRadius = new CornerRadius(10),
                            Padding = new Thickness(7, 1, 7, 1),
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(2, 0, 0, 0),
                            Child = new TextBlock
                            {
                                FontSize = 10,
                                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                            }
                        };
                        sp.Children.Add(existingBadge);
                    }

                    existingBadge.Visibility = Visibility.Visible;
                    existingBadge.Background = new SolidColorBrush(isOv
                        ? Color.FromArgb(36, 245, 158, 11)
                        : Color.FromArgb(28, 6, 182, 212));
                    if (existingBadge.Child is TextBlock tb)
                    {
                        tb.Text = isOv ? "单游戏覆盖" : "跟随全局";
                        tb.Foreground = new SolidColorBrush(isOv
                            ? Color.FromArgb(255, 251, 191, 36)
                            : Color.FromArgb(255, 34, 211, 238));
                    }
                }
                return;
            }
        }

        if (parent is Panel panel)
        {
            foreach (var child in panel.Children)
            {
                UpdateInheritanceBadgesInTree(child, showBadges, overridden);
            }
        }
        else if (parent is Border border && border.Child is not null)
        {
            UpdateInheritanceBadgesInTree(border.Child, showBadges, overridden);
        }
    }

    private void IniSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RenderAllIniEntries(IniSearchBox.Text ?? "");
    }

    private void RenderAllIniEntries(string filter)
    {
        if (AllIniEntriesPanel is null || IniFilterHintText is null) return;
        AllIniEntriesPanel.Children.Clear();

        var isGlobal = _editingGlobalScope;
        List<IniEntryDto> sourceEntries;
        if (isGlobal || _loadedIniEntries.Count == 0)
        {
            sourceEntries = XUnityIniMetadata.GetGlobalTemplateEntries();
        }
        else
        {
            sourceEntries = _loadedIniEntries;
        }

        var gameOverrides = (!isGlobal && _lastGameInfo is not null)
            ? new HashSet<string>(GetGameRecord(_lastGameInfo.GameDir)?.OverriddenKeys ?? [], StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var q = filter.Trim();
        var matched = new List<(IniEntryDto Entry, string Desc)>();
        foreach (var entry in sourceEntries)
        {
            var desc = XUnityIniMetadata.GetDescription(entry.Section, entry.Key);
            if (string.IsNullOrEmpty(q)
                || entry.Section.Contains(q, StringComparison.OrdinalIgnoreCase)
                || entry.Key.Contains(q, StringComparison.OrdinalIgnoreCase)
                || entry.Value.Contains(q, StringComparison.OrdinalIgnoreCase)
                || desc.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                matched.Add((entry, desc));
            }
        }

        const int maxVisible = 160;
        var modeDesc = isGlobal
            ? "全局专家 INI（保存后自动同步所有跟随全局的游戏）"
            : "单游戏完整 Config.ini（已覆盖项保留独立值，其余项跟随全局自动同步）";
        IniFilterHintText.Text = string.IsNullOrEmpty(q)
            ? $"共 {sourceEntries.Count} 项 · {modeDesc}"
            : $"匹配到 {matched.Count} / {sourceEntries.Count} 项" + (matched.Count > maxVisible ? $"（显示前 {maxVisible} 项）" : "");

        foreach (var (entry, desc) in matched.Take(maxVisible))
        {
            var compositeKey = $"{entry.Section}|{entry.Key}";
            string currentVal;
            if (isGlobal)
            {
                if (_modifiedGlobalExtraIni.TryGetValue(compositeKey, out var gEdited))
                    currentVal = gEdited.Value;
                else if (_settings.ExtraIniDefaults is not null && _settings.ExtraIniDefaults.TryGetValue(compositeKey, out var gSaved))
                    currentVal = gSaved;
                else
                    currentVal = entry.Value;
            }
            else
            {
                currentVal = _modifiedExtraIni.TryGetValue(compositeKey, out var edited) ? edited.Value : entry.Value;
            }

            var rowBorder = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6)
            };

            var grid = new Grid { ColumnSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });

            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            head.Children.Add(MakePill(entry.Section, Color.FromArgb(32, 59, 130, 246), Color.FromArgb(255, 96, 165, 250)));
            head.Children.Add(new TextBlock
            {
                Text = entry.Key,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            if (isGlobal)
            {
                if (_modifiedGlobalExtraIni.ContainsKey(compositeKey)
                    || (_settings.ExtraIniDefaults is not null && _settings.ExtraIniDefaults.ContainsKey(compositeKey)))
                {
                    head.Children.Add(MakePill("全局已设", Color.FromArgb(36, 16, 185, 129), Color.FromArgb(255, 52, 211, 153)));
                }
            }
            else if (_lastGameInfo is not null)
            {
                bool isOv = _modifiedExtraIni.ContainsKey(compositeKey) || gameOverrides.Contains(compositeKey);
                head.Children.Add(isOv
                    ? MakePill("单游戏覆盖", Color.FromArgb(36, 245, 158, 11), Color.FromArgb(255, 251, 191, 36))
                    : MakePill("跟随全局", Color.FromArgb(28, 6, 182, 212), Color.FromArgb(255, 34, 211, 238)));
            }

            var infoBtn = new Button
            {
                Tag = $"{entry.Section}|{entry.Key}",
                Padding = new Thickness(4, 2, 4, 2),
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center,
                Content = new FontIcon
                {
                    FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                    Glyph = "\uE946",
                    FontSize = 12,
                    Opacity = 0.62
                }
            };
            ToolTipService.SetToolTip(infoBtn, desc);
            infoBtn.Click += HelpInfo_Click;
            head.Children.Add(infoBtn);

            FrameworkElement editor;
            if (currentVal.Equals("True", StringComparison.OrdinalIgnoreCase) || currentVal.Equals("False", StringComparison.OrdinalIgnoreCase))
            {
                var sw = new ToggleSwitch
                {
                    IsOn = currentVal.Equals("True", StringComparison.OrdinalIgnoreCase),
                    OnContent = "True",
                    OffContent = "False",
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center,
                    MinWidth = 0
                };
                var secCap = entry.Section;
                var keyCap = entry.Key;
                var globalCap = isGlobal;
                sw.Toggled += (_, _) =>
                {
                    var dto = new IniEntryDto(secCap, keyCap, sw.IsOn ? "True" : "False");
                    if (globalCap)
                    {
                        _modifiedGlobalExtraIni[$"{secCap}|{keyCap}"] = dto;
                        ConfigFooterStatusText.Text = $"已修改全局 [{secCap}] {keyCap}，点击「保存为全局默认」并自动同步游戏。";
                    }
                    else
                    {
                        _modifiedExtraIni[$"{secCap}|{keyCap}"] = dto;
                        ConfigFooterStatusText.Text = $"已修改当前游戏 [{secCap}] {keyCap}，点击「保存到当前游戏」生效。";
                    }
                };
                editor = sw;
            }
            else
            {
                var tb = new TextBox
                {
                    Text = currentVal,
                    FontSize = 12,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var secCap = entry.Section;
                var keyCap = entry.Key;
                var globalCap = isGlobal;
                tb.TextChanged += (_, _) =>
                {
                    var dto = new IniEntryDto(secCap, keyCap, tb.Text ?? "");
                    if (globalCap)
                    {
                        _modifiedGlobalExtraIni[$"{secCap}|{keyCap}"] = dto;
                        ConfigFooterStatusText.Text = $"已修改全局 [{secCap}] {keyCap}，点击「保存为全局默认」并自动同步游戏。";
                    }
                    else
                    {
                        _modifiedExtraIni[$"{secCap}|{keyCap}"] = dto;
                        ConfigFooterStatusText.Text = $"已修改当前游戏 [{secCap}] {keyCap}，点击「保存到当前游戏」生效。";
                    }
                };
                editor = tb;
            }

            Grid.SetColumn(editor, 1);
            grid.Children.Add(head);
            grid.Children.Add(editor);
            rowBorder.Child = grid;
            AllIniEntriesPanel.Children.Add(rowBorder);
        }
    }

    private static void SetBadgeTone(Border badge, FontIcon icon, bool activeGreen)
    {
        if (activeGreen)
        {
            badge.Background = new SolidColorBrush(Color.FromArgb(36, 16, 185, 129));
            icon.Foreground = new SolidColorBrush(Color.FromArgb(255, 52, 211, 153));
        }
        else
        {
            badge.Background = new SolidColorBrush(Color.FromArgb(36, 245, 158, 11));
            icon.Foreground = new SolidColorBrush(Color.FromArgb(255, 251, 191, 36));
        }
    }

    private void ResetStatusTiles()
    {
        StatBackendText.Text = "待检测";
        StatArchText.Text = "待检测";
        StatBepInExText.Text = "待检测";
        StatXUnityText.Text = "待检测";
        SetBadgeTone(StatLoaderBadge, StatLoaderIcon, false);
        SetBadgeTone(StatXUnityBadge, StatXUnityIcon, false);
    }

    private void UpdateQuickButtons(GameInfoDto? info)
    {
        bool dirOk = info is not null && Directory.Exists(info.GameDir);
        var launchFile = info?.LaunchTarget ?? info?.ExeName;
        OpenGameDirBtn.IsEnabled = dirOk;
        LaunchGameBtn.IsEnabled = dirOk && !string.IsNullOrEmpty(launchFile)
                                        && File.Exists(Path.Combine(info!.GameDir, launchFile));
        OpenConfigBtn.IsEnabled = info is not null && info.HasConfig && !string.IsNullOrEmpty(info.ConfigPath);
        OpenTransDirBtn.IsEnabled = info is not null && !string.IsNullOrEmpty(info.TranslationDir);
        if (ClearTransCacheBtn is not null)
            ClearTransCacheBtn.IsEnabled = info is not null && !string.IsNullOrEmpty(info.TranslationDir) && Directory.Exists(info.TranslationDir);
    }

    // ==================== 排版预设与摘要 ====================
    private void PresetSmartDefault_Click(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;
        CfgForceWrapToggle.IsOn = true;
        CfgSplitCharsBox.Value = 0;
        CfgLineSpacingBox.Text = "0.85";
        CfgTextGetterToggle.IsOn = true;
        CfgBatchingToggle.IsOn = true;
        CfgIgnoreWhitespaceToggle.IsOn = true;
        CfgMaxCharsBox.Value = 400;
        CfgMinDialogueBox.Value = 20;
        CfgReloadOnChangeToggle.IsOn = true;
        CfgImguiToggle.IsOn = true;
        _isInitializing = false;
        UpdateAdvancedSummary();
        RefreshConfigCardInheritanceBadges();
        ConfigFooterStatusText.Text = "已套用「省心默认」预设（自动换行不强制断行），点保存即可生效。";
    }

    private void PresetVisualNovel_Click(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;
        CfgForceWrapToggle.IsOn = true;
        CfgSplitCharsBox.Value = 26;
        CfgLineSpacingBox.Text = "0.82";
        CfgTextGetterToggle.IsOn = true;
        CfgBatchingToggle.IsOn = true;
        CfgIgnoreWhitespaceToggle.IsOn = true;
        CfgMaxCharsBox.Value = 500;
        CfgMinDialogueBox.Value = 15;
        CfgReloadOnChangeToggle.IsOn = true;
        CfgImguiToggle.IsOn = true;
        SelectComboValue(FromLangBox, "ja");
        _isInitializing = false;
        UpdateAdvancedSummary();
        RefreshConfigCardInheritanceBadges();
        ConfigFooterStatusText.Text = "已套用「Galgame / 视觉小说」预设（上限 500 字、26 字断行），点保存生效。";
    }

    private void PresetAction3D_Click(object sender, RoutedEventArgs e)
    {
        _isInitializing = true;
        CfgForceWrapToggle.IsOn = true;
        CfgSplitCharsBox.Value = 0;
        CfgLineSpacingBox.Text = "";
        CfgTextGetterToggle.IsOn = false;
        CfgBatchingToggle.IsOn = true;
        CfgIgnoreWhitespaceToggle.IsOn = true;
        CfgMaxCharsBox.Value = 300;
        CfgMinDialogueBox.Value = 20;
        CfgReloadOnChangeToggle.IsOn = true;
        CfgImguiToggle.IsOn = false;
        _isInitializing = false;
        UpdateAdvancedSummary();
        RefreshConfigCardInheritanceBadges();
        ConfigFooterStatusText.Text = "已套用「3D / RPG 通用」预设，点保存生效。";
    }

    private void UpdateAdvancedSummary()
    {
        if (AdvancedSummaryText is null || CfgForceWrapToggle is null || CfgSplitCharsBox is null || CfgLineSpacingBox is null || CfgBatchingToggle is null) return;
        uint split = GetSplitCharsValue();
        var wrapPart = CfgForceWrapToggle.IsOn ? "自动换行" : "原样换行";
        var splitPart = split > 0 ? $"{split}字断行" : "不断行";
        var linePart = string.IsNullOrWhiteSpace(CfgLineSpacingBox.Text) ? "原行距" : $"行距 {CfgLineSpacingBox.Text.Trim()}";
        var batchPart = CfgBatchingToggle.IsOn ? "批量加速" : "逐条翻译";
        AdvancedSummaryText.Text = $"{wrapPart} · {splitPart} · {linePart} · {batchPart}";
    }

    private uint GetSplitCharsValue()
    {
        return GetNumberBoxUint(CfgSplitCharsBox, 0);
    }

    private static uint GetNumberBoxUint(NumberBox box, uint fallback)
    {
        return box is null || double.IsNaN(box.Value) ? fallback : (uint)Math.Max(0, Math.Round(box.Value));
    }

    private InstallRequest BuildInstallRequest(string dir)
    {
        var loaderMode = LoaderModeBox.SelectedIndex switch
        {
            1 => "bepinex",
            2 => "reipatcher",
            3 => "melonmod",
            _ => "auto"
        };

        var rawEndpoint = EndpointBox.SelectedItem?.ToString() ?? "GoogleTranslateV2";
        bool useBuiltInBridge = rawEndpoint.StartsWith("UniLexBridge", StringComparison.OrdinalIgnoreCase);
        var effectiveEndpoint = useBuiltInBridge ? "CustomTranslate" : rawEndpoint;
        var effectiveCustomUrl = useBuiltInBridge
            ? $"http://127.0.0.1:{_settings.BridgePort}/translate"
            : (CfgCustomUrlBox?.Text?.Trim() ?? string.Empty);

        return new InstallRequest(
            GameDir: dir,
            Endpoint: effectiveEndpoint,
            FromLang: GetEditableComboValue(FromLangBox, "ja"),
            TargetLang: GetEditableComboValue(TargetLangBox, "zh-CN"),
            MirrorPrefix: MirrorBox.Text?.Trim() ?? string.Empty,
            FallbackTmpFont: CfgTmpFontBox?.Text?.Trim() ?? string.Empty,
            AutoInstallTmpFont: CfgAutoTmpFontToggle?.IsOn ?? true,
            ForceReinstallBepInEx: ForceReinstallCheck.IsChecked == true,
            CacheDir: _cacheDir,
            LoaderMode: loaderMode,
            ForceUiResizing: CfgForceWrapToggle?.IsOn ?? true,
            ForceSplitChars: GetSplitCharsValue(),
            LineSpacingScale: CfgLineSpacingBox?.Text?.Trim() ?? string.Empty,
            TextGetterCompat: CfgTextGetterToggle?.IsOn ?? true,
            CustomEndpointUrl: effectiveCustomUrl,
            EnableBatching: CfgBatchingToggle?.IsOn ?? true,
            MaxCharsPerTranslation: GetNumberBoxUint(CfgMaxCharsBox, 400),
            IgnoreWhitespaceInDialogue: CfgIgnoreWhitespaceToggle?.IsOn ?? true,
            MinDialogueChars: GetNumberBoxUint(CfgMinDialogueBox, 20),
            ReloadTranslationsOnFileChange: CfgReloadOnChangeToggle?.IsOn ?? true,
            OverrideFont: CfgOverrideFontBox?.Text?.Trim() ?? string.Empty,
            EnableUgui: CfgUguiToggle?.IsOn ?? true,
            EnableNgui: CfgNguiToggle?.IsOn ?? true,
            EnableTmp: CfgTmpToggle?.IsOn ?? true,
            EnableImgui: CfgImguiToggle?.IsOn ?? true,
            EnableTextMesh: CfgTextMeshToggle?.IsOn ?? true,
            DeepLAuthKey: CfgDeepLKeyBox?.Text?.Trim() ?? string.Empty,
            BaiduAppId: CfgBaiduAppIdBox?.Text?.Trim() ?? string.Empty,
            BaiduAppSecret: CfgBaiduSecretBox?.Text?.Trim() ?? string.Empty,
            GoogleApiKey: CfgGoogleKeyBox?.Text?.Trim() ?? string.Empty,
            ExtraIniEntries: BuildMergedExtraIniForGame()
        );
    }

    private List<IniEntryDto> BuildMergedExtraIniForGame()
    {
        var merged = new Dictionary<string, IniEntryDto>(StringComparer.OrdinalIgnoreCase);
        if (_settings.ExtraIniDefaults is not null)
        {
            foreach (var kv in _settings.ExtraIniDefaults)
            {
                var parts = kv.Key.Split('|', 2);
                if (parts.Length == 2)
                {
                    merged[kv.Key] = new IniEntryDto(parts[0], parts[1], kv.Value);
                }
            }
        }
        foreach (var kv in _modifiedExtraIni)
        {
            merged[kv.Key] = kv.Value;
        }
        return merged.Values.ToList();
    }

    private ManagedGameRecord? GetGameRecord(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return null;
        return _gamesHistory.FirstOrDefault(g => string.Equals(g.GameDir, dir, StringComparison.OrdinalIgnoreCase));
    }

    private List<string> ComputeOverriddenKeysAgainstGlobal(InstallRequest req)
    {
        var ov = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.Equals(req.Endpoint, _settings.Endpoint, StringComparison.OrdinalIgnoreCase)) ov.Add("Service|Endpoint");
        if (!string.Equals(req.FromLang, _settings.FromLang, StringComparison.OrdinalIgnoreCase)) ov.Add("General|FromLanguage");
        if (!string.Equals(req.TargetLang, _settings.TargetLang, StringComparison.OrdinalIgnoreCase)) ov.Add("General|Language");
        if (req.EnableBatching != _settings.EnableBatching) ov.Add("Behaviour|EnableBatching");
        if (req.IgnoreWhitespaceInDialogue != _settings.IgnoreWhitespaceInDialogue) ov.Add("Behaviour|IgnoreWhitespaceInDialogue");
        if (req.MaxCharsPerTranslation != _settings.MaxCharsPerTranslation) ov.Add("Behaviour|MaxCharactersPerTranslation");
        if (req.MinDialogueChars != _settings.MinDialogueChars) ov.Add("Behaviour|MinDialogueChars");
        if (req.ReloadTranslationsOnFileChange != _settings.ReloadTranslationsOnFileChange) ov.Add("Behaviour|ReloadTranslationsOnFileChange");
        if (req.ForceUiResizing != _settings.ForceUiResizing) ov.Add("Behaviour|ForceUIResizing");
        if (req.ForceSplitChars != _settings.ForceSplitChars) ov.Add("Behaviour|ForceSplitTextAfterCharacters");
        if (!string.Equals(req.LineSpacingScale, _settings.LineSpacingScale, StringComparison.Ordinal)) ov.Add("Behaviour|ResizeUILineSpacingScale");
        if (!string.Equals(req.OverrideFont, _settings.OverrideFont, StringComparison.Ordinal)) ov.Add("Behaviour|OverrideFont");
        if (!string.Equals(req.FallbackTmpFont, _settings.FallbackTmpFont, StringComparison.Ordinal)) ov.Add("Behaviour|FallbackFontTextMeshPro");
        if (req.TextGetterCompat != _settings.TextGetterCompat) ov.Add("Behaviour|TextGetterCompatibilityMode");
        if (req.EnableUgui != _settings.EnableUgui) ov.Add("TextFrameworks|EnableUGUI");
        if (req.EnableNgui != _settings.EnableNgui) ov.Add("TextFrameworks|EnableNGUI");
        if (req.EnableTmp != _settings.EnableTmp) ov.Add("TextFrameworks|EnableTextMeshPro");
        if (req.EnableImgui != _settings.EnableImgui) ov.Add("TextFrameworks|EnableIMGUI");
        if (req.EnableTextMesh != _settings.EnableTextMesh) ov.Add("TextFrameworks|EnableTextMesh");
        if (!string.Equals(req.CustomEndpointUrl, _settings.CustomEndpointUrl, StringComparison.Ordinal)) ov.Add("Custom|Url");
        if (!string.Equals(req.DeepLAuthKey, _settings.DeepLAuthKey, StringComparison.Ordinal)) ov.Add("DeepL|ApiKey");
        if (!string.Equals(req.BaiduAppId, _settings.BaiduAppId, StringComparison.Ordinal)) ov.Add("Baidu|BaiduAppId");
        if (!string.Equals(req.BaiduAppSecret, _settings.BaiduAppSecret, StringComparison.Ordinal)) ov.Add("Baidu|BaiduAppSecret");
        if (!string.Equals(req.GoogleApiKey, _settings.GoogleApiKey, StringComparison.Ordinal)) ov.Add("GoogleLegitimate|GoogleAPIKey");

        foreach (var kv in _modifiedExtraIni)
        {
            var gVal = _settings.ExtraIniDefaults is not null && _settings.ExtraIniDefaults.TryGetValue(kv.Key, out var v) ? v : null;
            if (!string.Equals(kv.Value.Value, gVal, StringComparison.Ordinal))
            {
                ov.Add(kv.Key);
            }
        }
        return ov.ToList();
    }

    private async Task<int> SyncGlobalDefaultsToManagedGamesAsync()
    {
        int syncedCount = 0;
        var snapshot = _gamesHistory.ToList();
        var s = _settings;

        await Task.Run(() =>
        {
            foreach (var game in snapshot)
            {
                if (string.IsNullOrWhiteSpace(game.GameDir) || !Directory.Exists(game.GameDir)) continue;
                var readRes = NativeCore.ReadGameConfig(game.GameDir);
                if (!readRes.Ok || readRes.Data is null) continue;

                var gIni = readRes.Data;
                var ov = new HashSet<string>(game.OverriddenKeys ?? [], StringComparer.OrdinalIgnoreCase);

                var extraEntries = new List<IniEntryDto>();
                if (s.ExtraIniDefaults is not null)
                {
                    foreach (var kv in s.ExtraIniDefaults)
                    {
                        if (ov.Contains(kv.Key)) continue;
                        var parts = kv.Key.Split('|', 2);
                        if (parts.Length == 2)
                        {
                            extraEntries.Add(new IniEntryDto(parts[0], parts[1], kv.Value));
                        }
                    }
                }

                var req = new InstallRequest(
                    GameDir: game.GameDir,
                    Endpoint: ov.Contains("Service|Endpoint") ? gIni.Endpoint : s.Endpoint,
                    FromLang: ov.Contains("General|FromLanguage") ? gIni.FromLang : s.FromLang,
                    TargetLang: ov.Contains("General|Language") ? gIni.TargetLang : s.TargetLang,
                    MirrorPrefix: s.MirrorPrefix,
                    FallbackTmpFont: ov.Contains("Behaviour|FallbackFontTextMeshPro") ? gIni.FallbackTmpFont : s.FallbackTmpFont,
                    AutoInstallTmpFont: s.AutoInstallTmpFont,
                    ForceReinstallBepInEx: false,
                    CacheDir: _cacheDir,
                    LoaderMode: "auto",
                    ForceUiResizing: ov.Contains("Behaviour|ForceUIResizing") ? gIni.ForceUiResizing : s.ForceUiResizing,
                    ForceSplitChars: ov.Contains("Behaviour|ForceSplitTextAfterCharacters") ? gIni.ForceSplitChars : s.ForceSplitChars,
                    LineSpacingScale: ov.Contains("Behaviour|ResizeUILineSpacingScale") ? gIni.LineSpacingScale : s.LineSpacingScale,
                    TextGetterCompat: ov.Contains("Behaviour|TextGetterCompatibilityMode") ? gIni.TextGetterCompat : s.TextGetterCompat,
                    CustomEndpointUrl: ov.Contains("Custom|Url") ? gIni.CustomEndpointUrl : s.CustomEndpointUrl,
                    EnableBatching: ov.Contains("Behaviour|EnableBatching") ? gIni.EnableBatching : s.EnableBatching,
                    MaxCharsPerTranslation: ov.Contains("Behaviour|MaxCharactersPerTranslation") ? gIni.MaxCharsPerTranslation : s.MaxCharsPerTranslation,
                    IgnoreWhitespaceInDialogue: ov.Contains("Behaviour|IgnoreWhitespaceInDialogue") ? gIni.IgnoreWhitespaceInDialogue : s.IgnoreWhitespaceInDialogue,
                    MinDialogueChars: ov.Contains("Behaviour|MinDialogueChars") ? gIni.MinDialogueChars : s.MinDialogueChars,
                    ReloadTranslationsOnFileChange: ov.Contains("Behaviour|ReloadTranslationsOnFileChange") ? gIni.ReloadTranslationsOnFileChange : s.ReloadTranslationsOnFileChange,
                    OverrideFont: ov.Contains("Behaviour|OverrideFont") ? gIni.OverrideFont : s.OverrideFont,
                    EnableUgui: ov.Contains("TextFrameworks|EnableUGUI") ? gIni.EnableUgui : s.EnableUgui,
                    EnableNgui: ov.Contains("TextFrameworks|EnableNGUI") ? gIni.EnableNgui : s.EnableNgui,
                    EnableTmp: ov.Contains("TextFrameworks|EnableTextMeshPro") ? gIni.EnableTmp : s.EnableTmp,
                    EnableImgui: ov.Contains("TextFrameworks|EnableIMGUI") ? gIni.EnableImgui : s.EnableImgui,
                    EnableTextMesh: ov.Contains("TextFrameworks|EnableTextMesh") ? gIni.EnableTextMesh : s.EnableTextMesh,
                    DeepLAuthKey: ov.Contains("DeepL|ApiKey") ? gIni.DeepLAuthKey : s.DeepLAuthKey,
                    BaiduAppId: ov.Contains("Baidu|BaiduAppId") ? gIni.BaiduAppId : s.BaiduAppId,
                    BaiduAppSecret: ov.Contains("Baidu|BaiduAppSecret") ? gIni.BaiduAppSecret : s.BaiduAppSecret,
                    GoogleApiKey: ov.Contains("GoogleLegitimate|GoogleAPIKey") ? gIni.GoogleApiKey : s.GoogleApiKey,
                    ExtraIniEntries: extraEntries
                );

                var saveRes = NativeCore.SaveConfigOnly(req);
                if (saveRes.Ok) syncedCount++;
            }
        });

        if (syncedCount > 0 && _lastGameInfo is not null && Directory.Exists(_lastGameInfo.GameDir))
        {
            await LoadExistingGameIniAsync(_lastGameInfo.GameDir);
        }

        return syncedCount;
    }

    private async void CheckPluginUpdate_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true, "正在查询 GitHub 与 BepInEx BE 最新版本...");
        try
        {
            var res = await Task.Run(NativeCore.CheckPluginUpdates);
            if (res.Ok && res.Data is not null)
            {
                var d = res.Data;
                var il2cppInfo = string.IsNullOrEmpty(d.BepInEx6Il2CppVersion) ? "未匹配" : d.BepInEx6Il2CppVersion;
                var beInfo = string.IsNullOrEmpty(d.BepInEx6BeVersion) ? "暂未拉取到" : d.BepInEx6BeVersion;
                AppendLog(
                    $"插件最新版本查询成功:\n" +
                    $"  • XUnity.AutoTranslator: {d.XUnityVersion} (BepInEx / IL2CPP / ReiPatcher / MelonMod)\n" +
                    $"  • BepInEx 5 (Mono): {d.BepInEx5Version}\n" +
                    $"  • BepInEx 6 (IL2CPP 预发布): {il2cppInfo}\n" +
                    $"  • BepInEx 6 (IL2CPP BE): {beInfo}");
            }
            else
            {
                AppendLog($"查询插件更新失败: {res.Error}");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"查询插件更新异常: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void Install_Click(object sender, RoutedEventArgs e)
    {
        var dir = GameDirBox.Text.Trim();
        if (string.IsNullOrEmpty(dir))
        {
            AppendLog("请先选择或拖入 Unity 游戏根目录。");
            return;
        }

        // 部署单游戏只写入该游戏目录，不污染全局默认模板
        var req = BuildInstallRequest(dir);
        bool isReinstall = ForceReinstallCheck.IsChecked == true;
        var actionTitle = isReinstall ? "正在重新安装汉化框架..." : "正在部署 / 更新汉化...";

        SetUserStatus(
            "working",
            actionTitle,
            "请稍候，顶部进度条实时显示下载与解压速度",
            "⟳ 正在校验本地缓存并匹配最佳插件版本...",
            "⟳ 完成后将自动无损写入汉化配置文件"
        );
        SetBusy(true, actionTitle);
        bool installOk = false;
        string? installMsg = null;
        string? installErr = null;
        try
        {
            var res = await Task.Run(() => NativeCore.InstallAndConfigure(req));
            installOk = res.Ok;
            installMsg = res.Data;
            installErr = res.Error;
            AppendLog(res.Ok ? (res.Data ?? "部署完成。") : $"部署失败: {res.Error}");
        }
        catch (Exception ex)
        {
            installErr = ex.Message;
            AppendLog($"部署过程异常: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
            await RefreshCacheInfoAsync();
        }

        if (installOk)
        {
            await RunDetectAsync(dir);
            DetectBar.IsOpen = true;
            DetectBar.Severity = InfoBarSeverity.Success;
            DetectBar.Title = isReinstall ? "重新安装完成" : "一键部署完成";
            DetectBar.Message = "汉化框架与配置已全部就绪，点击「启动游戏」即可开始游玩！";
            var summaryFirstLine = (installMsg ?? "部署完成").Split('\n').FirstOrDefault()?.Trim() ?? "部署完成";
            SetUserStatus(
                "success",
                isReinstall ? "重新安装成功！" : "汉化部署成功！",
                $"完成时间 {DateTime.Now:HH:mm:ss}",
                $"✓ {summaryFirstLine}",
                "✓ 配置文件已无损写入（未改动全局默认模板）",
                "→ 点击上方「启动游戏」即可体验汉化（游戏内 ALT+0 呼出面板）"
            );
        }
        else
        {
            DetectBar.IsOpen = true;
            DetectBar.Severity = InfoBarSeverity.Error;
            DetectBar.Title = isReinstall ? "重新安装失败" : "部署失败";
            DetectBar.Message = installErr ?? "未知错误";
            SetUserStatus(
                "error",
                isReinstall ? "重新安装失败" : "部署失败",
                "请检查下方原因，或展开技术日志排查",
                $"✕ 失败原因：{installErr ?? "未知错误"}",
                "→ 若为网络问题，可在「设置与关于」配置 GitHub 加速镜像后重试"
            );
        }
    }

    private async void SaveConfigOnly_Click(object sender, RoutedEventArgs e)
    {
        await SaveToCurrentGameIniAsync();
    }

    private async Task SaveToCurrentGameIniAsync()
    {
        var dir = GameDirBox.Text.Trim();
        if (string.IsNullOrEmpty(dir))
        {
            AppendLog("请先选择或拖入 Unity 游戏根目录。");
            ConfigFooterStatusText.Text = "请先在「汉化工作台」选择游戏目录。";
            return;
        }

        // 只写入当前游戏 Config.ini，不修改全局默认模板
        var req = BuildInstallRequest(dir);

        try
        {
            var res = await Task.Run(() => NativeCore.SaveConfigOnly(req));
            if (res.Ok)
            {
                var rec = GetGameRecord(dir);
                if (rec is not null)
                {
                    rec.OverriddenKeys = ComputeOverriddenKeysAgainstGlobal(req);
                    SaveGamesHistory();
                }
                _modifiedExtraIni.Clear();
                ApplyConfigScopeVisuals();
                DetectBar.IsOpen = true;
                DetectBar.Severity = InfoBarSeverity.Success;
                DetectBar.Title = "配置已保存";
                DetectBar.Message = "已直接写入游戏 Config.ini，如游戏运行中按 ALT + R 即可热重载生效！";
                ConfigFooterStatusText.Text = $"[{DateTime.Now:HH:mm:ss}] 已无损保存至游戏 Config.ini，游戏内按 ALT + R 立即生效！";
                SetUserStatus(
                    "success",
                    "配置已保存至当前游戏",
                    $"保存时间 {DateTime.Now:HH:mm:ss}",
                    "✓ 已无损合并写入游戏 Config.ini（不影响全局默认模板）",
                    "→ 如果游戏正在运行，切回游戏按 ALT + R 即可热重载生效！"
                );
                AppendLog(res.Data ?? "配置已保存。");
                await LoadExistingGameIniAsync(dir);
            }
            else
            {
                DetectBar.IsOpen = true;
                DetectBar.Severity = InfoBarSeverity.Warning;
                DetectBar.Title = "保存配置失败";
                DetectBar.Message = res.Error ?? "未知错误";
                ConfigFooterStatusText.Text = $"保存失败：{res.Error}";
                SetUserStatus(
                    "error",
                    "保存配置失败",
                    res.Error ?? "未知错误",
                    $"✕ {res.Error ?? "未知错误"}"
                );
                AppendLog($"保存配置失败: {res.Error}");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"保存配置异常: {ex.Message}");
        }
    }

    private async void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var dir = GameDirBox.Text.Trim();
        if (string.IsNullOrEmpty(dir))
        {
            AppendLog("请先选择需要卸载还原的游戏目录。");
            return;
        }

        var backupCheck = new CheckBox
        {
            Content = "清理前自动备份译文目录到 UniLex_Translation_Backup",
            IsChecked = true
        };

        var dialog = new ContentDialog
        {
            Title = "确认卸载汉化文件？",
            Content = new StackPanel
            {
                Spacing = 12,
                Children =
                {
                    new TextBlock
                    {
                        Text = $"即将清理以下目录中的汉化加载器与 XUnity 文件（若使用过 ReiPatcher 会自动还原原版 UnityEngine.dll）：\n{dir}",
                        TextWrapping = TextWrapping.Wrap
                    },
                    backupCheck
                }
            },
            PrimaryButtonText = "确认卸载",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.Content.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        var req = new UninstallRequest(dir, backupCheck.IsChecked == true);
        SetBusy(true, "正在清理汉化文件并还原...");
        try
        {
            var res = await Task.Run(() => NativeCore.Uninstall(req));
            AppendLog(res.Ok ? (res.Data ?? "卸载完成。") : $"卸载失败: {res.Error}");
        }
        catch (Exception ex)
        {
            AppendLog($"卸载异常: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
            await RunDetectAsync(dir);
        }
    }

    // ==================== 本地缓存管理 ====================
    private async Task RefreshCacheInfoAsync()
    {
        CachePathText.Text = $"缓存目录: {Path.Combine(_cacheDir, "packages")}";
        try
        {
            var res = await Task.Run(() => NativeCore.GetCacheInfo(_cacheDir));
            if (res.Ok && res.Data is not null)
            {
                var info = res.Data;
                var sizeText = FormatBytes(info.TotalBytes);

                KpiCacheCount.Text = $"{info.FileCount} 个";
                KpiCacheSize.Text = sizeText;
                KpiGameCount.Text = $"{_gamesHistory.Count} 款";

                DeployCacheSummaryText.Text = info.FileCount == 0
                    ? "本地缓存：暂无"
                    : $"本地缓存：{info.FileCount} 包 · {sizeText}";

                CacheFilesList.Children.Clear();
                if (info.Files.Count == 0)
                {
                    CacheFilesList.Children.Add(new TextBlock
                    {
                        Text = "完成任意一次汉化部署后，BepInEx 与 XUnity 压缩包会自动保存在此处，后续部署其他游戏直接秒装。",
                        Opacity = 0.65,
                        FontSize = 12,
                        TextWrapping = TextWrapping.Wrap
                    });
                }
                else
                {
                    foreach (var file in info.Files)
                    {
                        var row = new Border
                        {
                            Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                            CornerRadius = new CornerRadius(6),
                            Padding = new Thickness(12, 9, 12, 9)
                        };
                        var grid = new Grid { ColumnSpacing = 10 };
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                        var icon = new FontIcon
                        {
                            FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                            Glyph = "\uF012",
                            FontSize = 15,
                            Foreground = new SolidColorBrush(Color.FromArgb(255, 96, 165, 250)),
                            VerticalAlignment = VerticalAlignment.Center
                        };

                        var nameText = new TextBlock
                        {
                            Text = file.Name,
                            FontSize = 13,
                            VerticalAlignment = VerticalAlignment.Center,
                            TextTrimming = TextTrimming.CharacterEllipsis
                        };

                        var sizePill = new Border
                        {
                            Background = new SolidColorBrush(Color.FromArgb(30, 59, 130, 246)),
                            CornerRadius = new CornerRadius(10),
                            Padding = new Thickness(8, 2, 8, 2),
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = new TextBlock
                            {
                                Text = FormatBytes(file.SizeBytes),
                                FontSize = 11,
                                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                            }
                        };

                        Grid.SetColumn(nameText, 1);
                        Grid.SetColumn(sizePill, 2);
                        grid.Children.Add(icon);
                        grid.Children.Add(nameText);
                        grid.Children.Add(sizePill);
                        row.Child = grid;
                        CacheFilesList.Children.Add(row);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            DeployCacheSummaryText.Text = $"读取缓存状态失败: {ex.Message}";
        }
    }

    private async void RefreshCache_Click(object sender, RoutedEventArgs e) => await RefreshCacheInfoAsync();

    private void OpenCacheDir_Click(object sender, RoutedEventArgs e)
    {
        var pkgDir = Path.Combine(_cacheDir, "packages");
        try { Directory.CreateDirectory(pkgDir); } catch { }
        OpenInExplorer(pkgDir);
    }

    private async void ClearCache_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "确认清空本地缓存池？",
            Content = "将删除程序目录下 .\\cache 中缓存的 BepInEx / XUnity 压缩包，不会影响已汉化的游戏。",
            PrimaryButtonText = "确认清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.Content.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        SetBusy(true, "正在清理本地缓存...");
        try
        {
            var res = await Task.Run(() => NativeCore.ClearCache(_cacheDir));
            AppendLog(res.Ok ? (res.Data ?? "缓存已清理。") : $"清理缓存失败: {res.Error}");
        }
        finally
        {
            SetBusy(false);
            await RefreshCacheInfoAsync();
        }
    }

    // ==================== 游戏库历史记录 ====================
    private void UpsertGameHistory(GameInfoDto info)
    {
        var name = Path.GetFileName(info.GameDir.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(name)) name = info.ExeName ?? info.GameDir;

        var existingOverrides = GetGameRecord(info.GameDir)?.OverriddenKeys ?? [];
        _gamesHistory.RemoveAll(g => string.Equals(g.GameDir, info.GameDir, StringComparison.OrdinalIgnoreCase));
        _gamesHistory.Insert(0, new ManagedGameRecord
        {
            GameDir = info.GameDir,
            DisplayName = name,
            ExeName = info.ExeName ?? "",
            Backend = info.Backend,
            Arch = info.Arch,
            Loader = info.ActiveLoader != "None" ? info.ActiveLoader : info.RecommendedLoader,
            HasXUnity = info.HasXUnity,
            LastUpdated = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
            OverriddenKeys = existingOverrides
        });

        if (_gamesHistory.Count > 20) _gamesHistory = _gamesHistory.Take(20).ToList();

        SaveGamesHistory();
        RenderGamesHistory();
    }

    private static Border MakePill(string text, Color bg, Color fg)
    {
        return new Border
        {
            Background = new SolidColorBrush(bg),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(7, 1, 7, 1),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = new SolidColorBrush(fg)
            }
        };
    }

    private void RenderGamesHistory()
    {
        KpiGameCount.Text = $"{_gamesHistory.Count} 款";
        GamesHistoryList.Children.Clear();
        if (_gamesHistory.Count == 0)
        {
            GamesHistoryList.Children.Add(new TextBlock
            {
                Text = "暂无游戏记录。在“汉化工作台”识别任意 Unity 游戏后会自动保存在这里。",
                Opacity = 0.65,
                FontSize = 12
            });
            return;
        }

        foreach (var item in _gamesHistory.ToList())
        {
            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12, 10, 12, 10)
            };

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var gameIcon = new Border
            {
                Width = 34,
                Height = 34,
                CornerRadius = new CornerRadius(8),
                Background = new SolidColorBrush(item.HasXUnity
                    ? Color.FromArgb(36, 16, 185, 129)
                    : Color.FromArgb(36, 59, 130, 246)),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new FontIcon
                {
                    FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                    Glyph = "\uE7FC",
                    FontSize = 15,
                    Foreground = new SolidColorBrush(item.HasXUnity
                        ? Color.FromArgb(255, 52, 211, 153)
                        : Color.FromArgb(255, 96, 165, 250))
                }
            };

            var mid = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            titleRow.Children.Add(new TextBlock
            {
                Text = item.DisplayName,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(MakePill(item.Backend, Color.FromArgb(36, 59, 130, 246), Color.FromArgb(255, 96, 165, 250)));
            titleRow.Children.Add(MakePill(item.Arch, Color.FromArgb(36, 6, 182, 212), Color.FromArgb(255, 34, 211, 238)));
            titleRow.Children.Add(item.HasXUnity
                ? MakePill("已汉化", Color.FromArgb(36, 16, 185, 129), Color.FromArgb(255, 52, 211, 153))
                : MakePill("未部署", Color.FromArgb(36, 245, 158, 11), Color.FromArgb(255, 251, 191, 36)));

            mid.Children.Add(titleRow);
            mid.Children.Add(new TextBlock
            {
                Text = $"{item.GameDir}  ·  {item.LastUpdated}",
                FontSize = 11,
                Opacity = 0.68,
                TextTrimming = TextTrimming.CharacterEllipsis
            });

            var actions = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 6,
                VerticalAlignment = VerticalAlignment.Center
            };

            var loadBtn = new Button { Content = "载入", Padding = new Thickness(12, 5, 12, 5) };
            loadBtn.Click += async (_, _) =>
            {
                MainNav.SelectedItem = NavDeployItem;
                GameDirBox.Text = item.GameDir;
                await RunDetectAsync(item.GameDir);
            };

            var launchBtn = new Button { Content = "启动", Padding = new Thickness(10, 5, 10, 5) };
            launchBtn.Click += (_, _) =>
            {
                if (!string.IsNullOrWhiteSpace(item.ExeName))
                {
                    var exeFull = Path.Combine(item.GameDir, item.ExeName);
                    if (File.Exists(exeFull))
                    {
                        try
                        {
                            Process.Start(new ProcessStartInfo
                            {
                                FileName = exeFull,
                                WorkingDirectory = item.GameDir,
                                UseShellExecute = true
                            });
                        }
                        catch { }
                    }
                }
            };
            launchBtn.IsEnabled = !string.IsNullOrWhiteSpace(item.ExeName)
                                  && File.Exists(Path.Combine(item.GameDir, item.ExeName));

            var openBtn = new Button { Content = "目录", Padding = new Thickness(10, 5, 10, 5) };
            openBtn.Click += (_, _) => OpenInExplorer(item.GameDir);

            var delBtn = new Button { Content = "移除", Padding = new Thickness(10, 5, 10, 5) };
            delBtn.Click += (_, _) =>
            {
                _gamesHistory.RemoveAll(g => string.Equals(g.GameDir, item.GameDir, StringComparison.OrdinalIgnoreCase));
                SaveGamesHistory();
                RenderGamesHistory();
            };

            actions.Children.Add(loadBtn);
            actions.Children.Add(launchBtn);
            actions.Children.Add(openBtn);
            actions.Children.Add(delBtn);

            Grid.SetColumn(mid, 1);
            Grid.SetColumn(actions, 2);
            grid.Children.Add(gameIcon);
            grid.Children.Add(mid);
            grid.Children.Add(actions);
            card.Child = grid;
            GamesHistoryList.Children.Add(card);
        }
    }

    private void ClearGamesHistory_Click(object sender, RoutedEventArgs e)
    {
        _gamesHistory.Clear();
        SaveGamesHistory();
        RenderGamesHistory();
    }

    // ==================== 本地设置与主题切换 ====================
    private void LoadLocalState()
    {
        _settings = _store.LoadSettings();
        _gamesHistory = _store.LoadGamesHistory();

        MirrorBox.Text = _settings.MirrorPrefix;
        ApplySettingsToConfigControls(_settings, includeWorkbenchCombos: true);

        ThemeBox.SelectedIndex = _settings.Theme switch
        {
            "Light" => 1,
            "Dark" => 2,
            _ => 0
        };
        UpdateChannelBox.SelectedIndex = string.Equals(_settings.UpdateChannel, "Beta", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        if (BridgeIntervalBox is not null) BridgeIntervalBox.Value = _settings.BridgeMinIntervalMs;
        if (BridgeHfMirrorBox is not null) BridgeHfMirrorBox.Text = _settings.HfMirrorPrefix;
        if (BridgeExtUrlBox is not null) BridgeExtUrlBox.Text = _settings.ExternalApiBaseUrl;
        if (BridgeExtModelBox is not null) BridgeExtModelBox.Text = _settings.ExternalApiModel;
        if (BridgeExtKeyBox is not null) BridgeExtKeyBox.Text = _settings.ExternalApiKey;
        if (BridgeAutoStartToggle is not null) BridgeAutoStartToggle.IsOn = _settings.BridgeAutoStart;
        if (BridgeAutoLaunchModelToggle is not null) BridgeAutoLaunchModelToggle.IsOn = _settings.AutoStartLocalModelOnLaunch;
    }

    private static string GetEditableComboValue(ComboBox box, string fallback)
    {
        var txt = box.Text?.Trim();
        if (!string.IsNullOrEmpty(txt)) return txt;
        var sel = box.SelectedItem?.ToString()?.Trim();
        return string.IsNullOrEmpty(sel) ? fallback : sel;
    }

    private void WorkbenchLoaderOption_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || FooterHintText is null) return;
        FooterHintText.Text = "你修改了「注入方式」，请点击右侧「一键部署 / 更新汉化」重新部署框架文件。";
    }

    private void WorkbenchConfigOption_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing || FooterHintText is null) return;
        FooterHintText.Text = "你修改了翻译配置，直接点右侧「仅保存配置」秒生效（游戏内按 ALT+R 热重载，无需重装）。";
    }

    private static void SelectComboValue(ComboBox box, string value)
    {
        for (int i = 0; i < box.Items.Count; i++)
        {
            if (string.Equals(box.Items[i]?.ToString(), value, StringComparison.OrdinalIgnoreCase))
            {
                box.SelectedIndex = i;
                return;
            }
        }
        if (box.IsEditable && !string.IsNullOrWhiteSpace(value))
        {
            box.Text = value;
        }
    }

    private void SaveControlsIntoGlobalDefaults()
    {
        _settings.MirrorPrefix = MirrorBox.Text?.Trim() ?? "";
        _settings.Endpoint = EndpointBox.SelectedItem?.ToString() ?? "GoogleTranslateV2";
        _settings.FromLang = GetEditableComboValue(FromLangBox, "ja");
        _settings.TargetLang = GetEditableComboValue(TargetLangBox, "zh-CN");
        _settings.ForceUiResizing = CfgForceWrapToggle.IsOn;
        _settings.ForceSplitChars = GetSplitCharsValue();
        _settings.LineSpacingScale = CfgLineSpacingBox.Text?.Trim() ?? "0.85";
        _settings.TextGetterCompat = CfgTextGetterToggle.IsOn;
        _settings.CustomEndpointUrl = CfgCustomUrlBox.Text?.Trim() ?? "";
        _settings.EnableBatching = CfgBatchingToggle.IsOn;
        _settings.MaxCharsPerTranslation = GetNumberBoxUint(CfgMaxCharsBox, 400);
        _settings.IgnoreWhitespaceInDialogue = CfgIgnoreWhitespaceToggle.IsOn;
        _settings.MinDialogueChars = GetNumberBoxUint(CfgMinDialogueBox, 20);
        _settings.ReloadTranslationsOnFileChange = CfgReloadOnChangeToggle.IsOn;
        _settings.OverrideFont = CfgOverrideFontBox.Text?.Trim() ?? "";
        _settings.FallbackTmpFont = CfgTmpFontBox.Text?.Trim() ?? "";
        _settings.AutoInstallTmpFont = CfgAutoTmpFontToggle.IsOn;
        _settings.EnableUgui = CfgUguiToggle.IsOn;
        _settings.EnableNgui = CfgNguiToggle.IsOn;
        _settings.EnableTmp = CfgTmpToggle.IsOn;
        _settings.EnableImgui = CfgImguiToggle.IsOn;
        _settings.EnableTextMesh = CfgTextMeshToggle.IsOn;
        _settings.DeepLAuthKey = CfgDeepLKeyBox.Text?.Trim() ?? "";
        _settings.BaiduAppId = CfgBaiduAppIdBox.Text?.Trim() ?? "";
        _settings.BaiduAppSecret = CfgBaiduSecretBox.Text?.Trim() ?? "";
        _settings.GoogleApiKey = CfgGoogleKeyBox.Text?.Trim() ?? "";
        _settings.ExtraIniDefaults ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _modifiedGlobalExtraIni)
        {
            _settings.ExtraIniDefaults[kv.Key] = kv.Value.Value;
        }
        _modifiedGlobalExtraIni.Clear();
        SaveSettings();
    }

    private void MirrorBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.MirrorPrefix = MirrorBox.Text?.Trim() ?? "";
        SaveSettings();
    }

    private void SaveSettings() => _store.SaveSettings(_settings);
    private void SaveGamesHistory() => _store.SaveGamesHistory(_gamesHistory);

    private void ThemeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.Theme = ThemeBox.SelectedIndex switch
        {
            1 => "Light",
            2 => "Dark",
            _ => "System"
        };
        ApplyThemeFromSettings();
        SaveSettings();
    }

    private void ApplyThemeFromSettings()
    {
        RootGrid.RequestedTheme = _settings.Theme switch
        {
            "Light" => ElementTheme.Light,
            "Dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
        SyncTitleBarColors();
    }

    private async void UpdateChannelBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isInitializing) return;
        _settings.UpdateChannel = UpdateChannelBox.SelectedIndex == 1 ? "Beta" : "Stable";
        SaveSettings();
        _pendingAppUpdate = null;
        AppUpdateBar.IsOpen = false;
        var chText = _settings.UpdateChannel == "Beta" ? "测试版 (Beta)" : "正式版 (Stable)";
        AppUpdateStatusText.Text = $"已切换至「{chText}」更新通道，正在自动检查该通道最新版本...";
        await CheckAppUpdateAsync(silentIfLatest: false);
    }

    private void MirrorPresetDirect_Click(object sender, RoutedEventArgs e) => MirrorBox.Text = "";
    private void MirrorPresetGhfast_Click(object sender, RoutedEventArgs e) => MirrorBox.Text = "https://ghfast.top/";
    private void MirrorPresetGhproxy_Click(object sender, RoutedEventArgs e) => MirrorBox.Text = "https://gh-proxy.com/";

    // ==================== 应用自更新 ====================
    private async void CheckAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        await CheckAppUpdateAsync(silentIfLatest: false);
    }

    private async Task CheckAppUpdateAsync(bool silentIfLatest)
    {
        bool includePrerelease = string.Equals(_settings.UpdateChannel, "Beta", StringComparison.OrdinalIgnoreCase);
        var chLabel = includePrerelease ? "测试版 (Beta)" : "正式版 (Stable)";

        if (!silentIfLatest)
        {
            AppUpdateStatusText.Text = $"正在检查 {RepoOwner}/{RepoName} {chLabel}最新版本...";
            SetBusy(true, $"正在检查 {RepoOwner}/{RepoName} {chLabel}最新版本...");
        }

        try
        {
            var res = await Task.Run(() => NativeCore.CheckAppUpdate(RepoOwner, RepoName, CurrentVersion, includePrerelease));
            if (res.Ok && res.Data is not null)
            {
                var info = res.Data;
                if (info.HasUpdate)
                {
                    _pendingAppUpdate = info;
                    var badgeText = info.IsPrerelease ? "测试版 (Pre-release)" : "正式版";
                    AppUpdateBar.Title = $"发现 UniLex {badgeText} {info.LatestVersion}";
                    AppUpdateBar.Message = string.IsNullOrEmpty(info.DownloadUrl)
                        ? $"当前版本 v{CurrentVersion}，请前往 GitHub Releases 页面手动下载新版。"
                        : $"当前版本 v{CurrentVersion}，点击“立即更新”将自动下载 {info.AssetName} 并重启应用。";
                    AppUpdateBar.Severity = InfoBarSeverity.Informational;
                    bool hasZip = !string.IsNullOrEmpty(info.DownloadUrl);
                    ApplyAppUpdateBtn.Visibility = Visibility.Visible;
                    ApplyAppUpdateMirrorBtn.Visibility = Visibility.Visible;
                    ApplyAppUpdateBtn.IsEnabled = hasZip;
                    ApplyAppUpdateMirrorBtn.IsEnabled = hasZip;
                    AppUpdateBar.IsOpen = true;
                    AppUpdateStatusText.Text = $"发现{badgeText} {info.LatestVersion}（当前 v{CurrentVersion}），请点击顶部横幅立即更新。";
                    AppendLog($"检测到 UniLex {badgeText}: {info.LatestVersion} (当前 v{CurrentVersion})");
                }
                else if (!silentIfLatest)
                {
                    _pendingAppUpdate = null;
                    AppUpdateBar.Title = "当前已是最新版本";
                    var detailMsg = includePrerelease && !info.IsPrerelease
                        ? $"UniLex v{CurrentVersion} 已是「{chLabel}」通道最新（当前暂无更新的 Beta 预发布，远端最新正式版为 {info.LatestVersion}）。"
                        : $"UniLex v{CurrentVersion} 已是「{chLabel}」通道最新（远端：{info.LatestVersion}）。";
                    AppUpdateBar.Message = detailMsg;
                    AppUpdateBar.Severity = InfoBarSeverity.Success;
                    ApplyAppUpdateBtn.Visibility = Visibility.Collapsed;
                    ApplyAppUpdateMirrorBtn.Visibility = Visibility.Collapsed;
                    AppUpdateBar.IsOpen = true;
                    AppUpdateStatusText.Text = detailMsg;
                    AppendLog(detailMsg);
                }
            }
            else if (!silentIfLatest)
            {
                AppUpdateBar.Title = "检查软件更新失败";
                AppUpdateBar.Message = res.Error ?? "网络请求失败，请检查代理或点击下方在浏览器查看。";
                AppUpdateBar.Severity = InfoBarSeverity.Error;
                ApplyAppUpdateBtn.Visibility = Visibility.Collapsed;
                ApplyAppUpdateMirrorBtn.Visibility = Visibility.Collapsed;
                AppUpdateBar.IsOpen = true;
                AppUpdateStatusText.Text = $"检查更新失败: {res.Error}";
                AppendLog($"检查 UniLex 软件更新失败: {res.Error}");
            }
        }
        catch (Exception ex)
        {
            if (!silentIfLatest)
            {
                AppUpdateBar.Title = "检查软件更新异常";
                AppUpdateBar.Message = ex.Message;
                AppUpdateBar.Severity = InfoBarSeverity.Error;
                ApplyAppUpdateBtn.Visibility = Visibility.Collapsed;
                ApplyAppUpdateMirrorBtn.Visibility = Visibility.Collapsed;
                AppUpdateBar.IsOpen = true;
                AppUpdateStatusText.Text = $"检查更新异常: {ex.Message}";
                AppendLog($"检查 UniLex 软件更新异常: {ex.Message}");
            }
        }
        finally
        {
            if (!silentIfLatest) SetBusy(false);
        }
    }

    private async void ApplyAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        await RunAppUpdateDownloadAsync(MirrorBox.Text?.Trim() ?? string.Empty);
    }

    private async void ApplyAppUpdateMirror_Click(object sender, RoutedEventArgs e)
    {
        await RunAppUpdateDownloadAsync("https://ghfast.top/");
    }

    private void OpenReleasePage_Click(object sender, RoutedEventArgs e)
    {
        var url = !string.IsNullOrEmpty(_pendingAppUpdate?.HtmlUrl)
            ? _pendingAppUpdate.HtmlUrl
            : $"https://github.com/{RepoOwner}/{RepoName}/releases/latest";
        OpenInExplorer(url);
    }

    private async Task RunAppUpdateDownloadAsync(string mirror)
    {
        if (_pendingAppUpdate is null || string.IsNullOrEmpty(_pendingAppUpdate.DownloadUrl)) return;

        var updateUrl = _pendingAppUpdate.DownloadUrl;
        var updateTempRoot = Path.Combine(_cacheDir, "_update");
        var zipPath = Path.Combine(updateTempRoot, "UniLex-update.zip");
        var routeLabel = string.IsNullOrEmpty(mirror) ? "系统网络/代理" : $"镜像 {mirror}";

        SetBusy(true, $"正在通过 {routeLabel} 下载 UniLex {_pendingAppUpdate.LatestVersion} 更新包...");
        try
        {
            var res = await Task.Run(() => NativeCore.DownloadAppUpdate(updateUrl, mirror, zipPath));
            if (!res.Ok)
            {
                AppendLog($"下载应用更新失败: {res.Error}");
                AppUpdateBar.Severity = InfoBarSeverity.Warning;
                AppUpdateBar.Message = $"下载失败：{res.Error}（可点击“加速镜像更新”或“在浏览器中下载”）";
                AppUpdateBar.IsOpen = true;
                return;
            }

            AppendLog("更新包下载校验完成，正在启动替换脚本并重启 UniLex...");
            SelfUpdateService.LaunchSelfUpdateScript(_installRoot, _cacheDir, updateTempRoot, zipPath);
            Application.Current.Exit();
        }
        catch (Exception ex)
        {
            AppendLog($"应用更新失败: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
        }
    }

    // ==================== 面向普通用户的可视化状态卡 ====================
    private void SetUserStatus(string tone, string title, string subtitle, params string[] steps)
    {
        if (UserStatusTitle is null || UserStatusStepsPanel is null) return;
        UserStatusTitle.Text = title;
        UserStatusSubtitle.Text = subtitle;

        switch (tone)
        {
            case "success":
                UserStatusBadge.Background = new SolidColorBrush(Color.FromArgb(36, 16, 185, 129));
                UserStatusIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 52, 211, 153));
                UserStatusIcon.Glyph = "\uE73E";
                break;
            case "error":
                UserStatusBadge.Background = new SolidColorBrush(Color.FromArgb(40, 239, 68, 68));
                UserStatusIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 248, 113, 113));
                UserStatusIcon.Glyph = "\uEA39";
                break;
            case "working":
                UserStatusBadge.Background = new SolidColorBrush(Color.FromArgb(36, 245, 158, 11));
                UserStatusIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 251, 191, 36));
                UserStatusIcon.Glyph = "\uE895";
                break;
            default:
                UserStatusBadge.Background = new SolidColorBrush(Color.FromArgb(36, 59, 130, 246));
                UserStatusIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 96, 165, 250));
                UserStatusIcon.Glyph = "\uE946";
                break;
        }

        UserStatusStepsPanel.Children.Clear();
        foreach (var rawStep in steps)
        {
            if (string.IsNullOrWhiteSpace(rawStep)) continue;
            var trimmed = rawStep.Trim();

            string glyph = "\uE946";
            Color iconColor = Color.FromArgb(255, 148, 163, 184);
            string displayText = trimmed;

            if (trimmed.StartsWith("✓", StringComparison.Ordinal) || trimmed.StartsWith("✔", StringComparison.Ordinal))
            {
                glyph = "\uE930";
                iconColor = Color.FromArgb(255, 52, 211, 153);
                displayText = trimmed.Substring(1).TrimStart();
            }
            else if (trimmed.StartsWith("✕", StringComparison.Ordinal) || trimmed.StartsWith("✖", StringComparison.Ordinal) || trimmed.StartsWith("✗", StringComparison.Ordinal))
            {
                glyph = "\uEA39";
                iconColor = Color.FromArgb(255, 248, 113, 113);
                displayText = trimmed.Substring(1).TrimStart();
            }
            else if (trimmed.StartsWith("→", StringComparison.Ordinal))
            {
                glyph = "\uE72A";
                iconColor = Color.FromArgb(255, 96, 165, 250);
                displayText = trimmed.Substring(1).TrimStart();
            }
            else if (trimmed.StartsWith("•", StringComparison.Ordinal))
            {
                glyph = "\uE915";
                iconColor = Color.FromArgb(255, 34, 211, 238);
                displayText = trimmed.Substring(1).TrimStart();
            }

            var row = new Grid { ColumnSpacing = 8 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = new FontIcon
            {
                FontFamily = (FontFamily)Application.Current.Resources["SymbolThemeFontFamily"],
                Glyph = glyph,
                FontSize = 13,
                Foreground = new SolidColorBrush(iconColor),
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 0)
            };

            var tb = new TextBlock
            {
                Text = displayText,
                FontSize = 12,
                Opacity = 0.88,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(tb, 1);

            row.Children.Add(icon);
            row.Children.Add(tb);
            UserStatusStepsPanel.Children.Add(row);
        }
    }

    private void CopyLog_Click(object sender, RoutedEventArgs e)
    {
        var pkg = new DataPackage();
        pkg.SetText(LogBox.Text ?? "");
        Clipboard.SetContent(pkg);
        UserStatusSubtitle.Text = "技术日志已复制到剪贴板。";
    }

    // ==================== 快捷操作 ====================
    private async void LaunchGame_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGameInfo is null) return;
        var target = _lastGameInfo.LaunchTarget ?? _lastGameInfo.ExeName;
        if (string.IsNullOrEmpty(target)) return;
        var fullPath = Path.Combine(_lastGameInfo.GameDir, target);
        if (!File.Exists(fullPath)) return;

        // 若当前游戏使用内置 UniLexBridge，按设置在启动游戏前自动拉起网关与所选本地模型
        var selectedEp = EndpointBox.SelectedItem?.ToString() ?? "";
        bool usesBridge = selectedEp.StartsWith("UniLexBridge", StringComparison.OrdinalIgnoreCase)
            || (selectedEp.Equals("CustomTranslate", StringComparison.OrdinalIgnoreCase)
                && (CfgCustomUrlBox?.Text?.Contains($"127.0.0.1:{_settings.BridgePort}", StringComparison.OrdinalIgnoreCase) == true));
        if (usesBridge && _settings.AutoStartLocalModelOnLaunch)
        {
            await EnsureBridgeStartedAsync(startLocalModelIfConfigured: true);
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = fullPath,
                WorkingDirectory = _lastGameInfo.GameDir,
                UseShellExecute = true
            });
            AppendLog($"已启动游戏: {target}");
        }
        catch (Exception ex)
        {
            AppendLog($"启动游戏失败: {ex.Message}");
        }
    }

    // ==================== 本地翻译网关与多本地 AI 模型管理 ====================
    private void ConfigureBridgeFromSettings()
    {
        var spec = LocalAiModelService.GetSpec(_settings.SelectedLocalModelId);
        var mode = _settings.BridgeMode;
        bool isSugoi = mode == "SugoiLocal"
            || (mode == "ExternalOpenAi" && (_settings.ExternalApiBaseUrl?.Contains(":14366", StringComparison.Ordinal) == true));
        var effectiveMode = isSugoi ? "SugoiLocal" : mode;
        string llmBase = effectiveMode == "LocalLlm"
            ? $"http://127.0.0.1:{_settings.LocalLlmPort}/v1"
            : _settings.ExternalApiBaseUrl;
        string llmModel = effectiveMode == "LocalLlm" ? spec.Id : _settings.ExternalApiModel;
        string llmKey = effectiveMode == "LocalLlm" ? "" : _settings.ExternalApiKey;
        bool isSakura = effectiveMode == "LocalLlm"
            ? spec.IsSakuraPrompt
            : (_settings.ExternalApiModel?.Contains("sakura", StringComparison.OrdinalIgnoreCase) == true);

        _bridge.Configure(effectiveMode, _settings.BridgePort, _settings.BridgeMinIntervalMs, llmBase, llmModel, llmKey, isSakura);
    }

    private void OnBridgeStatsChanged(BridgeStats stats)
    {
        this.DispatcherQueue.TryEnqueue(() => UpdateBridgeStatusUi(stats));
    }

    private void UpdateBridgeStatusUi(BridgeStats stats)
    {
        if (BridgeStatusTitleText is null || BridgeStatsText is null) return;

        BridgeUrlPillText.Text = stats.ListenUrl;
        if (stats.IsRunning)
        {
            var modeLabel = stats.Mode switch
            {
                "LocalLlm" => $"本地 AI · {LocalAiModelService.GetSpec(_settings.SelectedLocalModelId).DisplayName}",
                "ExternalOpenAi" => $"外部 API · {_settings.ExternalApiModel}",
                _ => "免费高速防封池"
            };
            BridgeStatusTitleText.Text = $"本地翻译网关：运行中（{modeLabel}）";
            BridgeStatusBadge.Background = new SolidColorBrush(Color.FromArgb(36, 16, 185, 129));
            BridgeStatusIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 52, 211, 153));
            BridgeToggleBtnText.Text = "停止网关";
            BridgeToggleIcon.Glyph = "\uE71A";
        }
        else
        {
            BridgeStatusTitleText.Text = "本地翻译网关：已停止";
            BridgeStatusBadge.Background = new SolidColorBrush(Color.FromArgb(36, 100, 116, 139));
            BridgeStatusIcon.Foreground = new SolidColorBrush(Color.FromArgb(255, 148, 163, 184));
            BridgeToggleBtnText.Text = "启动网关";
            BridgeToggleIcon.Glyph = "\uE768";
        }

        var errPart = string.IsNullOrEmpty(stats.LastError) ? "" : $" · 最近错误：{stats.LastError}";
        BridgeStatsText.Text = $"总请求 {stats.TotalRequests} · 缓存命中 {stats.CacheHits} · 平均延迟 {stats.AvgLatencyMs} ms · 后端：{stats.LastProvider}{errPart}";
        if (BridgeLiveSampleText is not null)
        {
            if (!string.IsNullOrEmpty(stats.LastSample))
            {
                BridgeLiveSampleText.Text = stats.LastSample;
                BridgeLiveSampleText.Visibility = Visibility.Visible;
            }
            else
            {
                BridgeLiveSampleText.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void BridgePresetSugoi_Click(object sender, RoutedEventArgs e)
    {
        BridgeExtUrlBox.Text = "http://127.0.0.1:14366";
        BridgeExtModelBox.Text = "";
        BridgeExtKeyBox.Text = "";
        SetBridgeMode("ExternalOpenAi");
        ShowBridgeTestMessage("已切至 Sugoi Translator 原生协议预设（http://127.0.0.1:14366），请确保本机已启动 Sugoi 翻译服务后点「测试翻译」。");
    }

    private void BridgePresetOllama_Click(object sender, RoutedEventArgs e)
    {
        BridgeExtUrlBox.Text = "http://127.0.0.1:11434/v1";
        BridgeExtModelBox.Text = "qwen2.5:1.5b";
        BridgeExtKeyBox.Text = "";
        SetBridgeMode("ExternalOpenAi");
        ShowBridgeTestMessage("已套用 Ollama 默认预设（127.0.0.1:11434/v1）。");
    }

    private void BridgePresetLmStudio_Click(object sender, RoutedEventArgs e)
    {
        BridgeExtUrlBox.Text = "http://127.0.0.1:1234/v1";
        BridgeExtModelBox.Text = "local-model";
        BridgeExtKeyBox.Text = "";
        SetBridgeMode("ExternalOpenAi");
        ShowBridgeTestMessage("已套用 LM Studio 默认预设（127.0.0.1:1234/v1）。");
    }

    private void ApplyBridgeModeVisuals()
    {
        if (BridgeModeFreeBtn is null || BridgePanelFreeFast is null) return;
        var accent = (Style)Application.Current.Resources["AccentButtonStyle"];
        var def = (Style)Application.Current.Resources["DefaultButtonStyle"];

        var mode = _settings.BridgeMode;
        BridgeModeFreeBtn.Style = mode == "FreeFast" ? accent : def;
        BridgeModeLocalBtn.Style = mode == "LocalLlm" ? accent : def;
        BridgeModeExtBtn.Style = mode == "ExternalOpenAi" ? accent : def;

        BridgePanelFreeFast.Visibility = mode == "FreeFast" ? Visibility.Visible : Visibility.Collapsed;
        BridgePanelLocalLlm.Visibility = mode == "LocalLlm" ? Visibility.Visible : Visibility.Collapsed;
        BridgePanelExternal.Visibility = mode == "ExternalOpenAi" ? Visibility.Visible : Visibility.Collapsed;
        UpdateBridgeStatusUi(_bridge.GetStats());
    }

    private void BridgeModeFree_Click(object sender, RoutedEventArgs e) => SetBridgeMode("FreeFast");
    private void BridgeModeLocal_Click(object sender, RoutedEventArgs e) => SetBridgeMode("LocalLlm");
    private void BridgeModeExt_Click(object sender, RoutedEventArgs e) => SetBridgeMode("ExternalOpenAi");

    private void SetBridgeMode(string mode)
    {
        _settings.BridgeMode = mode;
        SaveSettings();
        ConfigureBridgeFromSettings();
        ApplyBridgeModeVisuals();
        RenderLocalModelsList();
    }

    private void BridgeIntervalBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isInitializing || double.IsNaN(sender.Value)) return;
        _settings.BridgeMinIntervalMs = Math.Clamp((int)Math.Round(sender.Value), 50, 2000);
        SaveSettings();
        ConfigureBridgeFromSettings();
    }

    private void BridgeSettingsInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (_isInitializing) return;
        if (BridgeHfMirrorBox is not null) _settings.HfMirrorPrefix = BridgeHfMirrorBox.Text?.Trim() ?? "";
        if (BridgeExtUrlBox is not null) _settings.ExternalApiBaseUrl = BridgeExtUrlBox.Text?.Trim() ?? "";
        if (BridgeExtModelBox is not null) _settings.ExternalApiModel = BridgeExtModelBox.Text?.Trim() ?? "";
        if (BridgeExtKeyBox is not null) _settings.ExternalApiKey = BridgeExtKeyBox.Text?.Trim() ?? "";
        SaveSettings();
        ConfigureBridgeFromSettings();
    }

    private void BridgeLifecycleToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_isInitializing) return;
        if (BridgeAutoStartToggle is not null) _settings.BridgeAutoStart = BridgeAutoStartToggle.IsOn;
        if (BridgeAutoLaunchModelToggle is not null) _settings.AutoStartLocalModelOnLaunch = BridgeAutoLaunchModelToggle.IsOn;
        SaveSettings();
    }

    private void BridgeClearMemCache_Click(object sender, RoutedEventArgs e)
    {
        _bridge.ClearMemoryCache();
        ShowBridgeTestMessage("已清空网关内存译文缓存。");
    }

    private void ShowBridgeTestMessage(string msg)
    {
        if (BridgeTestResultText is null) return;
        BridgeTestResultText.Text = msg;
        BridgeTestResultText.Visibility = Visibility.Visible;
    }

    private async Task<bool> EnsureBridgeStartedAsync(bool startLocalModelIfConfigured)
    {
        ConfigureBridgeFromSettings();
        try
        {
            if (startLocalModelIfConfigured && _settings.BridgeMode == "LocalLlm")
            {
                var spec = LocalAiModelService.GetSpec(_settings.SelectedLocalModelId);
                if (!LocalAiModelService.IsRuntimeInstalled(_cacheDir) || !LocalAiModelService.IsModelInstalled(_cacheDir, spec))
                {
                    ShowBridgeTestMessage($"所选本地模型「{spec.DisplayName}」尚未部署，请先点击下方「一键部署」。");
                    return false;
                }
                if (!_localAi.IsServerRunning || !string.Equals(_localAi.RunningModelId, spec.Id, StringComparison.OrdinalIgnoreCase))
                {
                    ShowBridgeTestMessage($"正在后台加载本地模型「{spec.DisplayName}」（首次加载约需 3～10 秒）...");
                    await _localAi.StartServerAsync(_cacheDir, spec, _settings.LocalLlmPort);
                }
            }
            if (!_bridge.IsRunning)
            {
                _bridge.Start();
            }
            UpdateBridgeStatusUi(_bridge.GetStats());
            RenderLocalModelsList();
            return true;
        }
        catch (Exception ex)
        {
            ShowBridgeTestMessage($"启动本地翻译服务失败：{ex.Message}");
            AppendLog($"启动本地翻译服务失败: {ex.Message}");
            return false;
        }
    }

    private async void BridgeToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_bridge.IsRunning)
        {
            _bridge.Stop();
            _localAi.StopServer();
            ShowBridgeTestMessage("已停止本地翻译网关与本地模型进程（显存与内存已释放）。");
            RenderLocalModelsList();
        }
        else
        {
            var ok = await EnsureBridgeStartedAsync(startLocalModelIfConfigured: true);
            if (ok) ShowBridgeTestMessage($"本地翻译网关已就绪：{_bridge.EndpointUrl}");
        }
    }

    private async void BridgeTest_Click(object sender, RoutedEventArgs e)
    {
        var ok = await EnsureBridgeStartedAsync(startLocalModelIfConfigured: true);
        if (!ok) return;

        ShowBridgeTestMessage("正在测试翻译「おはようございます、今日もいい天気ですね。」...");
        try
        {
            var sw = Stopwatch.StartNew();
            var translated = await _bridge.TranslateAsync("おはようございます、今日もいい天気ですね。", "ja", "zh-CN");
            sw.Stop();
            ShowBridgeTestMessage($"测试成功（耗时 {sw.ElapsedMilliseconds} ms）：「{translated}」");
        }
        catch (Exception ex)
        {
            ShowBridgeTestMessage($"测试翻译失败：{ex.Message}");
        }
    }

    private async void BridgeApplyToGame_Click(object sender, RoutedEventArgs e)
    {
        SelectComboValue(EndpointBox, "UniLexBridge (内置高速网关)");
        CfgCustomUrlBox.Text = $"http://127.0.0.1:{_settings.BridgePort}/translate";
        await EnsureBridgeStartedAsync(startLocalModelIfConfigured: true);

        if (_lastGameInfo is not null)
        {
            await SaveToCurrentGameIniAsync();
            ShowBridgeTestMessage($"已将「UniLexBridge」写入当前游戏 Config.ini（已自动开启低延迟），切回游戏按 ALT+R 立即生效！");
        }
        else
        {
            ShowBridgeTestMessage("已将工作台默认翻译引擎设为「UniLexBridge (内置高速网关)」，去工作台选择游戏部署或保存即可。");
        }
    }

    private void OpenLocalAiDir_Click(object sender, RoutedEventArgs e)
    {
        var dir = LocalAiModelService.GetAiRoot(_cacheDir);
        try { Directory.CreateDirectory(dir); } catch { }
        OpenInExplorer(dir);
    }

    private async void RemoveLocalRuntime_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new ContentDialog
        {
            Title = "确认移除 llama.cpp 推理引擎？",
            Content = "将停止正在运行的本地模型进程并删除 local_ai\\runtime（已下载的模型 GGUF 文件会保留）。",
            PrimaryButtonText = "确认移除",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.Content.XamlRoot
        };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            _localAi.RemoveRuntime(_cacheDir);
            ShowBridgeTestMessage("已移除 llama.cpp 推理引擎。");
            RenderLocalModelsList();
        }
        catch (Exception ex)
        {
            ShowBridgeTestMessage($"移除失败：{ex.Message}");
        }
    }

    private void RenderLocalModelsList()
    {
        if (LocalModelsListPanel is null || LocalRuntimeStatusText is null) return;
        bool rtOk = LocalAiModelService.IsRuntimeInstalled(_cacheDir);
        LocalRuntimeStatusText.Text = rtOk
            ? $"推理引擎：llama-server (Vulkan) 已就绪 · 目录：{LocalAiModelService.GetAiRoot(_cacheDir)}"
            : "推理引擎：未部署（点击下方任意模型「一键部署」时会自动下载并解压）";
        if (RemoveRuntimeBtn is not null) RemoveRuntimeBtn.IsEnabled = rtOk;

        LocalModelsListPanel.Children.Clear();
        foreach (var spec in LocalAiModelService.Catalog)
        {
            bool installed = LocalAiModelService.IsModelInstalled(_cacheDir, spec);
            bool isSelected = string.Equals(_settings.SelectedLocalModelId, spec.Id, StringComparison.OrdinalIgnoreCase);
            bool isRunning = _localAi.IsServerRunning && string.Equals(_localAi.RunningModelId, spec.Id, StringComparison.OrdinalIgnoreCase);

            var card = new Border
            {
                Background = (Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
                BorderBrush = isSelected
                    ? new SolidColorBrush(Color.FromArgb(160, 59, 130, 246))
                    : (Brush)Application.Current.Resources["CardStrokeColorDefaultBrush"],
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 13, 16, 13)
            };

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var left = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            titleRow.Children.Add(new TextBlock
            {
                Text = spec.DisplayName,
                FontSize = 14,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            titleRow.Children.Add(MakePill(spec.SizeLabel, Color.FromArgb(30, 59, 130, 246), Color.FromArgb(255, 96, 165, 250)));
            if (isRunning)
                titleRow.Children.Add(MakePill("运行中", Color.FromArgb(36, 16, 185, 129), Color.FromArgb(255, 52, 211, 153)));
            else if (installed)
                titleRow.Children.Add(MakePill("已部署", Color.FromArgb(30, 6, 182, 212), Color.FromArgb(255, 34, 211, 238)));
            else
                titleRow.Children.Add(MakePill("未部署", Color.FromArgb(28, 148, 163, 184), Color.FromArgb(255, 148, 163, 184)));

            if (isSelected)
                titleRow.Children.Add(MakePill("当前默认", Color.FromArgb(36, 139, 92, 246), Color.FromArgb(255, 167, 139, 250)));

            left.Children.Add(titleRow);
            left.Children.Add(new TextBlock
            {
                Text = $"{spec.Tagline} · 占用 {spec.RamVramLabel}",
                FontSize = 12,
                Opacity = 0.68,
                TextWrapping = TextWrapping.Wrap
            });

            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var specCap = spec;

            if (!installed)
            {
                var deployBtn = new Button
                {
                    Content = "一键部署",
                    Style = (Style)Application.Current.Resources["AccentButtonStyle"],
                    Padding = new Thickness(12, 5, 12, 5)
                };
                deployBtn.Click += async (_, _) => await DeployLocalModelAsync(specCap);
                actions.Children.Add(deployBtn);
            }
            else
            {
                if (!isSelected)
                {
                    var useBtn = new Button { Content = "设为当前", Padding = new Thickness(10, 5, 10, 5) };
                    useBtn.Click += (_, _) =>
                    {
                        _settings.SelectedLocalModelId = specCap.Id;
                        _settings.BridgeMode = "LocalLlm";
                        SaveSettings();
                        ConfigureBridgeFromSettings();
                        RenderLocalModelsList();
                        UpdateBridgeStatusUi(_bridge.GetStats());
                    };
                    actions.Children.Add(useBtn);
                }

                var startStopBtn = new Button
                {
                    Content = isRunning ? "停止" : "启动",
                    Padding = new Thickness(10, 5, 10, 5)
                };
                startStopBtn.Click += async (_, _) =>
                {
                    if (isRunning)
                    {
                        _localAi.StopServer();
                        ShowBridgeTestMessage($"已停止本地模型「{specCap.DisplayName}」并释放显存。");
                        RenderLocalModelsList();
                    }
                    else
                    {
                        _settings.SelectedLocalModelId = specCap.Id;
                        _settings.BridgeMode = "LocalLlm";
                        SaveSettings();
                        await EnsureBridgeStartedAsync(startLocalModelIfConfigured: true);
                    }
                };
                actions.Children.Add(startStopBtn);

                var removeBtn = new Button { Content = "移除", Padding = new Thickness(10, 5, 10, 5) };
                removeBtn.Click += async (_, _) =>
                {
                    var dlg = new ContentDialog
                    {
                        Title = $"确认移除模型 {specCap.DisplayName}？",
                        Content = $"将删除本地模型文件 {specCap.FileName}（释放约 {specCap.SizeLabel} 空间），不影响其他模型与游戏译文。",
                        PrimaryButtonText = "确认移除",
                        CloseButtonText = "取消",
                        DefaultButton = ContentDialogButton.Close,
                        XamlRoot = this.Content.XamlRoot
                    };
                    if (await dlg.ShowAsync() != ContentDialogResult.Primary) return;
                    _localAi.RemoveModel(_cacheDir, specCap);
                    ShowBridgeTestMessage($"已移除本地模型「{specCap.DisplayName}」。");
                    RenderLocalModelsList();
                };
                actions.Children.Add(removeBtn);
            }

            Grid.SetColumn(actions, 1);
            grid.Children.Add(left);
            grid.Children.Add(actions);
            card.Child = grid;
            LocalModelsListPanel.Children.Add(card);
        }
    }

    private async Task DeployLocalModelAsync(LocalModelSpec spec)
    {
        if (_isBusy) return;
        _modelOpCts = new CancellationTokenSource();
        SetBusy(true, $"准备一键部署本地模型 {spec.DisplayName}...");
        try
        {
            await _localAi.DeployModelAsync(
                _cacheDir,
                spec,
                _settings.MirrorPrefix,
                _settings.HfMirrorPrefix,
                (stage, dl, total) =>
                {
                    OnNativeProgressChanged(stage, (ulong)Math.Max(0, dl), (ulong)Math.Max(0, total), 0);
                },
                _modelOpCts.Token
            );

            _settings.SelectedLocalModelId = spec.Id;
            _settings.BridgeMode = "LocalLlm";
            SaveSettings();
            ConfigureBridgeFromSettings();
            ShowBridgeTestMessage($"模型「{spec.DisplayName}」部署完成！点击「启动网关」或「测试翻译」即可体验离线秒翻。");
            AppendLog($"本地模型部署完成: {spec.DisplayName}");
        }
        catch (OperationCanceledException)
        {
            ShowBridgeTestMessage($"已取消部署模型「{spec.DisplayName}」。");
        }
        catch (Exception ex)
        {
            ShowBridgeTestMessage($"部署模型失败：{ex.Message}");
            AppendLog($"部署模型失败: {ex.Message}");
        }
        finally
        {
            _modelOpCts?.Dispose();
            _modelOpCts = null;
            SetBusy(false);
            RenderLocalModelsList();
            ApplyBridgeModeVisuals();
        }
    }

    private void OpenGameDir_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGameInfo is not null) OpenInExplorer(_lastGameInfo.GameDir);
    }

    private void OpenConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGameInfo is null) return;
        var cfg = !string.IsNullOrEmpty(_lastGameInfo.ConfigPath)
            ? _lastGameInfo.ConfigPath
            : Path.Combine(_lastGameInfo.GameDir, "BepInEx", "config", "AutoTranslatorConfig.ini");
        if (File.Exists(cfg)) OpenInExplorer(cfg);
    }

    private void OpenTransDir_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGameInfo?.TranslationDir is not null && Directory.Exists(_lastGameInfo.TranslationDir))
        {
            OpenInExplorer(_lastGameInfo.TranslationDir);
        }
    }

    private sealed record StoragePointer(string? DataRoot = null, string? DataDir = null, string? CacheDir = null);

    private static (string? DataDir, string? CacheDir) ReadCustomStorageDirs(string pointerPath)
    {
        try
        {
            if (!File.Exists(pointerPath)) return (null, null);
            var obj = JsonSerializer.Deserialize<StoragePointer>(File.ReadAllText(pointerPath));
            if (obj is null) return (null, null);

            string? d = string.IsNullOrWhiteSpace(obj.DataDir) ? null : obj.DataDir.Trim();
            string? c = string.IsNullOrWhiteSpace(obj.CacheDir) ? null : obj.CacheDir.Trim();

            // 向后兼容旧版单一 DataRoot 字段
            if (d is null && c is null && !string.IsNullOrWhiteSpace(obj.DataRoot))
            {
                var root = obj.DataRoot.Trim().TrimEnd('\\', '/');
                if (string.Equals(Path.GetFileName(root), "data", StringComparison.OrdinalIgnoreCase))
                {
                    var parent = Directory.GetParent(root)?.FullName ?? root;
                    d = root;
                    c = Path.Combine(parent, "cache");
                }
                else
                {
                    d = Path.Combine(root, "data");
                    c = Path.Combine(root, "cache");
                }
            }
            return (d, c);
        }
        catch { return (null, null); }
    }

    private void SaveCustomStorageDirs(string? customDataDir, string? customCacheDir)
    {
        try
        {
            var dir = Path.GetDirectoryName(_storagePointerPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            if (string.IsNullOrWhiteSpace(customDataDir) && string.IsNullOrWhiteSpace(customCacheDir))
            {
                if (File.Exists(_storagePointerPath)) File.Delete(_storagePointerPath);
            }
            else
            {
                var ptr = new StoragePointer(
                    DataRoot: null,
                    DataDir: string.IsNullOrWhiteSpace(customDataDir) ? null : customDataDir.Trim(),
                    CacheDir: string.IsNullOrWhiteSpace(customCacheDir) ? null : customCacheDir.Trim()
                );
                var json = JsonSerializer.Serialize(ptr, new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(_storagePointerPath, json, Encoding.UTF8);
            }
        }
        catch { }
    }

    private string ComputeDefaultDataDir() => _isPortableMode
        ? Path.Combine(_installRoot, "data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "UniLex");

    private string ComputeDefaultCacheDir() => _isPortableMode
        ? Path.Combine(_installRoot, "cache")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UniLex", "Cache");

    private void ResolveActiveStoragePaths()
    {
        _dataDir = string.IsNullOrWhiteSpace(_customDataDir) ? ComputeDefaultDataDir() : _customDataDir.Trim().TrimEnd('\\', '/');
        _cacheDir = string.IsNullOrWhiteSpace(_customCacheDir) ? ComputeDefaultCacheDir() : _customCacheDir.Trim().TrimEnd('\\', '/');
    }

    private void UpdateStorageModeUi()
    {
        bool hasCustomData = !string.IsNullOrWhiteSpace(_customDataDir);
        bool hasCustomCache = !string.IsNullOrWhiteSpace(_customCacheDir);

        if (StorageModeBadgeText is not null)
            StorageModeBadgeText.Text = (hasCustomData || hasCustomCache) ? "自定义存储目录" : (_isPortableMode ? "绿色便携模式" : "标准安装模式");

        if (ResetDataDirBtn is not null)
            ResetDataDirBtn.Visibility = hasCustomData ? Visibility.Visible : Visibility.Collapsed;
        if (ResetCacheDirBtn is not null)
            ResetCacheDirBtn.Visibility = hasCustomCache ? Visibility.Visible : Visibility.Collapsed;

        if (DataDirDisplayText is not null)
        {
            DataDirDisplayText.Text = hasCustomData
                ? $"自定义：{_dataDir}"
                : $"默认：{(_isPortableMode ? "便携" : "标准")} · {_dataDir}";
        }

        if (CacheDirDisplayText is not null)
        {
            CacheDirDisplayText.Text = hasCustomCache
                ? $"自定义：{_cacheDir}"
                : $"默认：{(_isPortableMode ? "便携" : "标准")} · {_cacheDir}";
        }

        if (CacheStorageModeText is not null)
        {
            CacheStorageModeText.Text = $"配置目录：{_dataDir}  |  缓存目录：{_cacheDir}";
        }
    }

    private static int CopyDataFiles(string srcDataDir, string dstDataDir, bool overwriteExisting, bool deleteSourceAfterCopy)
    {
        int count = 0;
        if (string.Equals(srcDataDir, dstDataDir, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(srcDataDir)) return 0;
        Directory.CreateDirectory(dstDataDir);
        foreach (var file in new[] { "settings.json", "games.json" })
        {
            var src = Path.Combine(srcDataDir, file);
            var dst = Path.Combine(dstDataDir, file);
            if (!File.Exists(src)) continue;
            if (overwriteExisting || !File.Exists(dst))
            {
                File.Copy(src, dst, overwrite: true);
                count++;
            }
            if (deleteSourceAfterCopy)
            {
                try { File.Delete(src); } catch { }
            }
        }
        return count;
    }

    private static int CopyCacheFiles(string srcCacheDir, string dstCacheDir, bool overwriteExisting, bool deleteSourceAfterCopy)
    {
        int count = 0;
        var srcPkgs = Path.Combine(srcCacheDir, "packages");
        var dstPkgs = Path.Combine(dstCacheDir, "packages");
        if (string.Equals(srcPkgs, dstPkgs, StringComparison.OrdinalIgnoreCase) || !Directory.Exists(srcPkgs)) return 0;
        Directory.CreateDirectory(dstPkgs);
        foreach (var src in Directory.EnumerateFiles(srcPkgs))
        {
            var dst = Path.Combine(dstPkgs, Path.GetFileName(src));
            if (overwriteExisting || !File.Exists(dst))
            {
                File.Copy(src, dst, overwrite: true);
                count++;
            }
            if (deleteSourceAfterCopy)
            {
                try { File.Delete(src); } catch { }
            }
        }
        return count;
    }

    private async Task SwitchSingleStorageDirAsync(bool isCache, string? newDirRaw)
    {
        var label = isCache ? "插件缓存目录" : "配置与游戏库目录";
        var currentDir = isCache ? _cacheDir : _dataDir;
        var targetDir = string.IsNullOrWhiteSpace(newDirRaw)
            ? (isCache ? ComputeDefaultCacheDir() : ComputeDefaultDataDir())
            : newDirRaw.Trim().TrimEnd('\\', '/');

        if (string.Equals(targetDir, currentDir, StringComparison.OrdinalIgnoreCase))
        {
            AppUpdateStatusText.Text = $"所选{label}与当前目录相同，无需迁移。";
            return;
        }

        bool targetHasData = isCache
            ? Directory.Exists(Path.Combine(targetDir, "packages")) && Directory.EnumerateFiles(Path.Combine(targetDir, "packages")).Any()
            : File.Exists(Path.Combine(targetDir, "settings.json")) || File.Exists(Path.Combine(targetDir, "games.json"));

        var keepTargetCheck = new CheckBox
        {
            Content = "迁入保留：目标目录已有文件时直接保留（仅补齐缺失文件）",
            IsChecked = true
        };
        var keepSourceCheck = new CheckBox
        {
            Content = "保留原目录中的旧文件（仅复制，不删除原目录文件）",
            IsChecked = true
        };

        var panel = new StackPanel { Spacing = 10 };
        panel.Children.Add(new TextBlock
        {
            Text = $"原{label}：{currentDir}\n新{label}：{targetDir}",
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12,
            Opacity = 0.85
        });
        if (targetHasData)
        {
            panel.Children.Add(new TextBlock
            {
                Text = $"检测到目标目录已存在{(isCache ? "插件缓存包" : "UniLex 配置文件")}，默认启用「迁入保留」不会覆盖已有内容。",
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12,
                Foreground = new SolidColorBrush(Color.FromArgb(255, 52, 211, 153))
            });
        }
        panel.Children.Add(keepTargetCheck);
        panel.Children.Add(keepSourceCheck);

        var dialog = new ContentDialog
        {
            Title = string.IsNullOrWhiteSpace(newDirRaw) ? $"恢复默认{label}？" : $"更改{label}并自动迁移？",
            Content = panel,
            PrimaryButtonText = "确认切换并迁移",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = this.Content.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        bool overwriteTarget = keepTargetCheck.IsChecked != true;
        bool deleteSource = keepSourceCheck.IsChecked != true;

        int migrated = isCache
            ? CopyCacheFiles(_cacheDir, targetDir, overwriteTarget, deleteSource)
            : CopyDataFiles(_dataDir, targetDir, overwriteTarget, deleteSource);

        if (isCache)
            _customCacheDir = string.IsNullOrWhiteSpace(newDirRaw) ? null : targetDir;
        else
            _customDataDir = string.IsNullOrWhiteSpace(newDirRaw) ? null : targetDir;

        SaveCustomStorageDirs(_customDataDir, _customCacheDir);
        ResolveActiveStoragePaths();

        if (!isCache)
        {
            _store = new LocalStoreService(_dataDir);
            _isInitializing = true;
            LoadLocalState();
            ApplyThemeFromSettings();
            ApplyConfigScopeVisuals();
            UpdateConfigPageHeader();
            RenderAllIniEntries(IniSearchBox?.Text ?? "");
            UpdateAdvancedSummary();
            _isInitializing = false;
            RenderGamesHistory();
        }

        UpdateStorageModeUi();
        await RefreshCacheInfoAsync();

        var keepHint = targetHasData && !overwriteTarget ? "（已保留目标目录原有文件）" : "";
        AppUpdateStatusText.Text = $"{label}已切换至 {targetDir}，迁移 {migrated} 个文件{keepHint}，已立即生效！";
    }

    private async void ChangeDataDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            await SwitchSingleStorageDirAsync(isCache: false, folder.Path);
        }
        catch (Exception ex) { AppUpdateStatusText.Text = $"更改配置目录失败：{ex.Message}"; }
    }

    private async void ResetDataDir_Click(object sender, RoutedEventArgs e)
    {
        try { await SwitchSingleStorageDirAsync(isCache: false, null); }
        catch (Exception ex) { AppUpdateStatusText.Text = $"恢复默认配置目录失败：{ex.Message}"; }
    }

    private async void ChangeCacheDir_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var picker = new FolderPicker();
            picker.FileTypeFilter.Add("*");
            InitializeWithWindow.Initialize(picker, WindowNative.GetWindowHandle(this));
            var folder = await picker.PickSingleFolderAsync();
            if (folder is null) return;
            await SwitchSingleStorageDirAsync(isCache: true, folder.Path);
        }
        catch (Exception ex) { AppUpdateStatusText.Text = $"更改缓存目录失败：{ex.Message}"; }
    }

    private async void ResetCacheDir_Click(object sender, RoutedEventArgs e)
    {
        try { await SwitchSingleStorageDirAsync(isCache: true, null); }
        catch (Exception ex) { AppUpdateStatusText.Text = $"恢复默认缓存目录失败：{ex.Message}"; }
    }

    private static int MigrateLegacyInstallDataIfNeeded(string sourceRoot, string targetDataDir, string targetCacheDir, bool overwrite = false)
    {
        return CopyDataFiles(Path.Combine(sourceRoot, "data"), targetDataDir, overwrite, false)
             + CopyCacheFiles(Path.Combine(sourceRoot, "cache"), targetCacheDir, overwrite, false);
    }

    private async void ClearTransCache_Click(object sender, RoutedEventArgs e)
    {
        var transDir = _lastGameInfo?.TranslationDir;
        if (string.IsNullOrWhiteSpace(transDir) || !Directory.Exists(transDir)) return;

        var dialog = new ContentDialog
        {
            Title = "确认清空当前游戏的自动译文缓存？",
            Content = $"将清空 {transDir} 下的 _AutoGeneratedTranslations.txt（保留其他手动词典文件）。\n\n清理后回到游戏按 ALT + R 或重启游戏，所有文本将按最新换行/断行与翻译引擎设置重新翻译。",
            PrimaryButtonText = "确认清空",
            CloseButtonText = "取消",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = this.Content.XamlRoot
        };

        if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;

        try
        {
            int cleared = 0;
            foreach (var file in Directory.EnumerateFiles(transDir, "_AutoGeneratedTranslations*.txt", SearchOption.AllDirectories))
            {
                File.WriteAllText(file, string.Empty, Encoding.UTF8);
                cleared++;
            }
            SetUserStatus(
                "success",
                "已清空当前游戏自动译文缓存",
                $"共重置 {cleared} 个自动译文文件",
                "✓ 旧单行/旧引擎译文缓存已清空",
                "→ 切回游戏按 ALT + R 热重载（或重启游戏）即可按最新换行规则重新翻译"
            );
            AppendLog($"已清空译文缓存目录 {transDir}（共重置 {cleared} 个文件）。");
        }
        catch (Exception ex)
        {
            AppendLog($"清空译文缓存失败: {ex.Message}");
        }
    }

    private void OpenAppRoot_Click(object sender, RoutedEventArgs e) => OpenInExplorer(_installRoot);
    private void OpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        try { Directory.CreateDirectory(_dataDir); } catch { }
        OpenInExplorer(_dataDir);
    }
    private void ClearLog_Click(object sender, RoutedEventArgs e) => LogBox.Text = "";

    private static void OpenInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true }); } catch { }
    }

    private static string FormatBytes(ulong bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:F1} KB";
        return $"{bytes / (1024.0 * 1024.0):F2} MB";
    }

    private void SetBusy(bool busy, string? statusLog = null)
    {
        _isBusy = busy;
        WorkProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        TaskProgressBanner.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;

        if (busy)
        {
            TaskStageText.Text = statusLog ?? "正在处理...";
            TaskStatsText.Text = "正在初始化...";
            TaskProgressBar.IsIndeterminate = true;
            TaskProgressBar.Value = 0;
            WorkProgress.IsIndeterminate = true;
            WorkProgress.Value = 0;
            CancelTaskBtn.IsEnabled = true;
        }

        PickFolderBtn.IsEnabled = !busy;
        DetectBtn.IsEnabled = !busy;
        InstallBtn.IsEnabled = !busy;
        SaveConfigOnlyBtn.IsEnabled = !busy;
        if (ConfigSaveBtn is not null) ConfigSaveBtn.IsEnabled = !busy;
        if (ReloadIniBtn is not null) ReloadIniBtn.IsEnabled = !busy;
        CheckPluginUpdateBtn.IsEnabled = !busy;
        UninstallBtn.IsEnabled = !busy;
        CheckAppUpdateBtn.IsEnabled = !busy;
        ClearCacheBtn.IsEnabled = !busy;
        RefreshCacheBtn.IsEnabled = !busy;
        bool canUpdate = !busy && !string.IsNullOrEmpty(_pendingAppUpdate?.DownloadUrl);
        ApplyAppUpdateBtn.IsEnabled = canUpdate;
        ApplyAppUpdateMirrorBtn.IsEnabled = canUpdate;

        if (!string.IsNullOrEmpty(statusLog)) AppendLog(statusLog);
    }

    private void AppendLog(string message)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        var line = $"[{stamp}] {message}";
        LogBox.Text = string.IsNullOrEmpty(LogBox.Text) ? line : $"{LogBox.Text}\n{line}";
    }
}
