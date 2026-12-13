use crate::cache::{
    get_or_download_archive, get_or_download_zip, load_releases_metadata, save_releases_metadata,
};
use crate::detector::{detect_unity_game, parse_unity_major, GameInfo};
use crate::github::{apply_mirror, build_download_client, check_github_updates, UpdateInfo};
use crate::progress::{self, download_bytes_with_progress};
use serde::{Deserialize, Serialize};
use sevenz_rust::{Password, SevenZReader};
use std::collections::HashMap;
use std::fs::{self, File};
use std::io::{Cursor, Write};
use std::path::Path;
use std::process::{Command, Stdio};
use zip::ZipArchive;

#[cfg(windows)]
use std::os::windows::process::CommandExt;

#[cfg(windows)]
const CREATE_NO_WINDOW: u32 = 0x08000000;

#[derive(Serialize, Deserialize, Clone, Debug)]
pub struct IniEntry {
    pub section: String,
    pub key: String,
    pub value: String,
}

#[derive(Deserialize)]
pub struct InstallConfig {
    pub game_dir: String,
    pub endpoint: String,      // 例如 "GoogleTranslateV2" / "GoogleTranslateCompat" / "BingTranslate" / "CustomTranslate"
    pub from_lang: String,     // 例如 "en" / "ja" / "auto"
    pub target_lang: String,   // 例如 "zh-CN"
    #[serde(default)]
    pub mirror_prefix: String, // 可选 GitHub 加速前缀
    #[serde(default)]
    pub fallback_tmp_font: String,
    #[serde(default = "default_true")]
    pub auto_install_tmp_font: bool,
    #[serde(default)]
    pub force_reinstall_bepinex: bool,
    #[serde(default)]
    pub cache_dir: String,     // 程序目录下的本地缓存池路径（例如 <UniLexRoot>\cache）
    #[serde(default)]
    pub loader_mode: String,   // "auto" | "bepinex" | "reipatcher" | "melonmod"
    #[serde(default = "default_true")]
    pub force_ui_resizing: bool,
    #[serde(default = "default_split_chars")]
    pub force_split_chars: u32,
    #[serde(default = "default_line_spacing")]
    pub line_spacing_scale: String,
    #[serde(default = "default_true")]
    pub text_getter_compat: bool,
    #[serde(default)]
    pub custom_endpoint_url: String,
    // 进阶高频项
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
    #[serde(default)]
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
    #[serde(default)]
    pub deepl_auth_key: String,
    #[serde(default)]
    pub baidu_app_id: String,
    #[serde(default)]
    pub baidu_app_secret: String,
    #[serde(default)]
    pub google_api_key: String,
    // 用户在「完整 INI 键值编辑器」中显式修改过的附加项
    #[serde(default)]
    pub extra_ini_entries: Vec<IniEntry>,
}

