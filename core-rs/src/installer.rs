use crate::cache::{get_or_download_zip, load_releases_metadata, save_releases_metadata};
use crate::detector::{detect_unity_game, GameInfo};
use crate::github::{apply_mirror, build_download_client, check_github_updates, UpdateInfo};
use crate::ini::{deserialize_null_default, write_translator_ini, IniEntry};
use crate::progress::{self, download_bytes_with_progress};
use crate::tmp_font::maybe_install_tmp_fallback_font;
use serde::Deserialize;
use std::fs::{self, File};
use std::io::{Cursor, Write};
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use zip::ZipArchive;

pub use crate::ini::read_game_config;

#[cfg(windows)]
use std::os::windows::process::CommandExt;

#[cfg(windows)]
const CREATE_NO_WINDOW: u32 = 0x08000000;

#[derive(Deserialize)]
pub struct InstallConfig {
    pub game_dir: String,
    pub endpoint: String,
    pub from_lang: String,
    pub target_lang: String,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub mirror_prefix: String,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub fallback_tmp_font: String,
    #[serde(default = "default_true")]
    pub auto_install_tmp_font: bool,
    #[serde(default)]
    pub force_reinstall_bepinex: bool,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub cache_dir: String,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub loader_mode: String,
    #[serde(default = "default_true")]
    pub force_ui_resizing: bool,
    #[serde(default = "default_split_chars")]
    pub force_split_chars: u32,
    #[serde(default = "default_line_spacing", deserialize_with = "deserialize_null_default")]
    pub line_spacing_scale: String,
    #[serde(default = "default_true")]
    pub text_getter_compat: bool,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub custom_endpoint_url: String,
    #[serde(default = "default_true")]
    pub enable_batching: bool,
    #[serde(default = "default_max_chars")]
    pub max_chars_per_translation: u32,
    #[serde(default = "default_true")]
    pub ignore_whitespace_in_dialogue: bool,
    #[serde(default = "default_min_dialogue_chars")]
    pub min_dialogue_chars: u32,
    #[serde(default = "default_true")]
    pub reload_translations_on_file_change: bool,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub override_font: String,
    #[serde(default = "default_true")]
    pub enable_ugui: bool,
    #[serde(default = "default_true")]
    pub enable_ngui: bool,
    #[serde(default = "default_true")]
    pub enable_tmp: bool,
    #[serde(default = "default_true")]
    pub enable_imgui: bool,
    #[serde(default = "default_true")]
    pub enable_text_mesh: bool,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub deepl_auth_key: String,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub baidu_app_id: String,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub baidu_app_secret: String,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub google_api_key: String,
    #[serde(default, deserialize_with = "deserialize_null_default")]
    pub extra_ini_entries: Vec<IniEntry>,
}

#[derive(Deserialize)]
pub struct UninstallConfig {
    pub game_dir: String,
    #[serde(default = "default_true")]
    pub backup_translations: bool,
}

fn default_true() -> bool {
    true
}

fn default_split_chars() -> u32 {
    28
}

fn default_line_spacing() -> String {
    "0.85".to_string()
}

fn default_max_chars() -> u32 {
    400
}

fn default_min_dialogue_chars() -> u32 {
    20
}

