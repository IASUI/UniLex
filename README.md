<div align="center">

<img src="app-winui3/Assets/UniLex.png" alt="UniLex Logo" width="112" height="112" />

# UniLex · 译典

**现代 Windows 11 原生 Unity 游戏一键汉化部署与配置工具**

基于 **WinUI 3 (.NET 8)** 视觉层与 **Rust (`cdylib`)** 原生内核构建 · 绿色便携 · 零系统盘污染

[![Release](https://img.shields.io/github/v/release/IASUI/UniLex?style=flat-square&color=3B82F6&label=最新版本)](https://github.com/IASUI/UniLex/releases/latest)
[![Downloads](https://img.shields.io/github/downloads/IASUI/UniLex/total?style=flat-square&color=10B981&label=总下载量)](https://github.com/IASUI/UniLex/releases)
[![Build](https://img.shields.io/github/actions/workflow/status/IASUI/UniLex/release.yml?branch=main&style=flat-square&label=构建状态)](https://github.com/IASUI/UniLex/actions)
[![Platform](https://img.shields.io/badge/平台-Windows%2010%2F11%20x64-06B6D4?style=flat-square)](#下载与安装)
[![License](https://img.shields.io/github/license/IASUI/UniLex?style=flat-square&color=8B5CF6&label=开源协议)](LICENSE)

[快速下载](#下载与安装) · [界面预览](#界面预览) · [使用指南](#快速上手) · [两级配置说明](#两级配置机制) · [常见问题](#常见问题-faq) · [开源致谢](#上游项目与开源致谢)

</div>

---

## ✨ 为什么选择 UniLex？

手动给 Unity 游戏装汉化插件常常要反复排查 **Mono / IL2CPP**、**x86 / x64**、**Unity 4.x / 5.x / 2022 / Unity 6**、**BepInEx 5 / 6 Bleeding Edge / ReiPatcher / MelonLoader 共存**，还要手动改几十行晦涩的 `Config.ini`。

**UniLex** 把整套流程收敛成「拖入目录 → 一键部署」：

| 特性 | 说明 |
| :--- | :--- |
| **🧠 全自动引擎与加载器决策** | 直接解析 PE 头与 `mainData` / `globalgamemanagers` / `data.unity3d` 读取精确 Unity 版本、架构与后端，自动匹配 **BepInEx 5**、**BepInEx 6 IL2CPP Bleeding Edge**、**ReiPatcher**（Unity 4.x 兼容）或 **MelonMod**（MelonLoader 共存），并检测 TextMeshPro 组件。 |
| **🎨 原生 WinUI 3 Fluent 体验** | Mica 云母材质与自适应标题栏，随系统浅色/深色主题自动同步；三段式固定工作台（顶栏状态条 + 均衡双栏 + 常驻底栏），零滚动即可完成所有常用操作。 |
| **⚙️ 两级配置与气泡说明** | 明确区分**全局默认模板**与**单游戏独立覆盖**，互不串台；常用设置提供 `ⓘ` 悬停/点击气泡说明，专家模式支持关键词搜索并无损编辑全部 100+ 项 `Config.ini` 键值。 |
| **📦 双模式规范数据目录** | **标准安装版**遵循 Windows 规范将配置存于 `%APPDATA%\UniLex`（换目录重装不丢数据）、缓存存于 `%LOCALAPPDATA%\UniLex\Cache`，卸载时可选一键彻底清理做到零残留；**绿色便携版**自带 `.portable` 标记，所有数据与缓存自包含在程序目录内。 |
| **🌐 代理友好与无 API 限流** | Rust HTTP 内核自动读取 Windows 系统代理（Clash / v2rayN 等），通过无速率限制的 GitHub 网页通道检测更新，内置分块进度/网速/取消与 `ghfast.top` 镜像加速。 |
| **🛡️ 无损修改与安全还原** | INI 写入采用无损合并保留原有注释与自定义键；ReiPatcher 自动备份原版 `UnityEngine.dll`；卸载前支持自动备份译文目录。 |

---

## 🖼️ 界面预览

> 截图均在 Windows 11 深色 Mica 模式下实机采集，浅色模式同样自动适配原生标题栏与配色。

| 汉化工作台（三段式一屏全览） | XUnity 参数配置（4 分类标签页 + 两级配置） |
| :---: | :---: |
| ![汉化工作台](docs/screenshots/workbench.png) | ![XUnity 参数配置](docs/screenshots/config.png) |

| 设置与关于（主题、镜像、更新通道与快捷键速查） |
| :---: |
| ![设置与关于](docs/screenshots/settings.png) |

---

## 📥 下载与安装

前往 [**GitHub Releases**](https://github.com/IASUI/UniLex/releases/latest) 按需选择任意一种安装包（Windows 10 1809+ / Windows 11 x64）：

| 发行版本 | 文件名 | 大小 | 运行库要求 | 适用人群 |
| :--- | :--- | :---: | :--- | :--- |
| **标准安装版（推荐）** | `UniLex-Setup-win-x64.exe` | ~9 MB | **自动检测并按需在线补装** | 大多数用户，免管理员安装、已装运行库自动跳过 |
| **零依赖独立绿色版** | `UniLex-Standalone-win-x64.zip` | ~60 MB | **无需任何系统运行库** | 干净系统、U 盘便携、希望解压双击直接跑的用户 |
| **精简绿色版** | `UniLex-Portable-win-x64.zip` | ~12 MB | 需已装 [.NET 8 Desktop](https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe) + [WinAppRuntime 1.7](https://aka.ms/windowsappsdk/1.7/latest/windowsappruntimeinstall-x64.exe) | 已有运行库的极简便携用户（缺库启动时会有中文引导） |

---

## 🚀 快速上手

### 三步完成游戏汉化
1. **选择或拖入游戏**：直接把 Unity 游戏根目录（或主 `.exe`）拖进 UniLex 窗口，顶部状态条会立即显示 Unity 版本、后端、架构与推荐加载器。
2. **确认语言与预设**：选择游戏原文语言（如 `ja` / `en`）与场景预设（`省心默认` / `Galgame` / `3D/RPG`）。
3. **点击「一键部署 / 更新汉化」**：等待自动部署完成，直接点击右侧「启动游戏」即可体验实时汉化。

### 游戏内常用快捷键（XUnity.AutoTranslator）

| 快捷键 | 功能说明 |
| :---: | :--- |
| `ALT` + `0` | 呼出或隐藏游戏内实时翻译控制面板 |
| `ALT` + `T` | 一键切换原文 / 译文对照 |
| `ALT` + `R` | 在 UniLex 点「仅保存配置」或人工润色译文后，**无需重启游戏直接热重载** |

---

## 🧩 两级配置机制

UniLex 将配置清晰拆分为两层，彻底避免改一个游戏影响其他游戏：

- **全局默认模板**（保存在程序目录 `.\data\settings.json`）
  - 任何**尚未部署汉化的新游戏**，首次拖入时会自动套用这套模板；
  - 可在「XUnity 参数配置」页顶部切换到 **全局默认模板** 进行编辑，或在调好某个游戏后点击 **「存为全局默认」**。
- **单游戏独立覆盖**（直接读写游戏目录的 `AutoTranslator\Config.ini` 或 `BepInEx\config\AutoTranslatorConfig.ini`）
  - 打开已部署的游戏时自动回读该游戏自己的 INI，点击 **「保存到当前游戏」** 或工作台 **「仅保存配置」** 只会修改这一款游戏，绝不污染全局默认。

---

## 📂 目录结构与技术架构

```text
UniLex/
├── UniLex.exe                  # 零依赖 Rust 原生启动器（含运行库前置体检）
├── app/                        # WinUI 3 (.NET 8) 前端界面与 Fluent 资源
├── native/
│   └── unilex_core.dll         # Rust (cdylib) 原生内核（检测/下载/缓存/INI 无损合并）
├── cache/                      # （运行后生成）插件 ZIP 本地缓存池与离线元数据
└── data/                       # （运行后生成）全局默认模板与最近管理的游戏列表
```

- **UI 层 (`app-winui3/`)**：C# / .NET 8 + Microsoft.WindowsAppSDK 1.7 (WinUI 3)
- **原生内核 (`core-rs/`)**：Rust `cdylib`，通过 C ABI / `[LibraryImport]` 与界面层通信，负责 PE/Unity 头解析、HTTP 流式下载、ZIP 解压与 INI 无损合并
- **启动器 (`launcher-rs/`)**：纯 Win32 API 零额外依赖 Rust 二进制，负责无黑框启动与缺库中文引导

---

## ❓ 常见问题 (FAQ)

<details>
<summary><b>1. 为什么老游戏（Unity 4.x）会自动选 ReiPatcher 和 GoogleTranslateCompat？</b></summary>

Unity 4.x 时代的旧版 `mono.dll` 不兼容最新版 BepInEx 5.4.23（Doorstop 4 会直接闪退），且老 Mono 2.0 缺少 TLS 1.2 与动态系统字体 API。UniLex 检测到 Unity 4.x 后会自动切换为 `ReiPatcher` + `GoogleTranslateCompat`（通过 FullNET 通道完成 HTTPS 握手）并保护 `OverrideFont` 留空，避免文字消失或 `ALT+0` 面板一闪而过。
</details>

<details>
<summary><b>2. 翻译等待慢 / 免费接口限流怎么办？</b></summary>

免费公共接口（Google / Bing）由 XUnity 内置防刷屏冷却控制。如需极速低延迟翻译，可在「XUnity 参数配置 → 自定义 AI 桥接与付费接口密钥」中填入本地或云端 `CustomTranslate` 桥接地址，保存时 UniLex 会自动开启 `EnableShortDelay=True` 与 `DisableSpamChecks=True`。
</details>

<details>
<summary><b>3. 游戏中中文显示为方块「□□」怎么办？</b></summary>

UniLex 默认已开启 **「自动防 TMP 方块字」**：部署包含 TextMeshPro 的游戏时，工具会自动从 XUnity 官方 Release 下载并本地缓存 `TMP_Font_AssetBundles`（仅下载一次、全游戏复用），按游戏的精确 Unity 版本提取适配的中文 SDF 回退字体并自动写入 `FallbackFontTextMeshPro`。如需使用第三方自定义字体包，也可以在「XUnity 参数配置 → 自定义 TMP 字体」中手动指定。
</details>

<details>
<summary><b>4. 卸载汉化会丢失我已经翻译或润色好的文本吗？</b></summary>

不会。点击「卸载还原」时默认勾选自动备份，会将原有译文目录完整备份至游戏根目录的 `UniLex_Translation_Backup`；若使用过 ReiPatcher，还会自动还原最初备份的原版 `UnityEngine.dll`。
</details>

---

## 📌 版本号规范

本项目遵循 [**Semantic Versioning 2.0.0**](https://semver.org/lang/zh-CN/)（`主版本.次版本.修订号`）：
- **主版本 (`MAJOR`)**：不兼容的架构或配置格式变更
- **次版本 (`MINOR`)**：向后兼容的重大新功能（经本地真机实测验收后发布）
- **修订号 (`PATCH`)**：缺陷修复、性能优化与细节体验改进

完整变更记录见 [CHANGELOG.md](CHANGELOG.md)。

---

## 🙏 上游项目与开源致谢

UniLex 的能力建立在以下优秀开源项目与社区工具之上，向各位作者致敬：

### 核心汉化与注入框架
- [**XUnity.AutoTranslator**](https://github.com/bbepis/XUnity.AutoTranslator) by `bbepis` — 强大的 Unity 通用实时翻译插件（支持 BepInEx / ReiPatcher / MelonLoader）
- [**BepInEx**](https://github.com/BepInEx/BepInEx) & [**BepInEx Bleeding Edge**](https://builds.bepinex.dev/projects/bepinex_be) — Unity / .NET 游戏主流插件注入框架（Mono & IL2CPP）
- [**MelonLoader**](https://github.com/LavaGang/MelonLoader) — 通用 Unity Mod 加载器（UniLex 自动检测共存兼容）

### 开发框架与依赖库
- [**Windows App SDK / WinUI 3**](https://github.com/microsoft/WindowsAppSDK) — 微软现代 Windows 11 原生 UI 框架
- [**Rust**](https://www.rust-lang.org/) — 高性能内存安全原生内核
- [**reqwest**](https://github.com/seanmonstar/reqwest) · [**serde / serde_json**](https://github.com/serde-rs/serde) · [**zip-rs**](https://github.com/zip-rs/zip2) · [**winresource**](https://github.com/mxre/winres)
- [**Inno Setup**](https://jrsoftware.org/isinfo.php) — Windows 标准安装程序与运行库自动引导构建工具

---

## 📄 开源协议

本项目基于 [MIT License](LICENSE) 开源。
