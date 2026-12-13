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
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics;
using Windows.Storage;
using Windows.Storage.Pickers;
using Windows.System;
using Windows.UI;
using WinRT.Interop;

namespace UniLex;

internal sealed class UserSettings
{
    public string Theme { get; set; } = "System"; // "System" | "Light" | "Dark"
    public string MirrorPrefix { get; set; } = "";
    public string Endpoint { get; set; } = "GoogleTranslateV2";
    public string FromLang { get; set; } = "ja";
    public string TargetLang { get; set; } = "zh-CN";
    public bool ForceUiResizing { get; set; } = true;
    public uint ForceSplitChars { get; set; } = 28;
    public string LineSpacingScale { get; set; } = "0.85";
    public bool TextGetterCompat { get; set; } = true;
    public string CustomEndpointUrl { get; set; } = "";
}

internal sealed class ManagedGameRecord
{
    public string GameDir { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string ExeName { get; set; } = "";
    public string Backend { get; set; } = "";
    public string Arch { get; set; } = "";
    public string Loader { get; set; } = "";
    public bool HasXUnity { get; set; }
    public string LastUpdated { get; set; } = "";
}

public sealed partial class MainWindow : Window
{
    private const string RepoOwner = "IASUI";
    private const string RepoName = "UniLex";