pub fn install_and_configure(mut cfg: InstallConfig) -> Result<String, String> {
    progress::reset_cancel();
    progress::report("正在识别 Unity 游戏目录...", 0, 0, 0);

    let info = detect_unity_game(&cfg.game_dir)?;
    if info.backend == "NotUnity" {
        return Err("未检测到 Unity 游戏特征文件（缺少 GameAssembly.dll 或 *_Data/Managed 目录）".into());
    }

    let mode = cfg.loader_mode.trim().to_lowercase();
    let effective_loader = match mode.as_str() {
        "reipatcher" => {
            if info.backend == "IL2CPP" {
                return Err("IL2CPP 游戏不支持 ReiPatcher，请选择“自动选择”或“BepInEx”模式。".into());
            }
            "ReiPatcher"
        }
        "melonmod" => {
            if !info.has_melonloader {
                return Err("未在游戏目录检测到 MelonLoader，请先安装 MelonLoader 或切换为“自动选择”。".into());
            }
            "MelonMod"
        }
        "bepinex" => {
            if info.backend == "IL2CPP" && info.recommended_loader == "BepInEx6BE" {
                "BepInEx6BE"
            } else {
                "BepInEx"
            }
        }
        _ => info.recommended_loader.as_str(),
    };

    let cache_root_buf = if cfg.cache_dir.trim().is_empty() {
        None
    } else {
        Some(PathBuf::from(cfg.cache_dir.trim()))
    };
    let cache_root_opt = cache_root_buf.as_deref();

    progress::check_cancelled()?;
    progress::report("正在获取 BepInEx 与 XUnity 版本信息...", 0, 0, 0);
    let mut offline_fallback_used = false;
    let updates = match check_github_updates() {
        Ok(u) => {
            if let Some(cache_root) = cache_root_opt {
                save_releases_metadata(cache_root, &u);
            }
            u
        }
        Err(net_err) => {
            if let Some(cached) = cache_root_opt.and_then(load_releases_metadata) {
                offline_fallback_used = true;
                cached
            } else {
                return Err(net_err);
            }
        }
    };

    let client = build_download_client()?;
    let game_root_buf = PathBuf::from(&cfg.game_dir);
    let game_root = game_root_buf.as_path();

    if effective_loader == "ReiPatcher" {
        return install_reipatcher_mode(
            &cfg,
            &info,
            &updates,
            &client,
            cache_root_opt,
            game_root,
            offline_fallback_used,
        );
    }

    if effective_loader == "MelonMod" {
        return install_melonmod_mode(
            &mut cfg,
            &info,
            &updates,
            &client,
            cache_root_opt,
            game_root,
            offline_fallback_used,
        );
    }

    if info.has_reipatcher {
        progress::report("检测到旧版 ReiPatcher，正在清理以避免冲突...", 0, 0, 0);
        let _ = remove_reipatcher_files(game_root, info.data_dir_name.as_deref());
    }

    let mut steps_summary: Vec<String> = Vec::new();

    // 1. 部署 BepInEx
    if !info.has_bepinex || cfg.force_reinstall_bepinex {
        let (bep_label, bep_url) = if info.backend == "Mono" {
            let url = if info.arch == "x86" {
                &updates.bepinex5_x86_url
            } else {
                &updates.bepinex5_x64_url
            };
            if url.is_empty() {
                return Err("未在 GitHub Releases 中匹配到对应架构的 BepInEx 5 压缩包".into());
            }
            (format!("BepInEx {}", updates.bepinex5_version), url.as_str())
        } else {
            let be_url = if info.arch == "x86" {
                &updates.bepinex6_be_il2cpp_x86_url
            } else {
                &updates.bepinex6_be_il2cpp_x64_url
            };
            let pre_url = if info.arch == "x86" {
                &updates.bepinex6_il2cpp_x86_url
            } else {
                &updates.bepinex6_il2cpp_x64_url
            };

            if effective_loader == "BepInEx6BE" && !be_url.is_empty() {
                (
                    format!("BepInEx {} (IL2CPP BE)", updates.bepinex6_be_version),
                    be_url.as_str(),
                )
            } else if !pre_url.is_empty() {
                (
                    format!("BepInEx {} (IL2CPP)", updates.bepinex6_il2cpp_version),
                    pre_url.as_str(),
                )
            } else if !be_url.is_empty() {
                (
                    format!("BepInEx {} (IL2CPP BE)", updates.bepinex6_be_version),
                    be_url.as_str(),
                )
            } else {
                return Err(
                    "检测到 IL2CPP 游戏且未能自动匹配 BepInEx 6 压缩包：请先从 builds.bepinex.dev 下载 BepInEx 6 IL2CPP 解压至游戏目录，再重新点击部署。"
                        .into(),
                );
            }
        };

        let effective_mirror = if bep_url.contains("builds.bepinex.dev") {
            ""
        } else {
            cfg.mirror_prefix.as_str()
        };
        let hit = install_package(&client, bep_url, effective_mirror, cache_root_opt, game_root)?;
        steps_summary.push(format!(
            "{} ({})",
            bep_label,
            if hit { "本地缓存秒装" } else { "新下载并已缓存" }
        ));
    } else {
        steps_summary.push("保留现有 BepInEx".into());
    }

    // 2. 部署 XUnity.AutoTranslator
    let xunity_url = if info.backend == "IL2CPP" {
        &updates.xunity_il2cpp_url
    } else {
        &updates.xunity_mono_url
    };
    if xunity_url.is_empty() {
        return Err("未在 GitHub Releases 中匹配到对应版本的 XUnity.AutoTranslator".into());
    }
    let xunity_hit = install_package(
        &client,
        xunity_url,
        &cfg.mirror_prefix,
        cache_root_opt,
        game_root,
    )?;
    steps_summary.push(format!(
        "XUnity.AutoTranslator {} ({})",
        updates.xunity_version,
        if xunity_hit { "本地缓存秒装" } else { "新下载并已缓存" }
    ));

    // 2.5 自动部署适配版本的 TMP 中文回退字体
    if let Some(tmp_note) = maybe_install_tmp_fallback_font(
        &client,
        &updates,
        &mut cfg,
        &info,
        cache_root_opt,
        game_root,
    ) {
        steps_summary.push(tmp_note);
    }

    // 3. 无损写入 AutoTranslatorConfig.ini
    let config_dir = game_root.join("BepInEx").join("config");
    fs::create_dir_all(&config_dir).map_err(|e| format!("创建配置目录失败: {}", e))?;
    let ini_path = config_dir.join("AutoTranslatorConfig.ini");
    write_translator_ini(&ini_path, &cfg, &info)?;

    let mut notes = Vec::new();
    if offline_fallback_used {
        notes.push("注：当前无法连接 GitHub，已自动使用本地缓存完成离线部署。");
    }
    if info.backend == "IL2CPP" {
        notes.push("提示：IL2CPP 游戏首次启动需要生成程序集缓存，请耐心等待 1~2 分钟。");
    }
    if info.recommended_loader == "ReiPatcher" {
        notes.push("提示：当前为 Unity 4.x 老引擎，如 BepInEx 启动异常请改用“自动选择”或“ReiPatcher”。");
    }

    let extra = if notes.is_empty() {
        String::new()
    } else {
        format!("\n{}", notes.join("\n"))
    };

    Ok(format!(
        "部署完成 ({}/{})：{}\n配置文件: {}{}",
        info.backend,
        info.arch,
        steps_summary.join(" + "),
        ini_path.display(),
        extra
    ))
}

