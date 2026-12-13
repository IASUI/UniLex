# 参与贡献与源码构建指南

感谢你对 **UniLex · 译典** 的关注！

## 项目架构

```text
UniLex/
├── Cargo.toml                  # Rust Workspace（统一管理版本与编译配置）
├── core-rs/                    # Rust 原生内核 (cdylib)
│   └── src/
│       ├── lib.rs              # C ABI 导出与 Panic 边界防护
│       ├── detector.rs         # PE / Unity 引擎版本、TMP 与框架自动识别
│       ├── github.rs           # 无 API 限流更新查询、BepInEx BE 拉取与 SemVer 预发布比较
│       ├── cache.rs            # 程序目录内本地缓存池 (.\cache)
│       ├── ini.rs              # UTF-8 BOM 兼容解析与无损 INI 合并
│       ├── tmp_font.rs         # 官方 TMP_Font_AssetBundles (.7z/.zip) 按版本提取
│       ├── installer.rs        # BepInEx / ReiPatcher / MelonMod 部署与还原编排
│       └── progress.rs         # 流式下载进度回调与中断控制
├── launcher-rs/                # 纯 Win32 API 零依赖启动器（单实例激活 + 运行库体检）
├── app-winui3/                 # WinUI 3 (.NET 8) 前端
│   ├── Models/                 # 本地设置与游戏历史数据模型
│   ├── Services/               # 持久化存储与隔离自更新脚本服务
│   ├── NativeCore.cs           # Rust FFI 封装 ([LibraryImport])
│   ├── XUnityIniMetadata.cs    # 100+ XUnity Config.ini 键名中文说明词典
│   └── MainWindow.xaml(.cs)    # 三段式工作台、两级配置中心、缓存与设置页
└── installer/UniLex.iss        # Inno Setup 安装脚本（自动检测并补装运行库）
```

## 本地构建环境

- Windows 10 1809+ / Windows 11 x64
- [Rust Toolchain](https://rustup.rs/)（stable）
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)
- （可选）Inno Setup 6（用于打包 `UniLex-Setup-win-x64.exe`）

## 构建与测试命令

```powershell
# 1. 运行 Rust 单元测试并编译内核与启动器
cargo test --release -p unilex_core
cargo build --release --workspace

# 2. 发布 WinUI 3 前端（框架依赖版）
dotnet publish app-winui3/UniLex.csproj -c Release -r win-x64 -p:Platform=x64 -o dist/UniLex/app

# 3. 组装最终运行目录
New-Item -ItemType Directory -Path dist/UniLex/native -Force | Out-Null
Copy-Item target/release/UniLex.exe dist/UniLex/UniLex.exe -Force
Copy-Item target/release/unilex_core.dll dist/UniLex/native/unilex_core.dll -Force
```

## 分支与发版规范

- 遵循 [Semantic Versioning 2.0.0](https://semver.org/lang/zh-CN/)。
- 预发布测试版使用 `vX.Y.Z-beta.N` 标签（GitHub Actions 自动标为 Pre-release）；正式版推 `vX.Y.Z` 时自动清理旧 Beta 预发布版。
- 请勿在提交或截图中包含任何本地游戏路径、个人用户名或私有密钥。
