using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace UniLex;

internal static class SelfUpdateService
{
    private const string UninstallRegSubKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\{8E3C6B72-7C2F-4F9A-9D55-2F8F77B0C9E1}_is1";

    /// <summary>
    /// 同步更新 Windows「已安装的应用」注册表版本号，解决应用内自更新后系统列表仍显示旧版本的问题。
    /// </summary>
    public static void SyncInstalledAppVersion(string currentVersion)
    {
        if (string.IsNullOrWhiteSpace(currentVersion)) return;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(UninstallRegSubKey, writable: true);
            if (key is null) return;
            key.SetValue("DisplayName", "UniLex", RegistryValueKind.String);
            key.SetValue("DisplayVersion", currentVersion.Trim(), RegistryValueKind.String);
        }
        catch { }
    }

    public static void CleanupResidualUpdateTemp(string cacheDir)
    {
        try
        {
            var updateTemp = Path.Combine(cacheDir, "_update");
            if (Directory.Exists(updateTemp))
            {
                Directory.Delete(updateTemp, recursive: true);
            }
        }
        catch { }
    }

    public static void LaunchSelfUpdateScript(string installRoot, string cacheDir, string updateTempRoot, string zipPath)
    {
        var baseDir = AppContext.BaseDirectory.TrimEnd('\\', '/');
        var exePath = File.Exists(Path.Combine(installRoot, "UniLex.exe"))
            ? Path.Combine(installRoot, "UniLex.exe")
            : Process.GetCurrentProcess().MainModule?.FileName
              ?? Path.Combine(baseDir, "UniLex.App.exe");

        var currentPid = Environment.ProcessId;
        var scriptPath = Path.Combine(updateTempRoot, "apply-update.ps1");
        var logPath = Path.Combine(cacheDir, "update.log");

        static string EscapePsSingleQuote(string s) => s.Replace("'", "''");

        var script = $$"""
            $ErrorActionPreference = 'Stop'
            $pidToWait = {{currentPid}}
            $zipFile = '{{EscapePsSingleQuote(zipPath)}}'
            $installRoot = '{{EscapePsSingleQuote(installRoot)}}'
            $exeFile = '{{EscapePsSingleQuote(exePath)}}'
            $tempRoot = '{{EscapePsSingleQuote(updateTempRoot)}}'
            $logFile = '{{EscapePsSingleQuote(logPath)}}'
            $stageDir = Join-Path $tempRoot 'stage'

            function Write-UpdateLog([string]$msg) {
                $line = "[$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')] $msg"
                Add-Content -Path $logFile -Value $line -Encoding UTF8 -ErrorAction SilentlyContinue
            }

            try {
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
                # 绝不从更新压缩包覆写 .portable，避免 Setup 安装版自更新后误切为便携模式导致数据「失踪」
                $srcPortable = Join-Path $sourceDir '.portable'
                if (Test-Path $srcPortable) { Remove-Item -LiteralPath $srcPortable -Force -ErrorAction SilentlyContinue }
                Write-UpdateLog "Syncing files from $sourceDir to $installRoot (preserving storage mode, cache & data)"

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
}
