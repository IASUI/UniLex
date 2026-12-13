param(
    [string]$Version = "1.1.1"
)

$ErrorActionPreference = "Stop"

Write-Host "[1/5] 正在编译 Rust 内核 (unilex_core.dll)..." -ForegroundColor Cyan
Push-Location core-rs
cargo build --release
if ($LASTEXITCODE -ne 0) { throw "Rust 内核编译失败" }
Pop-Location

Write-Host "[2/5] 正在编译轻量入口启动器 (UniLex.exe)..." -ForegroundColor Cyan
Push-Location launcher-rs
cargo build --release
if ($LASTEXITCODE -ne 0) { throw "启动器编译失败" }
Pop-Location

Write-Host "[3/5] 正在发布 WinUI 3 界面层 (复用系统 .NET 8 + Windows App Runtime 1.7)..." -ForegroundColor Cyan
$stageRoot = "dist\UniLex"
$appDir = "$stageRoot\app"
$nativeDir = "$stageRoot\native"
if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }
New-Item -ItemType Directory -Path $appDir, $nativeDir -Force | Out-Null

dotnet publish app-winui3\UniLex.csproj `
  -c Release `
  -r win-x64 `
  -p:Platform=x64 `
  --self-contained false `
  -p:WindowsPackageType=None `
  -p:WindowsAppSDKSelfContained=false `
  -p:Version=$Version `
  -p:AssemblyVersion="$Version.0" `
  -p:FileVersion="$Version.0" `
  -o $appDir
if ($LASTEXITCODE -ne 0) { throw "WinUI 3 发布失败" }

Write-Host "[4/5] 正在整理程序目录结构并清理冗余语言包/调试符号..." -ForegroundColor Cyan
Copy-Item "launcher-rs\target\release\UniLex.exe" "$stageRoot\UniLex.exe" -Force
Copy-Item "core-rs\target\release\unilex_core.dll" "$nativeDir\unilex_core.dll" -Force

# 清理除 zh-CN / en-US 外的多语言文件夹
$keepDirs = @("zh-CN", "en-US", "Assets")
Get-ChildItem -Path $appDir -Directory | ForEach-Object {
    if ($_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]+)*$' -and ($keepDirs -notcontains $_.Name)) {
        Remove-Item $_.FullName -Recurse -Force
    }
}
# 清理多余调试符号与重复文件
Get-ChildItem -Path $appDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
if (Test-Path "$appDir\unilex_core.dll") { Remove-Item "$appDir\unilex_core.dll" -Force }

if (-not (Test-Path "$stageRoot\UniLex.exe")) { throw "缺少根目录 UniLex.exe" }
if (-not (Test-Path "$appDir\UniLex.App.exe")) { throw "缺少 app\UniLex.App.exe" }
if (-not (Test-Path "$nativeDir\unilex_core.dll")) { throw "缺少 native\unilex_core.dll" }

Write-Host "[5/5] 正在打包精简绿色 ZIP..." -ForegroundColor Cyan
$zipPath = "dist\UniLex-Portable-win-x64.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
# 压缩包内自带顶层 UniLex/ 文件夹，直接解压也不会散落文件
Compress-Archive -Path $stageRoot -DestinationPath $zipPath -CompressionLevel Optimal

# 如果本机安装了 Inno Setup，则一并生成标准安装程序
$iscc = Get-Command iscc -ErrorAction SilentlyContinue
if (-not $iscc -and (Test-Path "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe")) {
    $iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe"
}
if ($iscc) {
    Write-Host "检测到 Inno Setup，正在生成安装程序..." -ForegroundColor Cyan
    & $iscc "/DAppVersion=$Version" "installer\UniLex.iss"
}

Write-Host "打包完成: $zipPath" -ForegroundColor Green