#[derive(Serialize, Clone, Debug)]
pub struct GameIniConfig {
    pub config_path: String,
    pub endpoint: String,
    pub from_lang: String,
    pub target_lang: String,
    pub fallback_tmp_font: String,
    pub force_ui_resizing: bool,
    pub force_split_chars: u32,
    pub line_spacing_scale: String,
    pub text_getter_compat: bool,
    pub custom_endpoint_url: String,
    pub enable_batching: bool,
    pub max_chars_per_translation: u32,
    pub ignore_whitespace_in_dialogue: bool,
    pub min_dialogue_chars: u32,
    pub reload_translations_on_file_change: bool,
    pub override_font: String,
    pub enable_ugui: bool,
    pub enable_ngui: bool,
    pub enable_tmp: bool,
    pub enable_imgui: bool,
    pub enable_text_mesh: bool,
    pub deepl_auth_key: String,
    pub baidu_app_id: String,
    pub baidu_app_secret: String,
    pub google_api_key: String,
    pub all_entries: Vec<IniEntry>,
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

#[derive(Deserialize)]
pub struct UninstallConfig {
    pub game_dir: String,
    #[serde(default = "default_true")]
    pub backup_translations: bool,
}

fn default_true() -> bool {
    true
}

pub fn install_and_configure(mut cfg: InstallConfig) -> Result<String, String> {
    progress::reset_cancel();
    progress::report("正在识别 Unity 游戏目录...", 0, 0, 0);

    let info = detect_unity_game(&cfg.game_dir)?;
    if info.backend == "NotUnity" {
        return Err("未检测到 Unity 游戏特征文件（缺少 GameAssembly.dll 或 *_Data/Managed 目录）".into());
    }

    // 决定最终使用的加载器（MelonMod / ReiPatcher / BepInEx6BE / BepInEx）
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
        Some(std::path::PathBuf::from(cfg.cache_dir.trim()))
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
    let game_root_buf = std::path::PathBuf::from(&cfg.game_dir);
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

    // 切回 BepInEx 模式前，若目录存在冲突的 ReiPatcher，先自动清理并还原原版 UnityEngine.dll
    if info.has_reipatcher {
        progress::report("检测到旧版 ReiPatcher，正在清理以避免冲突...", 0, 0, 0);
        let _ = remove_reipatcher_files(game_root, info.data_dir_name.as_deref());
    }

    let mut steps_summary: Vec<String> = Vec::new();

    // 1. 部署 BepInEx（Mono 用 BepInEx 5；Unity 2022+/6 IL2CPP 优先用 Bleeding Edge，老 IL2CPP 用 pre.2）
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

        // builds.bepinex.dev 不走 GitHub 镜像前缀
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

    // 2. 部署 XUnity.AutoTranslator（优先命中本地缓存）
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
        if xunity_hit {
            "本地缓存秒装"
        } else {
            "新下载并已缓存"
        }
    ));

    // 2.5 若检测到 TextMeshPro 且用户开启自动安装 TMP 字体、未手填字体名，则自动匹配并部署中文回退字体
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

    // 3. 写入或无损合并 AutoTranslatorConfig.ini
    let config_dir = game_root.join("BepInEx").join("config");
    fs::create_dir_all(&config_dir).map_err(|e| format!("创建配置目录失败: {}", e))?;
    let ini_path = config_dir.join("AutoTranslatorConfig.ini");
    write_translator_ini(&ini_path, &cfg, &info)?;

    let mut notes = Vec::new();
    if offline_fallback_used {
        notes.push("注：当前无法连接 GitHub API，已自动使用本地缓存元数据完成离线部署。");
    }
    if info.backend == "IL2CPP" {
        notes.push("提示：IL2CPP 游戏首次启动需要生成程序集缓存，请耐心等待 1~2 分钟；极新 Unity 6 若闪退可前往 builds.bepinex.dev 替换为 Bleeding Edge 版。");
    }
    if info.recommended_loader == "ReiPatcher" {
        notes.push("提示：当前游戏为 Unity 4.x 老引擎，若 BepInEx 启动闪退，请在加载器模式中选择“自动选择”或“ReiPatcher（老 Unity 兼容）”。");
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
        return Err("未在 GitHub Releases 中匹配到 XUnity.AutoTranslator-ReiPatcher 压缩包，请先点击“查询插件最新版”刷新缓存。".into());
    }

    // 1. 清理冲突的 BepInEx（XUnity 官方严禁混装 BepInEx 与 ReiPatcher）
    if info.has_bepinex || game_root.join("BepInEx").is_dir() {
        progress::report("正在清理冲突的 BepInEx 文件...", 0, 0, 0);
        remove_bepinex_files(game_root)?;
    }

    // 2. 首次打补丁前自动备份原版 UnityEngine.dll，方便卸载时 100% 还原
    if let Some(ref data_name) = info.data_dir_name {
        let orig_dll = game_root.join(data_name).join("Managed").join("UnityEngine.dll");
        let backup_dir = game_root.join("UniLex_Original_Backup");
        let backup_dll = backup_dir.join("UnityEngine.dll");
        if orig_dll.is_file() && !backup_dll.is_file() {
            let _ = fs::create_dir_all(&backup_dir);
            let _ = fs::copy(&orig_dll, &backup_dll);
        }
    }

    // 3. 下载（或命中缓存）并解压 SetupReiPatcherAndAutoTranslator.exe
    let rp_hit = install_package(
        client,
        &updates.xunity_reipatcher_url,
        &cfg.mirror_prefix,
        cache_root_opt,
        game_root,
    )?;

    // 4. 自动执行 SetupReiPatcherAndAutoTranslator.exe 生成 ReiPatcher 目录与 Patch-and-Run 快捷方式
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

    // 注意：SetupReiPatcherAndAutoTranslator 在最后一步会调用 Console.ReadKey()，
    // 当标准输入被重定向时会抛出 InvalidOperationException，但此时所有文件与快捷方式均已生成完毕。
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

    // 5. 写入或无损合并 AutoTranslator\Config.ini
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
        "\n注：当前无法连接 GitHub API，已自动使用本地缓存元数据完成离线部署。"
    } else {
        ""
    };

    Ok(format!(
        "部署完成 (ReiPatcher 老引擎兼容模式 · {} / {})：XUnity.AutoTranslator {} ({})\n配置文件: {}\n请点击左侧「启动游戏」（会自动运行 Patch and Run 快捷方式）完成首次补丁注入并启动游戏！{}",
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
        "\n注：当前无法连接 GitHub，已自动使用本地缓存元数据完成离线部署。"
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

fn extract_unity_year_from_font_name(name: &str) -> Option<u32> {
    let lower = name.to_ascii_lowercase();
    let idx = lower.rfind("_u")?;
    let digits: String = lower[idx + 2..]
        .chars()
        .take_while(|c| c.is_ascii_digit())
        .collect();
    if digits.len() >= 4 {
        digits.parse::<u32>().ok()
    } else {
        None
    }
}

fn pick_best_tmp_font_entry(entries: &[String], unity_major: Option<u32>) -> Option<String> {
    let mut candidates: Vec<(&String, bool, u32)> = Vec::new();
    for raw in entries {
        let base = raw.rsplit(['/', '\\']).next().unwrap_or(raw);
        let lower = base.to_ascii_lowercase();
        if base.is_empty()
            || lower.ends_with(".txt")
            || lower.ends_with(".md")
            || lower.ends_with(".manifest")
            || lower.ends_with(".meta")
            || lower.ends_with(".json")
        {
            continue;
        }
        if !lower.contains("sdf") && !lower.contains("arialuni") && !lower.contains("notosans") {
            continue;
        }
        let year = extract_unity_year_from_font_name(base).unwrap_or(0);
        // 优先选用通用全字库 arialuni_sdf（中文覆盖极全）
        let is_arialuni = lower.contains("arialuni");
        candidates.push((raw, is_arialuni, year));
    }

    if candidates.is_empty() {
        return None;
    }

    let prefer_arial: Vec<_> = candidates.iter().copied().filter(|c| c.1).collect();
    let pool = if !prefer_arial.is_empty() {
        prefer_arial
    } else {
        candidates
    };

    if let Some(target) = unity_major {
        // 选取 <= 游戏 Unity 大版本的最接近字体（例如 Unity 2021 -> u2019，Unity 2022 -> u2022，Unity 6000 -> u6000 或最高可用版）
        if let Some(best_le) = pool
            .iter()
            .filter(|(_, _, y)| *y > 0 && *y <= target)
            .max_by_key(|(_, _, y)| *y)
        {
            return Some(best_le.0.clone());
        }
    }

    pool.iter()
        .max_by_key(|(_, _, y)| *y)
        .map(|(s, _, _)| (*s).clone())
}

fn extract_single_tmp_font_from_archive(
    archive_path: &Path,
    unity_major: Option<u32>,
    game_root: &Path,
) -> Result<String, String> {
    let lower_path = archive_path.to_string_lossy().to_ascii_lowercase();
    if lower_path.ends_with(".zip") {
        let file = File::open(archive_path).map_err(|e| format!("打开 TMP 字体 ZIP 失败: {}", e))?;
        let mut archive = ZipArchive::new(file).map_err(|e| format!("解析 TMP 字体 ZIP 失败: {}", e))?;
        let mut names = Vec::new();
        for i in 0..archive.len() {
            if let Ok(entry) = archive.by_index(i) {
                if !entry.is_dir() {
                    names.push(entry.name().to_string());
                }
            }
        }
        let chosen = pick_best_tmp_font_entry(&names, unity_major)
            .ok_or_else(|| "TMP 字体包中未找到匹配的 SDF 字体文件".to_string())?;
        let basename = chosen.rsplit(['/', '\\']).next().unwrap_or(&chosen).to_string();
        let out_path = game_root.join(&basename);
        progress::report(&format!("正在提取适配的 TMP 中文字体: {}", basename), 0, 0, 0);
        let mut src = archive.by_name(&chosen).map_err(|e| e.to_string())?;
        let mut dst = File::create(&out_path).map_err(|e| format!("写入 TMP 字体失败: {}", e))?;
        std::io::copy(&mut src, &mut dst).map_err(|e| format!("解压 TMP 字体失败: {}", e))?;
        return Ok(basename);
    }

    // 默认按 .7z 处理（XUnity v5.6+ 官方标准格式）
    let mut sz = SevenZReader::open(archive_path, Password::empty())
        .map_err(|e| format!("打开 TMP 字体 7z 包失败: {}", e))?;
    let names: Vec<String> = sz
        .archive()
        .files
        .iter()
        .filter(|f| !f.is_directory)
        .map(|f| f.name.clone())
        .collect();
    let chosen = pick_best_tmp_font_entry(&names, unity_major)
        .ok_or_else(|| "TMP 字体 7z 包中未找到匹配的 SDF 字体文件".to_string())?;
    let basename = chosen.rsplit(['/', '\\']).next().unwrap_or(&chosen).to_string();
    let out_path = game_root.join(&basename);
    progress::report(&format!("正在提取适配的 TMP 中文字体: {}", basename), 0, 0, 0);

    let mut extracted = false;
    sz.for_each_entries(|entry, reader| {
        if entry.name == chosen {
            let mut dst = File::create(&out_path)?;
            std::io::copy(reader, &mut dst)?;
            extracted = true;
            return Ok(false);
        }
        Ok(true)
    })
    .map_err(|e| format!("解压 TMP 字体 7z 失败: {}", e))?;

    if !extracted {
        return Err(format!("未能从 7z 包中提取 {}", basename));
    }
    Ok(basename)
}

fn maybe_install_tmp_fallback_font(
    client: &reqwest::blocking::Client,
    updates: &UpdateInfo,
    cfg: &mut InstallConfig,
    info: &GameInfo,
    cache_root_opt: Option<&Path>,
    game_root: &Path,
) -> Option<String> {
    if !cfg.auto_install_tmp_font || !info.has_tmp || !cfg.fallback_tmp_font.trim().is_empty() {
        return None;
    }
    if updates.tmp_font_bundle_url.is_empty() {
        return None;
    }
    let cache_root = cache_root_opt?;

    // 若游戏根目录已有现成的 arialuni_sdf_u* 字体文件，直接复用不重复下载
    let unity_major = info.unity_version.as_deref().and_then(parse_unity_major);
    if let Ok(entries) = fs::read_dir(game_root) {
        let existing_names: Vec<String> = entries
            .flatten()
            .filter(|e| e.path().is_file())
            .filter_map(|e| e.file_name().to_str().map(|s| s.to_string()))
            .collect();
        if let Some(existing_font) = pick_best_tmp_font_entry(&existing_names, unity_major) {
            cfg.fallback_tmp_font = existing_font.clone();
            return Some(format!("复用已有 TMP 中文字体 {}", existing_font));
        }
    }

    progress::report("检测到 TextMeshPro，正在准备官方中文回退字体包（首次约 180MB，后续全游戏复用）...", 0, 0, 0);
    let (archive_path, hit) = match get_or_download_archive(
        client,
        &updates.tmp_font_bundle_url,
        &cfg.mirror_prefix,
        cache_root,
    ) {
        Ok(r) => r,
        Err(err) => return Some(format!("TMP 字体自动安装已跳过（{}）", err)),
    };

    match extract_single_tmp_font_from_archive(&archive_path, unity_major, game_root) {
        Ok(font_name) => {
            cfg.fallback_tmp_font = font_name.clone();
            Some(format!(
                "TMP 中文字体 {} ({})",
                font_name,
                if hit { "本地缓存秒装" } else { "新下载并已缓存" }
            ))
        }
        Err(err) => Some(format!("TMP 字体提取已跳过（{}）", err)),
    }
}

fn write_translator_ini(ini_path: &Path, cfg: &InstallConfig, info: &GameInfo) -> Result<(), String> {
    let is_legacy_unity = info
        .unity_version
        .as_deref()
        .and_then(parse_unity_major)
        .map(|m| m <= 4)
        .unwrap_or(false);

    // Unity 4.x 旧 Mono 2.0 不支持 TLS 1.2，自动把普通 Google/Bing 通道升级为 FullNET GoogleTranslateCompat
    let mut endpoint = cfg.endpoint.trim().to_string();
    if is_legacy_unity && (endpoint == "GoogleTranslateV2" || endpoint == "BingTranslate") {
        endpoint = "GoogleTranslateCompat".to_string();
    }

    let b = |v: bool| if v { "True" } else { "False" }.to_string();

    let mut owned_updates: Vec<(String, String, String)> = vec![
        ("Service".into(), "Endpoint".into(), endpoint.clone()),
        ("General".into(), "Language".into(), cfg.target_lang.trim().to_string()),
        ("General".into(), "FromLanguage".into(), cfg.from_lang.trim().to_string()),
        ("TextFrameworks".into(), "EnableUGUI".into(), b(cfg.enable_ugui)),
        ("TextFrameworks".into(), "EnableNGUI".into(), b(cfg.enable_ngui)),
        ("TextFrameworks".into(), "EnableTextMeshPro".into(), b(cfg.enable_tmp)),
        ("TextFrameworks".into(), "EnableIMGUI".into(), b(cfg.enable_imgui)),
        ("TextFrameworks".into(), "EnableTextMesh".into(), b(cfg.enable_text_mesh)),
        ("Behaviour".into(), "EnableUIResizing".into(), "True".to_string()),
        ("Behaviour".into(), "ForceUIResizing".into(), b(cfg.force_ui_resizing)),
        (
            "Behaviour".into(),
            "ForceSplitTextAfterCharacters".into(),
            cfg.force_split_chars.to_string(),
        ),
        (
            "Behaviour".into(),
            "ResizeUILineSpacingScale".into(),
            cfg.line_spacing_scale.trim().to_string(),
        ),
        (
            "Behaviour".into(),
            "TextGetterCompatibilityMode".into(),
            b(cfg.text_getter_compat),
        ),
        ("Behaviour".into(), "EnableBatching".into(), b(cfg.enable_batching)),
        (
            "Behaviour".into(),
            "MaxCharactersPerTranslation".into(),
            cfg.max_chars_per_translation.max(50).to_string(),
        ),
        (
            "Behaviour".into(),
            "IgnoreWhitespaceInDialogue".into(),
            b(cfg.ignore_whitespace_in_dialogue),
        ),
        (
            "Behaviour".into(),
            "MinDialogueChars".into(),
            cfg.min_dialogue_chars.to_string(),
        ),
        (
            "Behaviour".into(),
            "ReloadTranslationsOnFileChange".into(),
            b(cfg.reload_translations_on_file_change),
        ),
    ];

    let tmp_font = cfg.fallback_tmp_font.trim();
    if !tmp_font.is_empty() || !ini_path.exists() {
        owned_updates.push((
            "Behaviour".into(),
            "FallbackFontTextMeshPro".into(),
            tmp_font.to_string(),
        ));
    }

    // 注意：Unity 4.x 不支持 Font.CreateDynamicFontFromOSFont，切勿写入 OverrideFont
    if is_legacy_unity {
        owned_updates.push(("Behaviour".into(), "OverrideFont".into(), String::new()));
    } else if !cfg.override_font.trim().is_empty() || ini_path.exists() {
        owned_updates.push((
            "Behaviour".into(),
            "OverrideFont".into(),
            cfg.override_font.trim().to_string(),
        ));
    }

    let custom_url = cfg.custom_endpoint_url.trim();
    if !custom_url.is_empty() || endpoint == "CustomTranslate" {
        owned_updates.push(("Custom".into(), "Url".into(), custom_url.to_string()));
        owned_updates.push(("Custom".into(), "EnableShortDelay".into(), "True".to_string()));
        owned_updates.push(("Custom".into(), "DisableSpamChecks".into(), "True".to_string()));
    }

    if !cfg.deepl_auth_key.trim().is_empty() {
        owned_updates.push(("DeepLLegitimate".into(), "ApiKey".into(), cfg.deepl_auth_key.trim().to_string()));
    }
    if !cfg.baidu_app_id.trim().is_empty() || !cfg.baidu_app_secret.trim().is_empty() {
        owned_updates.push(("Baidu".into(), "BaiduAppId".into(), cfg.baidu_app_id.trim().to_string()));
        owned_updates.push(("Baidu".into(), "BaiduAppSecret".into(), cfg.baidu_app_secret.trim().to_string()));
    }
    if !cfg.google_api_key.trim().is_empty() {
        owned_updates.push(("GoogleLegitimate".into(), "GoogleAPIKey".into(), cfg.google_api_key.trim().to_string()));
    }

    // 合并用户在「完整 INI 编辑器」中显式改过的任意额外键值
    for entry in &cfg.extra_ini_entries {
        let sec = entry.section.trim();
        let key = entry.key.trim();
        if sec.is_empty() || key.is_empty() {
            continue;
        }
        if let Some(existing_item) = owned_updates
            .iter_mut()
            .find(|(s, k, _)| s.eq_ignore_ascii_case(sec) && k.eq_ignore_ascii_case(key))
        {
            existing_item.2 = entry.value.clone();
        } else {
            owned_updates.push((sec.to_string(), key.to_string(), entry.value.clone()));
        }
    }

    let updates_refs: Vec<(&str, &str, String)> = owned_updates
        .iter()
        .map(|(s, k, v)| (s.as_str(), k.as_str(), v.clone()))
        .collect();

    let existing = fs::read_to_string(ini_path).unwrap_or_default();
    let merged = merge_ini_content(&existing, &updates_refs);
    fs::write(ini_path, merged).map_err(|e| format!("写入配置文件失败: {}", e))
}

/// 仅更新游戏目录中的 AutoTranslator INI 配置（不重新下载/解压插件），保存后在游戏内按 ALT+R 热重载即可生效
pub fn save_config_only(cfg: InstallConfig) -> Result<String, String> {
    let info = detect_unity_game(&cfg.game_dir)?;
    if info.backend == "NotUnity" {
        return Err("未检测到 Unity 游戏特征文件".into());
    }

    let game_root = Path::new(&cfg.game_dir);
    let ini_path = if let Some(ref existing) = info.config_path {
        Path::new(existing).to_path_buf()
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

/// 读取游戏已有 INI 配置用于回填界面
pub fn read_game_config(game_dir: &str) -> Result<GameIniConfig, String> {
    let info = detect_unity_game(game_dir)?;
    let cfg_path = info
        .config_path
        .ok_or_else(|| "该游戏尚未生成 AutoTranslator 配置文件".to_string())?;
    let raw = fs::read_to_string(&cfg_path).map_err(|e| format!("读取配置失败: {}", e))?;

    let mut map: HashMap<(String, String), String> = HashMap::new();
    let mut all_entries: Vec<IniEntry> = Vec::new();
    let mut section_orig = String::new();
    let mut section_lower = String::new();
    for line in raw.trim_start_matches('\u{feff}').lines() {
        let t = line.trim();
        if t.starts_with('[') && t.ends_with(']') {
            section_orig = t[1..t.len() - 1].trim().to_string();
            section_lower = section_orig.to_lowercase();
            continue;
        }
        if !t.is_empty() && !t.starts_with(';') && !t.starts_with('#') {
            if let Some(eq) = t.find('=') {
                let k_orig = t[..eq].trim().to_string();
                let k_lower = k_orig.to_lowercase();
                let v = t[eq + 1..].trim().to_string();
                map.insert((section_lower.clone(), k_lower), v.clone());
                all_entries.push(IniEntry {
                    section: section_orig.clone(),
                    key: k_orig,
                    value: v,
                });
            }
        }
    }

    let get = |sec: &str, key: &str, def: &str| -> String {
        map.get(&(sec.to_lowercase(), key.to_lowercase()))
            .cloned()
            .unwrap_or_else(|| def.to_string())
    };
    let get_bool = |sec: &str, key: &str, def: bool| -> bool {
        match map.get(&(sec.to_lowercase(), key.to_lowercase())) {
            Some(v) => v.eq_ignore_ascii_case("true"),
            None => def,
        }
    };

    Ok(GameIniConfig {
        config_path: cfg_path,
        endpoint: get("Service", "Endpoint", "GoogleTranslateV2"),
        from_lang: get("General", "FromLanguage", "ja"),
        target_lang: get("General", "Language", "zh-CN"),
        fallback_tmp_font: get("Behaviour", "FallbackFontTextMeshPro", ""),
        force_ui_resizing: get_bool("Behaviour", "ForceUIResizing", true),
        force_split_chars: get("Behaviour", "ForceSplitTextAfterCharacters", "28")
            .parse::<u32>()
            .unwrap_or(28),
        line_spacing_scale: get("Behaviour", "ResizeUILineSpacingScale", "0.85"),
        text_getter_compat: get_bool("Behaviour", "TextGetterCompatibilityMode", true),
        custom_endpoint_url: get("Custom", "Url", ""),
        enable_batching: get_bool("Behaviour", "EnableBatching", true),
        max_chars_per_translation: get("Behaviour", "MaxCharactersPerTranslation", "400")
            .parse::<u32>()
            .unwrap_or(400),
        ignore_whitespace_in_dialogue: get_bool("Behaviour", "IgnoreWhitespaceInDialogue", true),
        min_dialogue_chars: get("Behaviour", "MinDialogueChars", "20")
            .parse::<u32>()
            .unwrap_or(20),
        reload_translations_on_file_change: get_bool("Behaviour", "ReloadTranslationsOnFileChange", true),
        override_font: get("Behaviour", "OverrideFont", ""),
        enable_ugui: get_bool("TextFrameworks", "EnableUGUI", true),
        enable_ngui: get_bool("TextFrameworks", "EnableNGUI", true),
        enable_tmp: get_bool("TextFrameworks", "EnableTextMeshPro", true),
        enable_imgui: get_bool("TextFrameworks", "EnableIMGUI", true),
        enable_text_mesh: get_bool("TextFrameworks", "EnableTextMesh", true),
        deepl_auth_key: get("DeepLLegitimate", "ApiKey", ""),
        baidu_app_id: get("Baidu", "BaiduAppId", ""),
        baidu_app_secret: get("Baidu", "BaiduAppSecret", ""),
        google_api_key: get("GoogleLegitimate", "GoogleAPIKey", ""),
        all_entries,
    })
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

    for item in ["ReiPatcher", "AutoTranslator", "SetupReiPatcherAndAutoTranslator.exe"] {
        let p = root.join(item);
        if p.is_dir() {
            fs::remove_dir_all(&p).map_err(|e| format!("删除目录 {} 失败: {}", item, e))?;
            removed.push(item.to_string());
        } else if p.is_file() {
            fs::remove_file(&p).map_err(|e| format!("删除文件 {} 失败: {}", item, e))?;
            removed.push(item.to_string());
        }
    }

    // 清理 "<Game> (Patch and Run).lnk"
    if let Ok(entries) = fs::read_dir(root) {
        for entry in entries.flatten() {
            let p = entry.path();
            if p.is_file() {
                let name = p.file_name().unwrap_or_default().to_string_lossy().to_string();
                if name.to_lowercase().ends_with("(patch and run).lnk") {
                    let _ = fs::remove_file(&p);
                    removed.push(name);
                }
            }
        }
    }

    // 还原原版 UnityEngine.dll 并清理 Managed 中注入的 XUnity 文件
    if let Some(data_name) = data_dir_name {
        let managed = root.join(data_name).join("Managed");
        let backup_dll = root.join("UniLex_Original_Backup").join("UnityEngine.dll");
        if backup_dll.is_file() && managed.is_dir() {
            let _ = fs::copy(&backup_dll, managed.join("UnityEngine.dll"));
            removed.push("已还原原版 UnityEngine.dll".to_string());
        }
        let injected = [
            "Translators",
            "0Harmony.dll",
            "ExIni.dll",
            "ReiPatcher.exe",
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

    // 清理 MelonLoader 中的 XUnity 汉化插件（不误删用户其他 MelonLoader Mod）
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

/// 智能合并 INI 配置：保留已有节与键，仅更新或补充指定的键值
fn merge_ini_content(existing: &str, entries: &[(&str, &str, String)]) -> String {
    if existing.trim().is_empty() {
        let mut sections_order: Vec<&str> = Vec::new();
        let mut by_section: HashMap<&str, Vec<(&str, &str)>> = HashMap::new();
        for (sec, key, val) in entries {
            if !sections_order.contains(sec) {
                sections_order.push(sec);
            }
            by_section.entry(sec).or_default().push((key, val.as_str()));
        }
        let mut out = Vec::new();
        for sec in sections_order {
            out.push(format!("[{}]", sec));
            if let Some(kvs) = by_section.get(sec) {
                for (k, v) in kvs {
                    out.push(format!("{}={}", k, v));
                }
            }
            out.push(String::new());
        }
        return out.join("\r\n");
    }

    let mut pending: HashMap<(String, String), String> = HashMap::new();
    let mut section_order: Vec<String> = Vec::new();
    for (sec, key, val) in entries {
        pending.insert((sec.to_lowercase(), key.to_lowercase()), val.clone());
        let sec_s = (*sec).to_string();
        if !section_order.iter().any(|s| s.eq_ignore_ascii_case(sec)) {
            section_order.push(sec_s);
        }
    }

    let mut lines: Vec<String> = Vec::new();
    let mut current_section = String::new();
    let mut seen_sections: Vec<String> = Vec::new();

    for raw_line in existing.trim_start_matches('\u{feff}').lines() {
        let trimmed = raw_line.trim();
        if trimmed.starts_with('[') && trimmed.ends_with(']') {
            flush_missing_keys_for_section(&current_section, entries, &mut pending, &mut lines);
            current_section = trimmed[1..trimmed.len() - 1].trim().to_string();
            seen_sections.push(current_section.to_lowercase());
            lines.push(raw_line.to_string());
            continue;
        }

        if !trimmed.is_empty() && !trimmed.starts_with(';') && !trimmed.starts_with('#') {
            if let Some(eq_idx) = raw_line.find('=') {
                let key = raw_line[..eq_idx].trim();
                let lookup = (current_section.to_lowercase(), key.to_lowercase());
                if let Some(new_val) = pending.remove(&lookup) {
                    lines.push(format!("{}={}", key, new_val));
                    continue;
                }
            }
        }
        lines.push(raw_line.to_string());
    }

    flush_missing_keys_for_section(&current_section, entries, &mut pending, &mut lines);

    for sec in section_order {
        if !seen_sections.iter().any(|s| s.eq_ignore_ascii_case(&sec)) {
            let mut sec_lines = Vec::new();
            for (e_sec, e_key, _) in entries {
                if e_sec.eq_ignore_ascii_case(&sec) {
                    if let Some(val) = pending.remove(&(e_sec.to_lowercase(), e_key.to_lowercase()))
                    {
                        sec_lines.push(format!("{}={}", e_key, val));
                    }
                }
            }
            if !sec_lines.is_empty() {
                if !lines.last().map(|l| l.is_empty()).unwrap_or(true) {
                    lines.push(String::new());
                }
                lines.push(format!("[{}]", sec));
                lines.extend(sec_lines);
            }
        }
    }

    let mut result = lines.join("\r\n");
    if !result.ends_with("\r\n") {
        result.push_str("\r\n");
    }
    result
}

fn flush_missing_keys_for_section(
    section: &str,
    entries: &[(&str, &str, String)],
    pending: &mut HashMap<(String, String), String>,
    lines: &mut Vec<String>,
) {
    if section.is_empty() {
        return;
    }
    for (e_sec, e_key, _) in entries {
        if e_sec.eq_ignore_ascii_case(section) {
            if let Some(val) = pending.remove(&(e_sec.to_lowercase(), e_key.to_lowercase())) {
                lines.push(format!("{}={}", e_key, val));
            }
        }
    }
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn test_merge_ini_preserves_custom_keys() {
        let existing = "[Service]\r\nEndpoint=BingTranslate\r\nCustomKey=KeepMe\r\n\r\n[General]\r\nLanguage=ja\r\n";
        let updates = vec![
            ("Service", "Endpoint", "GoogleTranslateV2".to_string()),
            ("General", "Language", "zh-CN".to_string()),
            ("General", "FromLanguage", "en".to_string()),
            ("Behaviour", "FallbackFontTextMeshPro", "arialuni_sdf".to_string()),
        ];
        let merged = merge_ini_content(existing, &updates);
        assert!(merged.contains("Endpoint=GoogleTranslateV2"));
        assert!(merged.contains("CustomKey=KeepMe"));
        assert!(merged.contains("Language=zh-CN"));
        assert!(merged.contains("FromLanguage=en"));
        assert!(merged.contains("[Behaviour]\r\nFallbackFontTextMeshPro=arialuni_sdf"));
    }

    #[test]
    fn test_pick_best_tmp_font_entry() {
        let entries = vec![
            "README.txt".to_string(),
            "fonts/arialuni_sdf_u2018".to_string(),
            "fonts/arialuni_sdf_u2019".to_string(),
            "fonts/arialuni_sdf_u2022".to_string(),
        ];
        assert_eq!(
            pick_best_tmp_font_entry(&entries, Some(2018)).as_deref(),
            Some("fonts/arialuni_sdf_u2018")
        );
        assert_eq!(
            pick_best_tmp_font_entry(&entries, Some(2021)).as_deref(),
            Some("fonts/arialuni_sdf_u2019")
        );
        assert_eq!(
            pick_best_tmp_font_entry(&entries, Some(2022)).as_deref(),
            Some("fonts/arialuni_sdf_u2022")
        );
        assert_eq!(
            pick_best_tmp_font_entry(&entries, Some(6000)).as_deref(),
            Some("fonts/arialuni_sdf_u2022")
        );
    }
}