    private static string CurrentVersion
    {
        get
        {
            var v = typeof(MainWindow).Assembly.GetName().Version;
            return v is null ? "1.4.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    private readonly string _installRoot;
    private readonly string _cacheDir;
    private readonly string _dataDir;
    private readonly string _settingsPath;
    private readonly string _gamesPath;

    private UserSettings _settings = new();
    private List<ManagedGameRecord> _gamesHistory = [];
    private GameInfoDto? _lastGameInfo;
    private AppUpdateDto? _pendingAppUpdate;
    private List<IniEntryDto> _loadedIniEntries = [];
    private readonly Dictionary<string, IniEntryDto> _modifiedExtraIni = new(StringComparer.OrdinalIgnoreCase);
    private bool _isBusy;
    private bool _isInitializing = true;
    private bool _isSyncingConfig;

    public MainWindow()
    {
        this.InitializeComponent();

        // 所有缓存与数据均保存在程序目录内，绝不写入 C 盘 AppData
        _installRoot = ResolveInstallRoot();
        _cacheDir = Path.Combine(_installRoot, "cache");
        _dataDir = Path.Combine(_installRoot, "data");
        _settingsPath = Path.Combine(_dataDir, "settings.json");
        _gamesPath = Path.Combine(_dataDir, "games.json");

        VersionBadge.Text = $"v{CurrentVersion}";
        AboutTitleText.Text = $"UniLex · 译典 v{CurrentVersion}";

        ConfigureWindowChrome();

        LoadLocalState();
        SyncDeployToConfigControls();
        ApplyThemeFromSettings();
        UpdateAdvancedSummary();
        _isInitializing = false;

        RootGrid.ActualThemeChanged += (_, _) => SyncTitleBarColors();
        SyncTitleBarColors();

        // 启动时兜底清理上次自更新临时目录
        CleanupResidualUpdateTemp();

        NativeCore.EnableProgressCallback();
        NativeCore.ProgressChanged += OnNativeProgressChanged;
        this.Closed += (_, _) => NativeCore.ProgressChanged -= OnNativeProgressChanged;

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

    private void CleanupResidualUpdateTemp()
    {
        try
        {
            var residual = Path.Combine(_cacheDir, "_update");
            if (Directory.Exists(residual))
            {
                Directory.Delete(residual, recursive: true);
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

        this.AppWindow.Resize(new SizeInt32(1100, 760));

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
        if (DeployPage is null || ConfigPage is null || CachePage is null || SettingsPage is null) return;
        if (args.SelectedItemContainer?.Tag is not string tag) return;

        DeployPage.Visibility = tag == "deploy" ? Visibility.Visible : Visibility.Collapsed;
        ConfigPage.Visibility = tag == "config" ? Visibility.Visible : Visibility.Collapsed;
        CachePage.Visibility = tag == "cache" ? Visibility.Visible : Visibility.Collapsed;
        SettingsPage.Visibility = tag == "settings" ? Visibility.Visible : Visibility.Collapsed;

        if (tag == "config")
        {
            SyncDeployToConfigControls();
            UpdateConfigPageHeader();
            RenderAllIniEntries(IniSearchBox?.Text ?? "");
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

                    // 若该游戏已有配置文件，自动回填界面参数方便微调
                    if (info.HasConfig)
                    {
                        await LoadExistingGameIniAsync(info.GameDir);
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

    private async Task LoadExistingGameIniAsync(string dir)
    {
        try
        {
            var cfgRes = await Task.Run(() => NativeCore.ReadGameConfig(dir));
            if (cfgRes.Ok && cfgRes.Data is not null)
            {
                var c = cfgRes.Data;
                _isInitializing = true;
                _isSyncingConfig = true;
                _modifiedExtraIni.Clear();
                _loadedIniEntries = c.AllEntries ?? [];

                SelectComboValue(EndpointBox, c.Endpoint);
                SelectComboValue(FromLangBox, c.FromLang);
                SelectComboValue(TargetLangBox, c.TargetLang);
                FontBox.Text = c.FallbackTmpFont;
                ForceWrapToggle.IsOn = c.ForceUiResizing;
                SplitCharsBox.Value = c.ForceSplitChars;
                LineSpacingBox.Text = c.LineSpacingScale;
                TextGetterCompatToggle.IsOn = c.TextGetterCompat;
                CustomUrlBox.Text = c.CustomEndpointUrl;

                // 同步至「XUnity 参数配置」页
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

                _isSyncingConfig = false;
                _isInitializing = false;
                UpdateAdvancedSummary();
                UpdateConfigPageHeader();
                RenderAllIniEntries(IniSearchBox?.Text ?? "");
            }
        }
        catch { }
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
        ConfigFooterStatusText.Text = $"已重新读取配置（共 {_loadedIniEntries.Count} 项键值）。";
    }

    private void UpdateConfigPageHeader()
    {
        if (ConfigPageGameSubtitle is null || AllIniCountText is null) return;
        if (_lastGameInfo is not null && !string.IsNullOrEmpty(_lastGameInfo.ConfigPath))
        {
            var name = Path.GetFileName(_lastGameInfo.GameDir.TrimEnd('\\', '/'));
            ConfigPageGameSubtitle.Text = $"当前游戏：{name}  ·  {_lastGameInfo.ConfigPath}";
            AllIniCountText.Text = _loadedIniEntries.Count > 0
                ? $"已读取当前游戏全部 {_loadedIniEntries.Count} 项底层配置（平时无需展开，支持搜索与逐项中文说明）"
                : "平时无需展开；点「重读 INI」可加载当前游戏全部底层参数";
        }
        else if (_lastGameInfo is not null)
        {
            var name = Path.GetFileName(_lastGameInfo.GameDir.TrimEnd('\\', '/'));
            ConfigPageGameSubtitle.Text = $"当前游戏：{name}（尚未生成 Config.ini，以下设置将在一键部署时写入）";
            AllIniCountText.Text = "该游戏尚未部署汉化，部署后将在此展示全部 100+ 项 Config.ini 键值";
        }
        else
        {
            ConfigPageGameSubtitle.Text = "默认仅展示常用参数，每项均附中文说明；未选择游戏时以下调整将作为默认参数";
            AllIniCountText.Text = "请先在「汉化工作台」选择已部署汉化的游戏，即可按关键字搜索编辑全部 100+ 项键值";
        }
    }

    private void SyncDeployToConfigControls()
    {
        if (_isSyncingConfig || CfgForceWrapToggle is null) return;
        _isSyncingConfig = true;
        try
        {
            CfgForceWrapToggle.IsOn = ForceWrapToggle.IsOn;
            CfgSplitCharsBox.Value = SplitCharsBox.Value;
            CfgLineSpacingBox.Text = LineSpacingBox.Text;
            CfgTextGetterToggle.IsOn = TextGetterCompatToggle.IsOn;
            CfgTmpFontBox.Text = FontBox.Text;
            CfgCustomUrlBox.Text = CustomUrlBox.Text;
        }
        finally
        {
            _isSyncingConfig = false;
        }
    }

    private void CfgMirrorToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingConfig || _isInitializing) return;
        _isSyncingConfig = true;
        try
        {
            ForceWrapToggle.IsOn = CfgForceWrapToggle.IsOn;
            TextGetterCompatToggle.IsOn = CfgTextGetterToggle.IsOn;
        }
        finally
        {
            _isSyncingConfig = false;
        }
        UpdateAdvancedSummary();
    }

    private void CfgSplitCharsBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isSyncingConfig || _isInitializing) return;
        _isSyncingConfig = true;
        try { SplitCharsBox.Value = CfgSplitCharsBox.Value; }
        finally { _isSyncingConfig = false; }
        UpdateAdvancedSummary();
    }

    private void CfgLineSpacingBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingConfig || _isInitializing) return;
        _isSyncingConfig = true;
        try { LineSpacingBox.Text = CfgLineSpacingBox.Text; }
        finally { _isSyncingConfig = false; }
        UpdateAdvancedSummary();
    }

    private void CfgTmpFontBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingConfig || _isInitializing) return;
        _isSyncingConfig = true;
        try { FontBox.Text = CfgTmpFontBox.Text; }
        finally { _isSyncingConfig = false; }
    }

