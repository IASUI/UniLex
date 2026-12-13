# UniLex · 译典

基于 **WinUI 3 (.NET 8)** 视觉层与 **Rust (`cdylib`)** 原生内核打造的 Windows 轻量级 Unity 游戏汉化一键部署工具。

## 核心功能

- **精准自动识别**：根据 `*_Data` 目录与 PE 文件头自动识别 Unity 游戏主程序、架构（`x64` / `x86`）、后端类型（`Mono` / `IL2CPP`）以及 BepInEx / XUnity 安装状态。
- **一键部署与配置**：自动从 GitHub Releases 拉取最新版 `BepInEx`（支持 Mono BepInEx 5 与 IL2CPP BepInEx 6 预发布版）与 `XUnity.AutoTranslator`，支持自定义下载加速镜像，并以**无损合并**方式写入 `AutoTranslatorConfig.ini`（保留已有自定义设置）。
- **安全卸载还原**：一键清理 BepInEx / XUnity / Doorstop 文件，卸载前可自动将 `BepInEx\Translation` 备份至 `UniLex_Translation_Backup`，防止误删译文。
- **内置应用自更新**：启动自动检测本仓库最新 GitHub Release，发现新版本后一键下载校验、替换并重启应用。
- **复用系统共享运行时**：Framework-Dependent 模式，直接复用系统已安装的 **.NET 8 Desktop Runtime** 与 **Windows App Runtime 1.7**，告别上百 MB 冗余运行时与几十个无关多语言文件夹。

## 安装/解压后的目录结构

```text
UniLex/
├── UniLex.exe                  # 轻量原生入口启动器
├── app/                        # WinUI 3 (.NET 8) 界面程序文件（仅保留中/英资源）
└── native/                     # Rust 原生内核
    └── unilex_core.dll
```

## 快速下载与使用

### 运行环境要求（Windows 10 1809+ / Windows 11 x64）
- [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Windows App Runtime 1.7 (x64)](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)（多数 Windows 11 系统已预装）

### 安装方式（二选一）
前往 [Releases](https://github.com/IASUI/UniLex/releases) 下载：
1. **标准安装版（推荐）**：下载 `UniLex-Setup-win-x64.exe`，默认安装到 `%LocalAppData%\Programs\UniLex`（无需管理员权限），自动创建开始菜单与桌面快捷方式，并支持在系统设置中干净卸载。
2. **精简绿色版**：下载 `UniLex-Portable-win-x64.zip`，解压得到干净的 `UniLex/` 目录，双击 `UniLex.exe` 即可运行。

进入游戏后常用快捷键：`ALT+0` 控制面板 · `ALT+T` 切换原文/译文 · `ALT+R` 热重载译文。

## 自行编译

### 方式一：本机一键打包
前提：已安装 Rust (`rustup`) 与 .NET 8 SDK（可选安装 Inno Setup 6 自动生成安装包）。

```powershell
.\build-portable.ps1
```

### 方式二：GitHub Actions 自动发版
推送新标签即可自动触发云端编译并发布标准安装包 + 精简绿色包：

```powershell
git tag v1.0.2
git push origin v1.0.2
```
