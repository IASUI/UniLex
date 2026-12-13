using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Windows.Graphics;
using Windows.Storage.Pickers;
using Windows.System;
using WinRT.Interop;

namespace UniLex;

public sealed partial class MainWindow : Window
{
    private const string RepoOwner = "IASUI";
    private const string RepoName = "UniLex";

    private static string CurrentVersion
    {
        get
        {
            var v = typeof(MainWindow).Assembly.GetName().Version;
            return v is null ? "1.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    private GameInfoDto? _lastGameInfo;
    private AppUpdateDto? _pendingAppUpdate;
    private bool _isBusy;

    public MainWindow()
    {
        this.InitializeComponent();
        VersionBadge.Text = $"v{CurrentVersion}";

        // 设置合适的初始窗口尺寸
        this.AppWindow.Resize(new SizeInt32(860, 780));

        // 启动后静默检查 UniLex 新版本
        _ = CheckAppUpdateAsync(silentIfLatest: true);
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
            DetectBar.IsOpen = true;
            DetectBar.Severity = InfoBarSeverity.Warning;
            DetectBar.Message = "请先选择或输入 Unity 游戏根目录。";
            UpdateQuickButtons(null);
            return;
        }

        try
        {
            var res = await Task.Run(() => NativeCore.DetectGame(dir));
            DetectBar.IsOpen = true;

            if (res.Ok && res.Data is not null)
            {
                _lastGameInfo = res.Data;
                var info = res.Data;
                var exe = info.ExeName ?? "未找到主 exe";
                var bepStatus = info.HasBepInEx ? "已装 BepInEx" : "未装 BepInEx";
                var xunityStatus = info.HasXUnity ? "已装 XUnity" : "未装 XUnity";

                DetectBar.Severity = info.Backend == "NotUnity"
                    ? InfoBarSeverity.Warning
                    : InfoBarSeverity.Success;
                DetectBar.Message =
                    $"主程序: {exe} | 后端: {info.Backend} | 架构: {info.Arch} | {bepStatus} / {xunityStatus}";

                UpdateQuickButtons(info);
                AppendLog($"识别目录: {info.GameDir} -> {info.Backend} ({info.Arch}), {bepStatus}, {xunityStatus}");
            }
            else
            {
                _lastGameInfo = null;
                DetectBar.Severity = InfoBarSeverity.Error;
                DetectBar.Message = res.Error ?? "识别失败";
                UpdateQuickButtons(null);
                AppendLog($"识别失败: {res.Error}");
            }
        }
        catch (Exception ex)
        {
            _lastGameInfo = null;
            DetectBar.IsOpen = true;
            DetectBar.Severity = InfoBarSeverity.Error;
            DetectBar.Message = $"调用 Rust 内核失败: {ex.Message}";
            UpdateQuickButtons(null);
            AppendLog($"调用内核异常: {ex.Message}");
        }
    }

    private void UpdateQuickButtons(GameInfoDto? info)
    {
        OpenGameDirBtn.IsEnabled = info is not null && Directory.Exists(info.GameDir);
        OpenConfigBtn.IsEnabled = info is not null && info.HasConfig;
        OpenTransDirBtn.IsEnabled = info is not null && !string.IsNullOrEmpty(info.TranslationDir);
    }

    private async void CheckPluginUpdate_Click(object sender, RoutedEventArgs e)
    {
        SetBusy(true, "正在查询 GitHub Releases (BepInEx & XUnity.AutoTranslator)...");
        try
        {
            var res = await Task.Run(NativeCore.CheckPluginUpdates);
            if (res.Ok && res.Data is not null)
            {
                var d = res.Data;
                var il2cppInfo = string.IsNullOrEmpty(d.BepInEx6Il2CppVersion)
                    ? "未检测到预发布包（将提示手动下载 BE）"
                    : d.BepInEx6Il2CppVersion;
                AppendLog(
                    $"插件最新版本查询成功:\n" +
                    $"  • XUnity.AutoTranslator: {d.XUnityVersion}\n" +
                    $"  • BepInEx 5 (Mono): {d.BepInEx5Version}\n" +
                    $"  • BepInEx 6 (IL2CPP): {il2cppInfo}");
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
            AppendLog("请先选择 Unity 游戏根目录。");
            return;
        }

        var req = new InstallRequest(
            GameDir: dir,
            Endpoint: EndpointBox.SelectedItem?.ToString() ?? "GoogleTranslateV2",
            FromLang: FromLangBox.SelectedItem?.ToString() ?? "en",
            TargetLang: TargetLangBox.SelectedItem?.ToString() ?? "zh-CN",
            MirrorPrefix: MirrorBox.Text?.Trim() ?? string.Empty,
            FallbackTmpFont: FontBox.Text?.Trim() ?? string.Empty,
            ForceReinstallBepInEx: ForceReinstallCheck.IsChecked == true
        );

        SetBusy(true, "正在下载并部署 BepInEx + XUnity.AutoTranslator，请稍候...");
        try
        {
            var res = await Task.Run(() => NativeCore.InstallAndConfigure(req));
            if (res.Ok)
            {
                AppendLog(res.Data ?? "部署完成。");
            }
            else
            {
                AppendLog($"部署失败: {res.Error}");
            }
        }
        catch (Exception ex)
        {
            AppendLog($"部署过程异常: {ex.Message}");
        }
        finally
        {
            SetBusy(false);
            await RunDetectAsync(dir);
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
            Content = "清理前自动将 BepInEx\\Translation 备份到 UniLex_Translation_Backup",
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
                        Text = $"即将清理以下目录中的 BepInEx、XUnity 与 Doorstop 引导文件：\n{dir}",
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

        var choice = await dialog.ShowAsync();
        if (choice != ContentDialogResult.Primary) return;

        var req = new UninstallRequest(dir, backupCheck.IsChecked == true);
        SetBusy(true, "正在清理汉化文件...");
        try
        {
            var res = await Task.Run(() => NativeCore.Uninstall(req));
            if (res.Ok)
            {
                AppendLog(res.Data ?? "卸载完成。");
            }
            else
            {
                AppendLog($"卸载失败: {res.Error}");
            }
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

    private async void CheckAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        await CheckAppUpdateAsync(silentIfLatest: false);
    }

    private async Task CheckAppUpdateAsync(bool silentIfLatest)
    {
        if (!silentIfLatest)
        {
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
                    ApplyAppUpdateBtn.IsEnabled = !string.IsNullOrEmpty(info.DownloadUrl);
                    AppUpdateBar.IsOpen = true;
                    AppendLog($"检测到 UniLex 新版本: {info.LatestVersion} (当前 v{CurrentVersion})");
                }
                else if (!silentIfLatest)
                {
                    AppendLog($"UniLex 已是最新版本 (v{CurrentVersion})。");
                }
            }
            else if (!silentIfLatest)
            {
                AppendLog($"检查 UniLex 软件更新失败: {res.Error}");
            }
        }
        catch (Exception ex)
        {
            if (!silentIfLatest)
            {
                AppendLog($"检查 UniLex 软件更新异常: {ex.Message}");
            }
        }
        finally
        {
            if (!silentIfLatest)
            {
                SetBusy(false);
            }
        }
    }

    private async void ApplyAppUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_pendingAppUpdate is null || string.IsNullOrEmpty(_pendingAppUpdate.DownloadUrl))
        {
            return;
        }

        var updateUrl = _pendingAppUpdate.DownloadUrl;
        var mirror = MirrorBox.Text?.Trim() ?? string.Empty;
        var tempRoot = Path.Combine(Path.GetTempPath(), "UniLex-Update-" + Guid.NewGuid().ToString("N")[..8]);
        var zipPath = Path.Combine(tempRoot, "UniLex-update.zip");

        SetBusy(true, $"正在下载 UniLex {_pendingAppUpdate.LatestVersion} 更新包...");
        try
        {
            var res = await Task.Run(() => NativeCore.DownloadAppUpdate(updateUrl, mirror, zipPath));
            if (!res.Ok)
            {
                AppendLog($"下载应用更新失败: {res.Error}");
                return;
            }

            AppendLog("更新包下载校验完成，正在准备替换并重启 UniLex...");
            LaunchSelfUpdateScript(tempRoot, zipPath);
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

    private static void LaunchSelfUpdateScript(string tempRoot, string zipPath)
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var parentDir = Directory.GetParent(baseDir)?.FullName;

        // 判断当前处于规范目录结构 (UniLex/app/UniLex.App.exe) 还是平铺调试目录
        bool isStructuredLayout = parentDir is not null &&
            (File.Exists(Path.Combine(parentDir, "UniLex.exe")) ||
             Directory.Exists(Path.Combine(parentDir, "native")));

        var installRoot = isStructuredLayout ? parentDir! : baseDir;
        var exePath = isStructuredLayout && File.Exists(Path.Combine(installRoot, "UniLex.exe"))
            ? Path.Combine(installRoot, "UniLex.exe")
            : Process.GetCurrentProcess().MainModule?.FileName
              ?? Path.Combine(baseDir, "UniLex.App.exe");

        var currentPid = Environment.ProcessId;
        var scriptPath = Path.Combine(tempRoot, "apply-update.ps1");

        static string EscapePsSingleQuote(string s) => s.Replace("'", "''");

        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $pidToWait = {{currentPid}}
            $zipFile = '{{EscapePsSingleQuote(zipPath)}}'
            $installRoot = '{{EscapePsSingleQuote(installRoot)}}'
            $exeFile = '{{EscapePsSingleQuote(exePath)}}'
            $tempRoot = '{{EscapePsSingleQuote(tempRoot)}}'
            $stageDir = Join-Path $tempRoot 'stage'

            try {
                Wait-Process -Id $pidToWait -Timeout 15 -ErrorAction SilentlyContinue
            } catch {}
            Start-Sleep -Milliseconds 600

            Expand-Archive -Path $zipFile -DestinationPath $stageDir -Force
            $wrapped = Join-Path $stageDir 'UniLex'
            $sourceDir = if (Test-Path (Join-Path $wrapped 'UniLex.exe')) { $wrapped } else { $stageDir }

            Copy-Item -Path (Join-Path $sourceDir '*') -Destination $installRoot -Recurse -Force
            Start-Process -FilePath $exeFile -WorkingDirectory $installRoot
            Remove-Item -Path $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
            """;

        // Windows PowerShell 5.1 需要 UTF-8 BOM 才能正确解析含中文路径的脚本
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        Process.Start(new ProcessStartInfo
        {
            FileName = "powershell.exe",
            Arguments = $"-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"{scriptPath}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }

    private void OpenGameDir_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGameInfo is not null) OpenInExplorer(_lastGameInfo.GameDir);
    }

    private void OpenConfig_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGameInfo is null) return;
        var cfg = Path.Combine(_lastGameInfo.GameDir, "BepInEx", "config", "AutoTranslatorConfig.ini");
        if (File.Exists(cfg)) OpenInExplorer(cfg);
    }

    private void OpenTransDir_Click(object sender, RoutedEventArgs e)
    {
        if (_lastGameInfo?.TranslationDir is not null && Directory.Exists(_lastGameInfo.TranslationDir))
        {
            OpenInExplorer(_lastGameInfo.TranslationDir);
        }
    }

    private static void OpenInExplorer(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch
        {
            // ignore shell open errors
        }
    }

    private void SetBusy(bool busy, string? statusLog = null)
    {
        _isBusy = busy;
        WorkProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        PickFolderBtn.IsEnabled = !busy;
        DetectBtn.IsEnabled = !busy;
        InstallBtn.IsEnabled = !busy;
        CheckPluginUpdateBtn.IsEnabled = !busy;
        UninstallBtn.IsEnabled = !busy;
        CheckAppUpdateBtn.IsEnabled = !busy;
        ApplyAppUpdateBtn.IsEnabled = !busy && !string.IsNullOrEmpty(_pendingAppUpdate?.DownloadUrl);

        if (!string.IsNullOrEmpty(statusLog))
        {
            AppendLog(statusLog);
        }
    }

    private void AppendLog(string message)
    {
        var stamp = DateTime.Now.ToString("HH:mm:ss");
        var line = $"[{stamp}] {message}";
        LogBox.Text = string.IsNullOrEmpty(LogBox.Text)
            ? line
            : $"{LogBox.Text}\n{line}";
    }
}