fn install_reipatcher_mode(
    cfg: &InstallConfig,
    info: &GameInfo,
    updates: &UpdateInfo,
    client: &reqwest::blocking::Client,
    cache_root_opt: Option<&Path>,
    game_root: &Path,
    offline_fallback_used: bool,
) -> Result<String, String> {
    if updates.xunity_reipatcher_url.is_empty() {
        return Err("未在 GitHub Releases 中匹配到 XUnity.AutoTranslator-ReiPatcher 压缩包，请先点击“查插件新版”刷新缓存。".into());
    }

    if info.has_bepinex || game_root.join("BepInEx").is_dir() {
        progress::report("正在清理冲突的 BepInEx 文件...", 0, 0, 0);
        remove_bepinex_files(game_root)?;
    }

    if let Some(ref data_name) = info.data_dir_name {
        let orig_dll = game_root.join(data_name).join("Managed").join("UnityEngine.dll");
        let backup_dir = game_root.join("UniLex_Original_Backup");
        let backup_dll = backup_dir.join("UnityEngine.dll");
        if orig_dll.is_file() && !backup_dll.is_file() {
            let _ = fs::create_dir_all(&backup_dir);
            let _ = fs::copy(&orig_dll, &backup_dll);
        }
    }

    let rp_hit = install_package(
        client,
        &updates.xunity_reipatcher_url,
        &cfg.mirror_prefix,
        cache_root_opt,
        game_root,
    )?;

    progress::check_cancelled()?;
    progress::report("正在运行 ReiPatcher 初始化程序...", 0, 0, 0);
    let setup_exe = game_root.join("SetupReiPatcherAndAutoTranslator.exe");
    if !setup_exe.is_file() {
        return Err("解压后未找到 SetupReiPatcherAndAutoTranslator.exe".into());
    }

    let mut cmd = Command::new(&setup_exe);
    cmd.current_dir(game_root)
        .stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped());
    #[cfg(windows)]
    cmd.creation_flags(CREATE_NO_WINDOW);

    let mut child = cmd
        .spawn()
        .map_err(|e| format!("启动 SetupReiPatcherAndAutoTranslator.exe 失败: {}", e))?;

    if let Some(mut stdin) = child.stdin.take() {
        let _ = stdin.write_all(b"\r\n");
    }
    let output = child
        .wait_with_output()
        .map_err(|e| format!("等待 ReiPatcher 初始化完成失败: {}", e))?;

    let stdout = String::from_utf8_lossy(&output.stdout);
    let rp_exe = game_root.join("ReiPatcher").join("ReiPatcher.exe");
    if !rp_exe.is_file() && !stdout.contains("Setup completed") {
        let stderr = String::from_utf8_lossy(&output.stderr);
        return Err(format!(
            "ReiPatcher 初始化未生成预期文件。\n输出: {}\n错误: {}",
            stdout.trim(),
            stderr.trim()
        ));
    }

    progress::report("正在写入 AutoTranslator\\Config.ini...", 0, 0, 0);
    let at_dir = game_root.join("AutoTranslator");
    fs::create_dir_all(&at_dir).map_err(|e| format!("创建 AutoTranslator 目录失败: {}", e))?;
    let ini_path = at_dir.join("Config.ini");
    write_translator_ini(&ini_path, cfg, info)?;

    let ver_note = info
        .unity_version
        .as_deref()
        .map(|v| format!("Unity {}", v))
        .unwrap_or_else(|| "Mono".to_string());

    let offline_note = if offline_fallback_used {
        "\n注：当前无法连接 GitHub，已自动使用本地缓存完成离线部署。"
    } else {
        ""
    };

    Ok(format!(
        "部署完成 (ReiPatcher 老引擎兼容模式 · {} / {})：XUnity.AutoTranslator {} ({})\n配置文件: {}\n点击「启动游戏」即可自动注入补丁并开始体验汉化！{}",
        ver_note,
        info.arch,
        updates.xunity_version,
        if rp_hit { "本地缓存秒装" } else { "新下载并已缓存" },
        ini_path.display(),
        offline_note
    ))
}

