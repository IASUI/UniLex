param(
    [string]$Version = "1.0.0"
)

$ErrorActionPreference = "Stop"

Write-Host "[1/3] 正在编译 Rust 内核 (unilex_core.dll)..." -ForegroundColor Cyan
Push-Location core-rs
cargo build --release
if ($LASTEXITCODE -ne 0) { throw "Rust 内核编译失败" }
Pop-Location

$dllPath = "core-rs\target\release\unilex_core.dll"
if (-not (Test-Path $dllPath)) {
    throw "未找到编译产物: $dllPath"
}

Write-Host "[2/3] 正在发布 WinUI 3 独立绿色免安装版 (v$Version)..." -ForegroundColor Cyan
$outDir = "dist\UniLex-win-x64"
if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }

dotnet publish app-winui3\UniLex.csproj `
  -c Release `
  -r win-x64 `
  -p:Platform=x64 `
  --self-contained true `
  -p:WindowsPackageType=None `
  -p:WindowsAppSDKSelfContained=true `
  -p:Version=$Version `
  -p:AssemblyVersion="$Version.0" `
  -p:FileVersion="$Version.0" `
  -o $outDir
if ($LASTEXITCODE -ne 0) { throw "WinUI 3 发布失败" }

if (-not (Test-Path "$outDir\UniLex.exe")) { throw "缺少 UniLex.exe" }
if (-not (Test-Path "$outDir\unilex_core.dll")) { throw "缺少 unilex_core.dll" }

Write-Host "[3/3] 正在打包绿色免安装 ZIP..." -ForegroundColor Cyan
$zipPath = "dist\UniLex-Portable-win-x64.zip"
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path "$outDir\*" -DestinationPath $zipPath -CompressionLevel Optimal

Write-Host "打包完成: $zipPath" -ForegroundColor Green
