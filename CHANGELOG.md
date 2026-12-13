# 更新日志 (Changelog)

## v1.2.1

### 修复与增强
- **彻底解决共享 VPN 节点触发 GitHub API 403 限流导致无法检查更新的问题**：检查应用更新与插件更新改为优先走无 API 速率限制的 GitHub 网页通道（`releases/latest` + `expanded_assets`），自动保留 API 通道兜底，共享 VPN 下秒出结果不再报 403。
- **修复「设置与关于」页点击「检查软件更新」无明显反馈的问题**：无论发现新版本、已是最新版还是发生网络异常，都会直接在全局顶部提示条与设置页按钮下方明确展示状态。
- **先测后发**：本版本先通过 CI 构建 Artifact 并在真机完成 `check_app_update` / `check_updates` / `detect_game` / `download_app_update` 实测验收后正式发布。

## v1.2.0

### 新增与优化
- **Unity 引擎版本自动识别**：直接解析 `mainData` / `globalgamemanagers` / `data.unity3d` 文件头读取精确 Unity 版本（如 `4.6.0f3`、`2022.3.15f1`、`6000.0.23f1`）。
- **老版 Unity 4.x 自动切换 ReiPatcher 兼容模式**：自动识别 Unity 4.x 老引擎并推荐使用 `XUnity.AutoTranslator-ReiPatcher`，避免最新 `BepInEx 5.4.23`（Doorstop 4）在老版 `mono.dll` 上触发闪退。
- **加载器模式自由切换与防冲突**：新增「注入加载器模式」下拉选择（自动选择 / BepInEx / ReiPatcher），切换时自动清理互斥文件，并在 ReiPatcher 打补丁前自动备份原版 `UnityEngine.dll` 到 `UniLex_Original_Backup`（卸载时自动还原）。
- **智能启动与配置定位**：「启动游戏」在 ReiPatcher 模式下自动拉起 `<游戏> (Patch and Run).lnk`；「编辑配置」与「译文目录」自动兼容 `BepInEx` 和 `AutoTranslator` 两种路径。

## v1.1.1

### 修复与增强
- **修复无法走 Windows 系统代理（VPN）的问题**：为 Rust HTTP 内核开启 `reqwest` 的 `system-proxy`、`socks` 与 `rustls-tls-native-roots` 特性，自动适配 Clash / v2rayN 等系统代理与系统根证书。
- **全链路实时下载/解压进度与取消**：应用自更新与插件下载全面改为分块流式传输，所有页面顶部统一展示实时百分比进度条、已下/总 MB、实时网速以及可随时中断的「取消」按钮。
- **应用自更新兜底与日志加固**：更新横幅新增「使用加速镜像更新 (ghfast.top)」和「在浏览器中下载」按钮；后台替换脚本 `apply-update.ps1` 增加多进程退出等待、文件占用 8 次重试、日志记录（`.\cache\update.log`）及失败弹窗提示。

## v1.1.0

### 新增与重构
- **程序目录内本地缓存池（不写 C 盘）**：下载过的 BepInEx / XUnity 压缩包缓存在程序根目录 `.\cache\packages\`，元数据保存在 `.\cache\releases_cache.json`，用户偏好与最近游戏保存在 `.\data\`；同一版本只下载一次，二次部署新游戏直接秒装，断网也可离线复装。
- **官方原生自适应标题栏**：启用 `ExtendsContentIntoTitleBar` 与自定义标题栏，窗口控制按钮随系统浅色/深色主题自动同步配色，Mica 材质完整贯通；新增「跟随系统 / 浅色 / 深色」主题切换。
- **全新响应式交互界面**：采用 `NavigationView` 侧边栏（宽屏展开、窄屏自动折叠）与宽屏双栏/窄屏单栏自适应布局，支持**直接拖拽游戏文件夹或主 `.exe` 识别**、4 块可视化状态指标卡、快捷镜像预设以及「缓存与游戏库」管理页。
- **定制 Fluent Design 应用图标**：为 `UniLex.exe`、`UniLex.App.exe`、窗口任务栏及 `UniLex-Setup-win-x64.exe` 统一嵌入多分辨率透明底 `.ico` 图标。

## v1.0.1

### 重构与优化
- **复用系统共享运行时**：关闭 `SelfContained` 与 `WindowsAppSDKSelfContained`，升级至 `WindowsAppSDK 1.7`，复用系统已安装的 `.NET 8 Desktop Runtime` 与 `Windows App Runtime 1.7`，安装包体积从上百 MB 骤降至约 9 MB。
- **规范程序目录结构**：新增轻量原生无黑框入口启动器 `UniLex.exe`，将界面程序集归入 `app\`、Rust 内核归入 `native\unilex_core.dll`，并清理 40+ 无关多语言目录与 `.pdb` 调试符号。
- **新增标准 Windows 安装包**：通过 Inno Setup 同步产出 `UniLex-Setup-win-x64.exe`（免管理员安装至 `%LocalAppData%\Programs\UniLex`，含快捷方式与干净卸载）及自带顶层目录的精简绿色包 `UniLex-Portable-win-x64.zip`。

## v1.0.0

### 首个正式版本
- 基于 **WinUI 3 (.NET 8) + Rust (`cdylib`)** 混合架构构建 **UniLex · 译典**。
- 支持自动识别 Unity 游戏主程序、PE 架构（x64/x86）、后端类型（Mono / IL2CPP）及插件安装状态。
- 支持自动查询 GitHub Releases 最新版 `BepInEx`（Mono 5 / IL2CPP 6 预发布）与 `XUnity.AutoTranslator`、自定义下载镜像、无损合并 `AutoTranslatorConfig.ini` 以及带译文备份的一键卸载还原。
- 内置应用自更新检查与 GitHub Actions 自动编译发版流程。