fn install_melonmod_mode(
    cfg: &mut InstallConfig,
    info: &GameInfo,
    updates: &UpdateInfo,
    client: &reqwest::blocking::Client,
    cache_root_opt: Option<&Path>,
    game_root: &Path,
    offline_fallback_used: bool,
) -> Result<String, String> {
    let melon_url = if info.backend == "IL2CPP" {
        &updates.xunity_melon_il2cpp_url
    } else {
        &updates.xunity_melon_url
    };
    if melon_url.is_empty() {
        return Err("未在 GitHub Releases 中匹配到对应版本的 XUnity.AutoTranslator-MelonMod 压缩包。".into());
    }

    let hit = install_package(client, melon_url, &cfg.mirror_prefix, cache_root_opt, game_root)?;

    let tmp_suffix = maybe_install_tmp_fallback_font(
        client,
        updates,
        cfg,
        info,
        cache_root_opt,
        game_root,
    )
    .map(|n| format!(" + {}", n))
    .unwrap_or_default();

    let at_dir = game_root.join("AutoTranslator");
    fs::create_dir_all(&at_dir).map_err(|e| format!("创建 AutoTranslator 目录失败: {}", e))?;
    let ini_path = at_dir.join("Config.ini");
    write_translator_ini(&ini_path, cfg, info)?;

    let offline_note = if offline_fallback_used {
        "\n注：当前无法连接 GitHub，已自动使用本地缓存完成离线部署。"
    } else {
        ""
    };

    Ok(format!(
        "部署完成 (MelonLoader 兼容模式 · {}/{})：XUnity.AutoTranslator-MelonMod {} ({}){}\n配置文件: {}{}",
        info.backend,
        info.arch,
        updates.xunity_version,
        if hit { "本地缓存秒装" } else { "新下载并已缓存" },
        tmp_suffix,
        ini_path.display(),
        offline_note
    ))
}

/// 仅更新游戏目录中的 AutoTranslator INI 配置（不重新下载插件），保存后在游戏内按 ALT+R 热重载即可生效
pub fn save_config_only(cfg: InstallConfig) -> Result<String, String> {
    let info = detect_unity_game(&cfg.game_dir)?;
    if info.backend == "NotUnity" {
        return Err("未检测到 Unity 游戏特征文件".into());
    }

    let game_root = Path::new(&cfg.game_dir);
    let ini_path = if let Some(ref existing) = info.config_path {
        PathBuf::from(existing)
    } else if info.has_reipatcher || info.has_melonloader {
        let dir = game_root.join("AutoTranslator");
        fs::create_dir_all(&dir).map_err(|e| format!("创建配置目录失败: {}", e))?;
        dir.join("Config.ini")
    } else if info.has_bepinex {
        let dir = game_root.join("BepInEx").join("config");
        fs::create_dir_all(&dir).map_err(|e| format!("创建配置目录失败: {}", e))?;
        dir.join("AutoTranslatorConfig.ini")
    } else {
        return Err("尚未在此游戏目录部署汉化插件，请先点击“一键部署 / 更新汉化”。".into());
    };

    write_translator_ini(&ini_path, &cfg, &info)?;
    Ok(format!(
        "配置已保存至: {}\n提示：若游戏正在运行，按 ALT + R 即可热重载生效！",
        ini_path.display()
    ))
}

