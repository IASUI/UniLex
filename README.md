# UniLex · 译典

基于 **WinUI 3 (.NET 8)** 视觉层与 **Rust (`cdylib`)** 原生内核打造的 Windows 绿色免安装 Unity 游戏汉化一键部署工具。

## 核心功能

- **精准自动识别**：根据 `*_Data` 目录与 PE 文件头自动识别 Unity 游戏主程序、架构（`x64` / `x86`）、后端类型（`Mono` / `IL2CPP`）以及 BepInEx / XUnity 安装状态。
- **一键部署与配置**：自动从 GitHub Releases 拉取最新版 `BepInEx`（支持 Mono BepInEx 5 与 IL2CPP BepInEx 6 预发布版）与 `XUnity.AutoTranslator`，支持自定义下载加速镜像，并以**无损合并**方式写入 `AutoTranslatorConfig.ini`（保留已有自定义设置）。
- **安全卸载还原**：一键清理 BepInEx / XUnity / Doorstop 文件，卸载前可自动将 `BepInEx\Translation` 备份至 `UniLex_Translation_Backup`，防止误删译文。
- **内置应用自更新**：启动自动检测本仓库最新 GitHub Release，发现新版本后一键下载校验、替换并重启应用。
- **绿色免安装**：`WindowsPackageType=None` + `SelfContained`，解压即可运行，无需安装 MSIX 或额外运行时。

## 目录结构

```text
UniLex/
├── core-rs/                      # Rust 原生内核 (unilex_core.dll)
│   ├── Cargo.toml
│   └── src/
│       ├── lib.rs                # 带 panic 防护的 C-ABI FFI 导出
│       ├── detector.rs           # PE 架构、Mono/IL2CPP 及安装状态识别
│       ├── github.rs             # 插件更新检测、镜像处理、UniLex 自更新
│       └── installer.rs          # ZIP 安全解压、INI 无损合并、备份式卸载
├── app-winui3/                   # WinUI 3 桌面界面 (UniLex.exe)
│   ├── UniLex.csproj
│   ├── app.manifest
│   ├── App.xaml / App.xaml.cs
│   ├── NativeCore.cs             # .NET 8 [LibraryImport] 桥接封装
│   └── MainWindow.xaml / .cs     # Mica 材质现代化界面与自更新调度
├── build-portable.ps1            # 本机一键打包脚本
└── .github/workflows/release.yml # GitHub Actions 自动编译与发布 Release
```

## 快速下载与使用

1. 前往 [Releases](https://github.com/IASUI/UniLex/releases) 下载最新版 `UniLex-Portable-win-x64.zip`。
2. 解压至任意目录，双击运行 `UniLex.exe`。
3. 选择 Unity 游戏根目录，确认自动识别结果后点击 **一键下载并配置汉化**。
4. 进入游戏即可自动翻译（常用快捷键：`ALT+0` 面板、`ALT+T` 切换原文/译文、`ALT+R` 热重载译文）。

## 自行编译

### 方式一：本机一键打包
前提：已安装 Rust (`rustup`) 与 .NET 8 SDK（或 Visual Studio 2022）。

```powershell
.\build-portable.ps1
```

产物位于 `dist\UniLex-Portable-win-x64.zip`。

### 方式二：GitHub Actions 自动发版
推送新标签即可自动触发云端编译并创建正式 Release：

```powershell
git tag v1.0.1
git push origin v1.0.1
```
