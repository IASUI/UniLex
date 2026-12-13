# 更新日志 (Changelog)

## v1.5.0

### 工作台三段式重排与两级「XUnity 参数配置」中心
- **汉化工作台全面精简**：改为「固定顶部游戏/4联状态条 + 简洁左栏部署卡 + 右栏快捷操作与日志 + 固定底部主操作栏」三段式布局，移除了繁杂的底层表单与镜像输入框（下载镜像归入「设置与关于」全局管理）。
- **新增独立「XUnity 参数配置」页（全局默认 / 当前游戏独立覆盖 + `ⓘ` 气泡说明）**：
  - 明确拆分「全局默认模板（`.\data\settings.json`，新游戏首次部署自动套用）」与「单游戏独立配置（只读写该游戏 `Config.ini`，互不串台）」，支持一键「套用全局默认 / 存为全局默认」；
  - 彻底告别密密麻麻文字墙：采用清爽 2/3 列卡片 + `ⓘ` 悬停/点击弹出说明气泡；
  - 新增 `EnableBatching`、`IgnoreWhitespaceInDialogue`、`MaxCharactersPerTranslation`、`MinDialogueChars`、`ReloadTranslationsOnFileChange`、`OverrideFont`、`EnableIMGUI` 及 UGUI/TMP/NGUI/TextMesh 开关；
  - 新增「自动防 TMP 方块字」一键全自动能力：检测到 TextMeshPro 游戏时自动下载缓存官方 `TMP_Font_AssetBundles`（仅下载一次、存 `.\cache`），按 Unity 版本提取对应中文回退 SDF 字体并自动写入配置；
  - 底部提供默认折叠的「全部 `Config.ini` 键值（专家模式）」编辑器，支持关键词搜索 100+ 项底层键值与 UTF-8 BOM 兼容解析。

### 运行库标准分发、自更新修复与工程规范
- **标准安装包自动补装运行库**：`UniLex-Setup-win-x64.exe` 安装时自动检测本机 `.NET 8 Desktop Runtime (x64)` 与 `Windows App Runtime 1.7 (x64)`，已装跳过、缺失则自动从微软官方直链下载安装。
- **新增零依赖独立绿色版 (`UniLex-Standalone-win-x64.zip`)**：自带完整运行库解压即用，根目录依然整洁；应用自更新自动区分独立版与精简版分别拉取对应更新包。
- **Rust 启动器前置体检**：无环境电脑误运行精简版时弹出清晰中文提示并支持一键打开微软官方下载。
- **彻底修复自更新「无法删除 app 目录，因为它在使用中」Bug**：显式设定替换脚本工作目录至 `cache\_update` 并增加目录占用的文件级清理兜底。
- **CI 提速与 Beta 预发布机制**：引入 Rust/NuGet 缓存、`lto="thin"` 与多线程 `7z`；支持 `v*-beta.*` 自动标记 Pre-release 并在正式版发布时自动清理旧 Beta。

## v1.4.0

### WinUI 3 Fluent Design 视觉与可读性全面升级
- **Segoe Fluent Icons 图标与语义徽章体系**：工作台 4 块引擎状态卡、缓存页顶部 3 联 KPI 仪表盘、所有导航项与操作按钮全面引入原生 Segoe Fluent Icons 与彩色图标徽章（安装状态自动切换绿/琥珀语义色）。
- **原生 WinUI 3 `Expander` 与彩色状态胶囊**：使用原生平滑折叠 `Expander` 收纳高级排版与运行日志；游戏库卡片升级为彩色 `Mono` / `IL2CPP` / `x64` / `已汉化` 状态胶囊；设置页新增实体键帽风格快捷键速查卡（`ALT+0`、`ALT+T`、`ALT+R`）。

### 省心默认排版配置与毫秒级「仅保存配置」
- **图形化 XUnity 排版微调 + 一键场景预设**：内置「省心默认」「视觉小说 / Galgame」「3D / RPG 通用」预设，默认开启 `ForceUIResizing=True`、`ForceSplitTextAfterCharacters=28`、`ResizeUILineSpacingScale=0.85` 与 `TextGetterCompatibilityMode=True`，开箱解决中文不换行与溢出问题。
- **自动回读配置与「仅保存配置」**：识别已汉化游戏时自动回读现有 `Config.ini` 填充界面；调完参数点击「仅保存配置」毫秒级写入游戏目录（无需重新下载），进游戏按 `ALT+R` 立即热重载生效。
- **自定义 AI / 桥接低延迟通道**：新增 `CustomTranslate` 选项与自定义 URL 输入框，配置后自动开启 `EnableShortDelay=True` 与 `DisableSpamChecks=True`，绕开免费接口限流与延迟。

## v1.3.0

### 全自动决策引擎升级
- **MelonLoader 共存兼容**：自动检测已安装 MelonLoader 的游戏并改用 `XUnity.AutoTranslator-MelonMod(-IL2CPP)`，避免与 BepInEx 冲突；卸载时仅清理 XUnity 而不误删用户其他 Mod。
- **Unity 2022+ / Unity 6 IL2CPP 自动拉取 Bleeding Edge**：自动从 `builds.bepinex.dev` 拉取最新 `BepInEx 6 Bleeding Edge` 构建，失败时优雅回退至 GitHub 预发布版。
- **老版 Unity 4.x 汉化渲染与 TLS 1.2 自动适配**：针对 Unity 4.x 自动切换 `ReiPatcher` + `GoogleTranslateCompat`（FullNET 解决旧 Mono 2.0 无法 TLS 1.2 握手问题），并修复误写 Unity 5 专有 `OverrideFont` 导致文本不显示与 `ALT+0` 面板一闪而过的 Bug。
- **TextMeshPro 组件自动检测**：自动识别游戏是否使用 `Unity.TextMeshPro` 并在界面给出针对性的中文字体回退提示。

### 界面布局与更新清理修复
- **修复多页布局偏移与右侧按钮裁切 Bug**：所有 `ScrollViewer` 禁用横向滚动并移除导致居中偏移的 `MaxWidth` 限制，为缓存池与游戏库标题栏补齐 `ColumnDefinitions`，任意窗口宽度下均完整自适应。
- **自更新零残留清理**：更新下载与解压全程限制在程序目录 `.\cache\_update\`（绝不写入 C 盘），替换时自动清理 `app\` 与 `native\` 废弃旧文件（保留 `cache\` 与 `data\`），且新版重启后启动阶段会自动兜底清除 `.\cache\_update\`。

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