fn install_package(
    client: &reqwest::blocking::Client,
    original_url: &str,
    mirror_prefix: &str,
    cache_root: Option<&Path>,
    dest: &Path,
) -> Result<bool, String> {
    if let Some(cache_dir) = cache_root {
        let (zip_path, from_cache) =
            get_or_download_zip(client, original_url, mirror_prefix, cache_dir)?;
        extract_zip_file(&zip_path, dest)?;
        Ok(from_cache)
    } else {
        download_and_extract_memory(client, &apply_mirror(original_url, mirror_prefix), dest)?;
        Ok(false)
    }
}

fn remove_bepinex_files(root: &Path) -> Result<Vec<String>, String> {
    let targets = [
        "BepInEx",
        "winhttp.dll",
        "doorstop_config.ini",
        ".doorstop_version",
        "libdoorstop.dll",
    ];
    let mut removed = Vec::new();
    for item in targets {
        let p = root.join(item);
        if p.is_dir() {
            fs::remove_dir_all(&p).map_err(|e| format!("删除目录 {} 失败: {}", item, e))?;
            removed.push(item.to_string());
        } else if p.is_file() {
            fs::remove_file(&p).map_err(|e| format!("删除文件 {} 失败: {}", item, e))?;
            removed.push(item.to_string());
        }
    }
    Ok(removed)
}

fn remove_reipatcher_files(root: &Path, data_dir_name: Option<&str>) -> Result<Vec<String>, String> {
    let mut removed = Vec::new();
    for item in [
        "ReiPatcher",
        "AutoTranslator",
        "SetupReiPatcherAndAutoTranslator.exe",
    ] {
        let p = root.join(item);
        if p.is_dir() {
            fs::remove_dir_all(&p).map_err(|e| format!("删除目录 {} 失败: {}", item, e))?;
            removed.push(item.to_string());
        } else if p.is_file() {
            fs::remove_file(&p).map_err(|e| format!("删除文件 {} 失败: {}", item, e))?;
            removed.push(item.to_string());
        }
    }

    if let Ok(entries) = fs::read_dir(root) {
        for entry in entries.flatten() {
            let name = entry.file_name().to_string_lossy().to_string();
            if name.to_lowercase().ends_with("(patch and run).lnk") {
                let _ = fs::remove_file(entry.path());
                removed.push(name);
            }
        }
    }

    if let Some(data_name) = data_dir_name {
        let managed = root.join(data_name).join("Managed");
        let backup_dll = root.join("UniLex_Original_Backup").join("UnityEngine.dll");
        let target_dll = managed.join("UnityEngine.dll");
        if backup_dll.is_file() && managed.is_dir() {
            if fs::copy(&backup_dll, &target_dll).is_ok() {
                removed.push("已还原原版 UnityEngine.dll".into());
            }
        }
        let injected = [
            "ExIni.dll",
            "0Harmony.dll",
            "Mono.Cecil.dll",
            "MonoMod.RuntimeDetour.dll",
            "MonoMod.Utils.dll",
            "XUnity.Common.dll",
            "XUnity.ResourceRedirector.dll",
            "XUnity.AutoTranslator.Plugin.Core.dll",
            "XUnity.AutoTranslator.Plugin.ExtProtocol.dll",
        ];
        for item in injected {
            let p = managed.join(item);
            if p.is_dir() {
                let _ = fs::remove_dir_all(&p);
            } else if p.is_file() {
                let _ = fs::remove_file(&p);
            }
        }
    }

    Ok(removed)
}

