$ErrorActionPreference = "Stop"

Write-Host "1. Building Rust Workspace (unilex_core.dll & UniLex.exe)..."
cargo test --release -p unilex_core
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
cargo build --release --workspace
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$stageRoot = "dist/UniLex"
$appDir = "$stageRoot/app"
$nativeDir = "$stageRoot/native"
if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }
New-Item -ItemType Directory -Path $appDir, $nativeDir -Force | Out-Null

Write-Host "2. Publishing WinUI 3 (Framework-Dependent)..."
dotnet publish app-winui3/UniLex.csproj `
  -c Release `
  -r win-x64 `
  -p:Platform=x64 `
  --self-contained false `
  -p:WindowsPackageType=None `
  -p:WindowsAppSDKSelfContained=false `
  -o $appDir
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

Copy-Item "target/release/UniLex.exe" "$stageRoot/UniLex.exe" -Force
Copy-Item "target/release/unilex_core.dll" "$nativeDir/unilex_core.dll" -Force

# Clean redundant locale folders & pdb
$keepDirs = @("zh-CN", "en-US", "Assets")
Get-ChildItem -Path $appDir -Directory | ForEach-Object {
    if ($_.Name -match '^[a-z]{2,3}(-[A-Za-z0-9]+)*$' -and ($keepDirs -notcontains $_.Name)) {
        Remove-Item $_.FullName -Recurse -Force
    }
}
Get-ChildItem -Path $appDir -Filter "*.pdb" -Recurse | Remove-Item -Force -ErrorAction SilentlyContinue
if (Test-Path "$appDir/unilex_core.dll") { Remove-Item "$appDir/unilex_core.dll" -Force }

Write-Host "3. Packaging UniLex-Portable-win-x64.zip..."
$zipOut = "dist/UniLex-Portable-win-x64.zip"
if (Test-Path $zipOut) { Remove-Item $zipOut -Force }
Compress-Archive -Path $stageRoot -DestinationPath $zipOut -CompressionLevel Optimal
Write-Host "Done! Output: $zipOut"