    private void CfgCustomUrlBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingConfig || _isInitializing) return;
        _isSyncingConfig = true;
        try { CustomUrlBox.Text = CfgCustomUrlBox.Text; }
        finally { _isSyncingConfig = false; }
    }

    private void IniSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RenderAllIniEntries(IniSearchBox.Text ?? "");
    }

    private void RenderAllIniEntries(string filter)
    {
        if (AllIniEntriesPanel is null || IniFilterHintText is null) return;
        AllIniEntriesPanel.Children.Clear();

        if (_loadedIniEntries.Count == 0)
        {
            IniFilterHintText.Text = "请先在「汉化工作台」选择已部署汉化的游戏（或点击右上角「重读 INI」），系统将解析并列出全部键值。";
            return;
        }

        var q = filter.Trim();
        var matched = new List<(IniEntryDto Entry, string Desc)>();
        foreach (var entry in _loadedIniEntries)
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
        IniFilterHintText.Text = string.IsNullOrEmpty(q)
            ? $"共 {_loadedIniEntries.Count} 项配置（可直接输入关键词快速定位；任何修改将随「保存配置到游戏」无损写入）。"
            : $"匹配到 {matched.Count} / {_loadedIniEntries.Count} 项配置" + (matched.Count > maxVisible ? $"（仅展示前 {maxVisible} 项）" : "");

        foreach (var (entry, desc) in matched.Take(maxVisible))
        {
            var compositeKey = $"{entry.Section}|{entry.Key}";
            var currentVal = _modifiedExtraIni.TryGetValue(compositeKey, out var edited) ? edited.Value : entry.Value;

            var rowBorder = new Border
            {
                Background = (Brush)Application.Current.Resources["SubtleFillColorSecondaryBrush"],
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 9, 12, 9)
            };

            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });

            var left = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            head.Children.Add(MakePill(entry.Section, Color.FromArgb(32, 59, 130, 246), Color.FromArgb(255, 96, 165, 250)));
            head.Children.Add(new TextBlock
            {
                Text = entry.Key,
                FontSize = 12,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            });
            left.Children.Add(head);
            left.Children.Add(new TextBlock
            {
                Text = desc,
                FontSize = 11,
                Opacity = 0.68,
                TextWrapping = TextWrapping.Wrap
            });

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
                sw.Toggled += (_, _) =>
                {
                    _modifiedExtraIni[$"{secCap}|{keyCap}"] = new IniEntryDto(secCap, keyCap, sw.IsOn ? "True" : "False");
                    ConfigFooterStatusText.Text = $"已修改 [{secCap}] {keyCap}，点击右侧「保存配置到游戏」生效。";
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
                tb.TextChanged += (_, _) =>
                {
                    _modifiedExtraIni[$"{secCap}|{keyCap}"] = new IniEntryDto(secCap, keyCap, tb.Text ?? "");
                    ConfigFooterStatusText.Text = $"已修改 [{secCap}] {keyCap}，点击右侧「保存配置到游戏」生效。";
                };
                editor = tb;
            }

            Grid.SetColumn(editor, 1);
            grid.Children.Add(left);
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
    }

    // ==================== 排版预设与摘要 ====================
    private void PresetSmartDefault_Click(object sender, RoutedEventArgs e)
    {
        _isSyncingConfig = true;
        ForceWrapToggle.IsOn = true;
        SplitCharsBox.Value = 28;
        LineSpacingBox.Text = "0.85";
        TextGetterCompatToggle.IsOn = true;
        CfgBatchingToggle.IsOn = true;
        CfgIgnoreWhitespaceToggle.IsOn = true;
        CfgMaxCharsBox.Value = 400;
        CfgMinDialogueBox.Value = 20;
        CfgReloadOnChangeToggle.IsOn = true;
        CfgImguiToggle.IsOn = true;
        _isSyncingConfig = false;
        SyncDeployToConfigControls();
        UpdateAdvancedSummary();
        ConfigFooterStatusText.Text = "已套用「省心默认」预设，点击「保存配置到游戏」即可生效。";
    }

    private void PresetVisualNovel_Click(object sender, RoutedEventArgs e)
    {
        _isSyncingConfig = true;
        ForceWrapToggle.IsOn = true;
        SplitCharsBox.Value = 26;
        LineSpacingBox.Text = "0.82";
        TextGetterCompatToggle.IsOn = true;
        CfgBatchingToggle.IsOn = true;
        CfgIgnoreWhitespaceToggle.IsOn = true;
        CfgMaxCharsBox.Value = 500;
        CfgMinDialogueBox.Value = 15;
        CfgReloadOnChangeToggle.IsOn = true;
        CfgImguiToggle.IsOn = true;
        SelectComboValue(FromLangBox, "ja");
        _isSyncingConfig = false;
        SyncDeployToConfigControls();
        UpdateAdvancedSummary();
        ConfigFooterStatusText.Text = "已套用「Galgame / 视觉小说」预设（长句上限 500、26字断行），点击「保存配置到游戏」生效。";
    }

    private void PresetAction3D_Click(object sender, RoutedEventArgs e)
    {
        _isSyncingConfig = true;
        ForceWrapToggle.IsOn = true;
        SplitCharsBox.Value = 0;
        LineSpacingBox.Text = "";
        TextGetterCompatToggle.IsOn = false;
        CfgBatchingToggle.IsOn = true;
        CfgIgnoreWhitespaceToggle.IsOn = true;
        CfgMaxCharsBox.Value = 300;
        CfgMinDialogueBox.Value = 20;
        CfgReloadOnChangeToggle.IsOn = true;
        CfgImguiToggle.IsOn = false;
        _isSyncingConfig = false;
        SyncDeployToConfigControls();
        UpdateAdvancedSummary();
        ConfigFooterStatusText.Text = "已套用「3D / RPG 通用」预设，点击「保存配置到游戏」生效。";
    }

    private void AdvancedSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_isSyncingConfig || _isInitializing) return;
        SyncDeployToConfigControls();
        UpdateAdvancedSummary();
    }

    private void SplitCharsBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_isSyncingConfig || _isInitializing) return;
        SyncDeployToConfigControls();
        UpdateAdvancedSummary();
    }

    private void LineSpacingBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_isSyncingConfig || _isInitializing) return;
        SyncDeployToConfigControls();
        UpdateAdvancedSummary();
    }

    private void UpdateAdvancedSummary()
    {
        if (AdvancedSummaryText is null || ForceWrapToggle is null || SplitCharsBox is null || LineSpacingBox is null || TextGetterCompatToggle is null) return;
        uint split = GetSplitCharsValue();
        var wrapPart = ForceWrapToggle.IsOn ? "自动换行" : "不强制换行";
        var splitPart = split > 0 ? $"{split}字断行" : "不断行";
        var linePart = string.IsNullOrWhiteSpace(LineSpacingBox.Text) ? "原行距" : $"行距 {LineSpacingBox.Text.Trim()}";
        var compatPart = TextGetterCompatToggle.IsOn ? "增强捕获" : "标准捕获";
        AdvancedSummaryText.Text = $"{wrapPart} · {splitPart} · {linePart} · {compatPart}";
    }

    private uint GetSplitCharsValue()
    {
        return double.IsNaN(SplitCharsBox.Value) ? 0u : (uint)Math.Max(0, Math.Round(SplitCharsBox.Value));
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

        return new InstallRequest(
            GameDir: dir,
            Endpoint: EndpointBox.SelectedItem?.ToString() ?? "GoogleTranslateV2",
            FromLang: FromLangBox.SelectedItem?.ToString() ?? "ja",
            TargetLang: TargetLangBox.SelectedItem?.ToString() ?? "zh-CN",
            MirrorPrefix: MirrorBox.Text?.Trim() ?? string.Empty,
            FallbackTmpFont: FontBox.Text?.Trim() ?? string.Empty,
            ForceReinstallBepInEx: ForceReinstallCheck.IsChecked == true,
            CacheDir: _cacheDir,
            LoaderMode: loaderMode,
            ForceUiResizing: ForceWrapToggle.IsOn,
            ForceSplitChars: GetSplitCharsValue(),
            LineSpacingScale: LineSpacingBox.Text?.Trim() ?? string.Empty,
            TextGetterCompat: TextGetterCompatToggle.IsOn,
            CustomEndpointUrl: CustomUrlBox.Text?.Trim() ?? string.Empty,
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
            ExtraIniEntries: _modifiedExtraIni.Count > 0 ? _modifiedExtraIni.Values.ToList() : null
        );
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

        SaveCurrentPreferences();
        var req = BuildInstallRequest(dir);

        SetBusy(true, "正在检查本地缓存并部署汉化框架与配置...");
        try
        {
            var res = await Task.Run(() => NativeCore.InstallAndConfigure(req));
            AppendLog(res.Ok ? (res.Data ?? "部署完成。") : $"部署失败: {res.Error}");
        }
        catch (Exception ex)
        {
            AppendLog($"部署过程异常: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
            await RunDetectAsync(dir);
            await RefreshCacheInfoAsync();
        }
    }

    private async void SaveConfigOnly_Click(object sender, RoutedEventArgs e)
    {
        var dir = GameDirBox.Text.Trim();
        if (string.IsNullOrEmpty(dir))
        {
            AppendLog("请先选择或拖入 Unity 游戏根目录。");
            return;
        }

        SaveCurrentPreferences();
        var req = BuildInstallRequest(dir);

        try
        {
            var res = await Task.Run(() => NativeCore.SaveConfigOnly(req));
            if (res.Ok)
            {
                _modifiedExtraIni.Clear();
                DetectBar.IsOpen = true;
                DetectBar.Severity = InfoBarSeverity.Success;
                DetectBar.Title = "配置已保存";
                DetectBar.Message = "已直接写入游戏 Config.ini，如游戏运行中按 ALT + R 即可热重载生效！";
                ConfigFooterStatusText.Text = $"[{DateTime.Now:HH:mm:ss}] 已无损保存至游戏 Config.ini，游戏内按 ALT + R 立即生效！";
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
                    ? @"本地缓存池 (.\cache): 暂无缓存（首次部署自动保存）"
                    : $@"本地缓存池 (.\cache): 已缓存 {info.FileCount} 个包 · {sizeText}";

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
            LastUpdated = DateTime.Now.ToString("yyyy-MM-dd HH:mm")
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

            var loadBtn = new Button { Content = "载入", Padding = new Thickness(10, 4, 10, 4) };
            loadBtn.Click += async (_, _) =>
            {
                MainNav.SelectedItem = NavDeployItem;
                GameDirBox.Text = item.GameDir;
                await RunDetectAsync(item.GameDir);
            };

            var openBtn = new Button { Content = "目录", Padding = new Thickness(10, 4, 10, 4) };
            openBtn.Click += (_, _) => OpenInExplorer(item.GameDir);

            var delBtn = new Button { Content = "移除", Padding = new Thickness(10, 4, 10, 4) };
            delBtn.Click += (_, _) =>
            {
                _gamesHistory.RemoveAll(g => string.Equals(g.GameDir, item.GameDir, StringComparison.OrdinalIgnoreCase));
                SaveGamesHistory();
                RenderGamesHistory();
            };

            actions.Children.Add(loadBtn);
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
        try
        {
            if (File.Exists(_settingsPath))
            {
                var loaded = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(_settingsPath));
                if (loaded is not null) _settings = loaded;
            }
        }
        catch { }

        try
        {
            if (File.Exists(_gamesPath))
            {
                var loaded = JsonSerializer.Deserialize<List<ManagedGameRecord>>(File.ReadAllText(_gamesPath));
                if (loaded is not null) _gamesHistory = loaded;
            }
        }
        catch { }

        MirrorBox.Text = _settings.MirrorPrefix;
        SelectComboValue(EndpointBox, _settings.Endpoint);
        SelectComboValue(FromLangBox, _settings.FromLang);
        SelectComboValue(TargetLangBox, _settings.TargetLang);
        ForceWrapToggle.IsOn = _settings.ForceUiResizing;
        SplitCharsBox.Value = _settings.ForceSplitChars;
        LineSpacingBox.Text = _settings.LineSpacingScale;
        TextGetterCompatToggle.IsOn = _settings.TextGetterCompat;
        CustomUrlBox.Text = _settings.CustomEndpointUrl;

        ThemeBox.SelectedIndex = _settings.Theme switch
        {
            "Light" => 1,
            "Dark" => 2,
            _ => 0
        };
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
    }

    private void SaveCurrentPreferences()
    {
        _settings.MirrorPrefix = MirrorBox.Text?.Trim() ?? "";
        _settings.Endpoint = EndpointBox.SelectedItem?.ToString() ?? "GoogleTranslateV2";
        _settings.FromLang = FromLangBox.SelectedItem?.ToString() ?? "ja";
        _settings.TargetLang = TargetLangBox.SelectedItem?.ToString() ?? "zh-CN";
        _settings.ForceUiResizing = ForceWrapToggle.IsOn;
        _settings.ForceSplitChars = GetSplitCharsValue();
        _settings.LineSpacingScale = LineSpacingBox.Text?.Trim() ?? "0.85";
        _settings.TextGetterCompat = TextGetterCompatToggle.IsOn;
        _settings.CustomEndpointUrl = CustomUrlBox.Text?.Trim() ?? "";
        SaveSettings();
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(_dataDir);
            File.WriteAllText(_settingsPath, JsonSerializer.Serialize(_settings, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private void SaveGamesHistory()
    {
        try
        {
            Directory.CreateDirectory(_dataDir);
            File.WriteAllText(_gamesPath, JsonSerializer.Serialize(_gamesHistory, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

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
        if (!silentIfLatest)
        {
            AppUpdateStatusText.Text = $"正在检查 {RepoOwner}/{RepoName} 最新版本...";
            SetBusy(true, $"正在检查 {RepoOwner}/{RepoName} 最新版本...");
        }

        try
        {
            var res = await Task.Run(() => NativeCore.CheckAppUpdate(RepoOwner, RepoName, CurrentVersion));
            if (res.Ok && res.Data is not null)
            {
                var info = res.Data;
                if (info.HasUpdate)
                {
                    _pendingAppUpdate = info;
                    AppUpdateBar.Title = $"发现 UniLex 新版本 {info.LatestVersion}";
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
                    AppUpdateStatusText.Text = $"发现新版本 {info.LatestVersion}（当前 v{CurrentVersion}），请点击顶部横幅立即更新。";
                    AppendLog($"检测到 UniLex 新版本: {info.LatestVersion} (当前 v{CurrentVersion})");
                }
                else if (!silentIfLatest)
                {
                    _pendingAppUpdate = null;
                    AppUpdateBar.Title = "当前已是最新版本";
                    AppUpdateBar.Message = $"UniLex v{CurrentVersion} 已是最新正式版（远端最新：{info.LatestVersion}）。";
                    AppUpdateBar.Severity = InfoBarSeverity.Success;
                    ApplyAppUpdateBtn.Visibility = Visibility.Collapsed;
                    ApplyAppUpdateMirrorBtn.Visibility = Visibility.Collapsed;
                    AppUpdateBar.IsOpen = true;
                    AppUpdateStatusText.Text = $"当前已是最新版本 (v{CurrentVersion})。";
                    AppendLog($"UniLex 已是最新版本 (v{CurrentVersion})。");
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
            LaunchSelfUpdateScript(updateTempRoot, zipPath);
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

    private void LaunchSelfUpdateScript(string updateTempRoot, string zipPath)
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var exePath = File.Exists(Path.Combine(_installRoot, "UniLex.exe"))
            ? Path.Combine(_installRoot, "UniLex.exe")
            : Process.GetCurrentProcess().MainModule?.FileName
              ?? Path.Combine(baseDir, "UniLex.App.exe");

        var currentPid = Environment.ProcessId;
        var scriptPath = Path.Combine(updateTempRoot, "apply-update.ps1");
        var logPath = Path.Combine(_cacheDir, "update.log");

        static string EscapePsSingleQuote(string s) => s.Replace("'", "''");

        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $pidToWait = {{currentPid}}
            $zipFile = '{{EscapePsSingleQuote(zipPath)}}'
            $installRoot = '{{EscapePsSingleQuote(_installRoot)}}'
            $exeFile = '{{EscapePsSingleQuote(exePath)}}'
            $tempRoot = '{{EscapePsSingleQuote(updateTempRoot)}}'
            $logFile = '{{EscapePsSingleQuote(logPath)}}'
            $stageDir = Join-Path $tempRoot 'stage'

            function Write-UpdateLog([string]$msg) {
                $line = "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] $msg"
                Add-Content -Path $logFile -Value $line -Encoding UTF8 -ErrorAction SilentlyContinue
            }

            try {
                # 立即切换工作目录到临时目录，防止 PowerShell 自身继承并占用 app\ 目录句柄导致无法删除
                Set-Location -LiteralPath $tempRoot
                Write-UpdateLog "Starting UniLex self-update. PID=$pidToWait, Root=$installRoot"
                try {
                    Wait-Process -Id $pidToWait -Timeout 20 -ErrorAction SilentlyContinue
                } catch {}

                for ($w = 0; $w -lt 15; $w++) {
                    $running = Get-Process -Name 'UniLex.App' -ErrorAction SilentlyContinue | Where-Object {
                        try { $_.Path -and $_.Path.StartsWith($installRoot, [System.StringComparison]::OrdinalIgnoreCase) } catch { $false }
                    }
                    if (-not $running) { break }
                    if ($w -ge 10) {
                        $running | Stop-Process -Force -ErrorAction SilentlyContinue
                    }
                    Start-Sleep -Milliseconds 400
                }
                Start-Sleep -Milliseconds 400

                Write-UpdateLog "Extracting $zipFile to $stageDir"
                if (Test-Path $stageDir) { Remove-Item $stageDir -Recurse -Force }
                Expand-Archive -Path $zipFile -DestinationPath $stageDir -Force

                $wrapped = Join-Path $stageDir 'UniLex'
                $sourceDir = if (Test-Path (Join-Path $wrapped 'UniLex.exe')) { $wrapped } else { $stageDir }
                Write-UpdateLog "Syncing files from $sourceDir to $installRoot (preserving cache & data)"

                $copied = $false
                $lastErr = $null
                for ($attempt = 1; $attempt -le 8; $attempt++) {
                    try {
                        foreach ($sub in @('app', 'native')) {
                            $dstSub = Join-Path $installRoot $sub
                            $srcSub = Join-Path $sourceDir $sub
                            if ((Test-Path $srcSub) -and (Test-Path $dstSub)) {
                                try {
                                    Remove-Item -LiteralPath $dstSub -Recurse -Force
                                } catch {
                                    # 若外部程序（如资源管理器）仅锁定了目录本身，退化为清空其内部旧文件
                                    Get-ChildItem -LiteralPath $dstSub -Force -ErrorAction SilentlyContinue | Remove-Item -Recurse -Force
                                }
                            }
                        }
                        Copy-Item -Path (Join-Path $sourceDir '*') -Destination $installRoot -Recurse -Force
                        $copied = $true
                        break
                    } catch {
                        $lastErr = $_
                        Write-UpdateLog "Sync attempt $attempt failed: $($_.Exception.Message)"
                        Start-Sleep -Milliseconds 800
                    }
                }
                if (-not $copied) {
                    throw "替换文件失败（可能仍有文件被占用）: $($lastErr.Exception.Message)"
                }

                Write-UpdateLog "Launching updated $exeFile"
                Set-Location -LiteralPath $installRoot
                Start-Process -FilePath $exeFile -WorkingDirectory $installRoot
                Start-Sleep -Milliseconds 500
                Remove-Item -LiteralPath $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
                Write-UpdateLog "Update completed successfully."
            } catch {
                $errMsg = $_.Exception.Message
                Write-UpdateLog "FATAL ERROR: $errMsg"
                try {
                    $wshell = New-Object -ComObject WScript.Shell
                    $wshell.Popup("UniLex 自动更新替换失败：`n$errMsg`n`n详细日志已保存至：`n$logFile", 0, "UniLex 更新失败", 16) | Out-Null
                } catch {}
            }
            """;

        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            WorkingDirectory = updateTempRoot,
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    // ==================== 快捷操作 ====================
    private void LaunchGame_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGameInfo is null) return;
        var target = _lastGameInfo.LaunchTarget ?? _lastGameInfo.ExeName;
        if (string.IsNullOrEmpty(target)) return;
        var fullPath = Path.Combine(_lastGameInfo.GameDir, target);
        if (!File.Exists(fullPath)) return;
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

    private void OpenAppRoot_Click(object sender, RoutedEventArgs e) => OpenInExplorer(_installRoot);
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