pub fn uninstall_l10n(cfg: UninstallConfig) -> Result<String, String> {
    let trimmed = cfg.game_dir.trim();
    if trimmed.is_empty() {
        return Err("请先指定游戏目录".into());
    }
    let root = Path::new(trimmed);
    if !root.is_dir() {
        return Err("指定的路径不是有效文件夹".into());
    }

    let info = detect_unity_game(trimmed).ok();

    let mut backup_notes = Vec::new();
    if cfg.backup_translations {
        let backup_dir = root.join("UniLex_Translation_Backup");
        for trans_dir in [
            root.join("BepInEx").join("Translation"),
            root.join("AutoTranslator").join("Translation"),
            root.join("UserData").join("AutoTranslator").join("Translation"),
        ] {
            if trans_dir.is_dir() {
                copy_dir_recursive(&trans_dir, &backup_dir)
                    .map_err(|e| format!("备份译文目录失败: {}", e))?;
                backup_notes.push(format!("已自动备份原有译文至: {}", backup_dir.display()));
            }
        }
    }

    let mut removed = remove_bepinex_files(root)?;
    let rp_removed = remove_reipatcher_files(
        root,
        info.as_ref().and_then(|i| i.data_dir_name.as_deref()),
    )?;
    removed.extend(rp_removed);

    let mods_dir = root.join("Mods");
    if mods_dir.is_dir() {
        for item in [
            "XUnity.AutoTranslator",
            "XUnity.AutoTranslator.Plugin.Core.dll",
            "XUnity.AutoTranslator.Plugin.Core.Il2Cpp.dll",
            "XUnity.ResourceRedirector.dll",
        ] {
            let p = mods_dir.join(item);
            if p.is_dir() {
                let _ = fs::remove_dir_all(&p);
                removed.push(format!("Mods/{}", item));
            } else if p.is_file() {
                let _ = fs::remove_file(&p);
                removed.push(format!("Mods/{}", item));
            }
        }
    }

    let backup_note = if backup_notes.is_empty() {
        String::new()
    } else {
        format!("\n{}", backup_notes.join("\n"))
    };

    if removed.is_empty() {
        Ok("该目录未发现 BepInEx / ReiPatcher / XUnity 汉化文件，无需清理。".into())
    } else {
        Ok(format!(
            "已清理汉化文件 ({})，游戏已还原。{}",
            removed.join(", "),
            backup_note
        ))
    }
}

fn extract_zip_file(zip_path: &Path, dest: &Path) -> Result<(), String> {
    let name = zip_path
        .file_name()
        .unwrap_or_default()
        .to_string_lossy()
        .to_string();
    let file = File::open(zip_path).map_err(|e| format!("打开缓存 ZIP 失败: {}", e))?;
    let mut archive =
        ZipArchive::new(file).map_err(|e| format!("无效的 ZIP 压缩包: {}", e))?;
    extract_archive(&mut archive, dest, &name)
}

fn download_and_extract_memory(
    client: &reqwest::blocking::Client,
    url: &str,
    dest: &Path,
) -> Result<(), String> {
    let bytes = download_bytes_with_progress(client, url, "插件压缩包")?;
    let mut archive =
        ZipArchive::new(Cursor::new(bytes)).map_err(|e| format!("无效的 ZIP 压缩包: {}", e))?;
    extract_archive(&mut archive, dest, "插件压缩包")
}

fn extract_archive<R: std::io::Read + std::io::Seek>(
    archive: &mut ZipArchive<R>,
    dest: &Path,
    label: &str,
) -> Result<(), String> {
    let total = archive.len() as u64;
    let stage = format!("正在解压 {}", label);
    for i in 0..archive.len() {
        progress::check_cancelled()?;
        if i % 4 == 0 || i + 1 == archive.len() {
            progress::report(&stage, (i + 1) as u64, total, 0);
        }
        let mut file = archive.by_index(i).map_err(|e| e.to_string())?;
        let outpath = match file.enclosed_name() {
            Some(path) => dest.join(path),
            None => continue,
        };
        if file.is_dir() {
            fs::create_dir_all(&outpath).map_err(|e| e.to_string())?;
        } else {
            if let Some(p) = outpath.parent() {
                fs::create_dir_all(p).map_err(|e| e.to_string())?;
            }
            let mut outfile = File::create(&outpath)
                .map_err(|e| format!("写入文件 {} 失败: {}", outpath.display(), e))?;
            std::io::copy(&mut file, &mut outfile)
                .map_err(|e| format!("解压文件 {} 失败: {}", outpath.display(), e))?;
        }
    }
    Ok(())
}

fn copy_dir_recursive(src: &Path, dst: &Path) -> Result<(), String> {
    fs::create_dir_all(dst).map_err(|e| e.to_string())?;
    for entry in fs::read_dir(src).map_err(|e| e.to_string())? {
        let entry = entry.map_err(|e| e.to_string())?;
        let ty = entry.file_type().map_err(|e| e.to_string())?;
        let dst_path = dst.join(entry.file_name());
        if ty.is_dir() {
            copy_dir_recursive(&entry.path(), &dst_path)?;
        } else {
            fs::copy(entry.path(), &dst_path).map_err(|e| e.to_string())?;
        }
    }
    Ok(())
}
