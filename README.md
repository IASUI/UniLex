# UniLex · 译典

基于 **WinUI 3 (.NET 8)** 视觉层与 **Rust (`cdylib`)** 原生内核打造的 Windows 轻量级 Unity 游戏汉化一键部署工具。

## 核心特性

- **原生自适应 Fluent 界面**：官方自定义标题栏与 Mica 材质贯通，随系统浅色/深色主题自动切换；`NavigationView` 侧边栏与双栏/单栏响应式自适应布局，支持**直接拖放游戏文件夹或主 `.exe`**。
- **精准自动识别**：根据 `*_Data` 目录与 PE 文件头自动识别 Unity 游戏主程序、架构（`x64` / `x86`）、后端类型（`Mono` / `IL2CPP`）以及 BepInEx / XUnity 安装状态。
- **程序目录内本地缓存池（不污染 C 盘）**：所有下载过的 BepInEx / XUnity 压缩包及配置均保存在程序根目录 `.\cache\` 与 `.\data\` 内，同一版本只下载一次，二次部署新游戏直接秒装，断网也可离线复装。
- **无损配置与安全卸载**：合并写入 `AutoTranslatorConfig.ini` 保留用户自定义项；卸载还原前支持自动备份 `BepInEx\Translation` 译文目录。
- **内置应用自更新**：启动自动检测 `IASUI/UniLex` 最新 Release，支持一键下载校验、替换并重启。
- **复用系统共享运行时**：Framework-Dependent 模式，直接复用系统 **.NET 8 Desktop Runtime** 与 **Windows App Runtime 1.7**，安装包仅约 8~9 MB。

## 程序目录结构

```text
UniLex/
├── UniLex.exe                  # 带图标的轻量原生无黑框启动器
├── app/                        # WinUI 3 (.NET 8) 界面程序与图标资源
├── native/                     # Rust 原生内核
│   └── unilex_core.dll
├── cache/                      # （运行后生成）插件 ZIP 本地缓存池与离线元数据
└── data/                       # （运行后生成）用户偏好与最近管理的游戏列表
```

## 快速下载与使用

### 运行环境要求（Windows 10 1809+ / Windows 11 x64）
- [.NET 8 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)
- [Windows App Runtime 1.7 (x64)](https://learn.microsoft.com/windows/apps/windows-app-sdk/downloads)（多数 Windows 11 系统已预装）

### 下载安装（二选一）
前往 [Releases](https://github.com/IASUI/UniLex/releases) 下载：
1. **标准安装版（推荐）**：`UniLex-Setup-win-x64.exe`，默认安装至 `%LocalAppData%\Programs\UniLex`（免管理员权限），自动创建快捷方式与干净卸载项。
2. **精简绿色版**：`UniLex-Portable-win-x64.zip`，解压得到干净的 `UniLex/` 目录，双击 `UniLex.exe` 即可运行。

进入游戏后常用快捷键：`ALT+0` 控制面板 · `ALT+T` 切换原文/译文 · `ALT+R` 热重载译文。
