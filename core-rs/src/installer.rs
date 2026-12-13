use crate::cache::{
    get_or_download_zip, load_releases_metadata, save_releases_metadata,
};
use crate::detector::detect_unity_game;
use crate::github::{apply_mirror, build_download_client, check_github_updates};
use crate::progress::{self, download_bytes_with_progress};
use serde::Deserialize;
use std::collections::HashMap;
use std::fs::{self, File};
use std::io::Cursor;
use std::path::Path;
use zip::ZipArchive;

#[derive(Deserialize)]
pub struct InstallConfig {
    pub game_dir: String,
    pub endpoint: String,      // 例如 "GoogleTranslateV2" / "BingTranslate" / "DeepLTranslate"
    pub from_lang: String,     // 例如 "en" / "ja" / "auto"
    pub target_lang: String,   // 例如 "zh-CN"
    #[serde(default)]
    pub mirror_prefix: String, // 可选 GitHub 加速前缀
    #[serde(default)]
    pub fallback_tmp_font: String,
    #[serde(default)]
    pub force_reinstall_bepinex: bool,
    #[serde(default)]
    pub cache_dir: String,     // 程序目录下的本地缓存池路径（例如 <UniLexRoot>\cache）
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

pub fn install_and_configure(cfg: InstallConfig) -> Result<String, String> {
    progress::reset_cancel();
    progress::report("正在识别 Unity 游戏目录...", 0, 0, 0);

    let info = detect_unity_game(&cfg.game_dir)?;
    if info.backend == "NotUnity" {
        return Err("未检测到 Unity 游戏特征文件（缺少 GameAssembly.dll 或 *_Data/Managed 目录）".into());
    }

    let cache_root_opt = if cfg.cache_dir.trim().is_empty() {
        None
    } else {
        Some(Path::new(cfg.cache_dir.trim()))
    };

    // 获取最新 Release 信息；若成功则写入本地缓存，若断网/限流则尝试回退到本地离线元数据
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
    let game_root = Path::new(&cfg.game_dir);

    let mut steps_summary: Vec<String> = Vec::new();

    // 1. 部署 BepInEx（优先命中本地缓存）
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
            let url = if info.arch == "x86" {
                &updates.bepinex6_il2cpp_x86_url
            } else {
                &updates.bepinex6_il2cpp_x64_url
            };
            if url.is_empty() {
                return Err(
                    "检测到 IL2CPP 游戏且未能自动匹配 BepInEx 6 压缩包：请先从 builds.bepinex.dev 下载 BepInEx 6 IL2CPP 解压至游戏目录，再重新点击部署。"
                        .into(),
                );
            }
            (
                format!("BepInEx {} (IL2CPP)", updates.bepinex6_il2cpp_version),
                url.as_str(),
            )
        };

        let hit = install_package(&client, bep_url, &cfg.mirror_prefix, cache_root_opt, game_root)?;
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

    // 3. 写入或无损合并 AutoTranslatorConfig.ini
    let config_dir = game_root.join("BepInEx").join("config");
    fs::create_dir_all(&config_dir).map_err(|e| format!("创建配置目录失败: {}", e))?;
    let ini_path = config_dir.join("AutoTranslatorConfig.ini");

    let mut updates_map: Vec<(&str, &str, String)> = vec![
        ("Service", "Endpoint", cfg.endpoint.trim().to_string()),
        ("General", "Language", cfg.target_lang.trim().to_string()),
        ("General", "FromLanguage", cfg.from_lang.trim().to_string()),
        ("TextFrameworks", "EnableUGUI", "True".to_string()),
        ("TextFrameworks", "EnableNGUI", "True".to_string()),
        ("TextFrameworks", "EnableTextMeshPro", "True".to_string()),
    ];

    let tmp_font = cfg.fallback_tmp_font.trim();
    if !tmp_font.is_empty() || !ini_path.exists() {
        updates_map.push(("Behaviour", "FallbackFontTextMeshPro", tmp_font.to_string()));
    }

    let existing = fs::read_to_string(&ini_path).unwrap_or_default();
    let merged = merge_ini_content(&existing, &updates_map);
    fs::write(&ini_path, merged).map_err(|e| format!("写入配置文件失败: {}", e))?;

    let mut notes = Vec::new();
    if offline_fallback_used {
        notes.push("注：当前无法连接 GitHub API，已自动使用本地缓存元数据完成离线部署。");
    }
    if info.backend == "IL2CPP" {
        notes.push("提示：IL2CPP 游戏首次启动需要生成程序集缓存，请耐心等待 1~2 分钟；极新 Unity 6 若闪退可前往 builds.bepinex.dev 替换为 Bleeding Edge 版。");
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

pub fn uninstall_l10n(cfg: UninstallConfig) -> Result<String, String> {
    let trimmed = cfg.game_dir.trim();
    if trimmed.is_empty() {
        return Err("请先指定游戏目录".into());
    }
    let root = Path::new(trimmed);
    if !root.is_dir() {
        return Err("指定的路径不是有效文件夹".into());
    }

    let mut backup_note = String::new();
    let trans_dir = root.join("BepInEx").join("Translation");
    if cfg.backup_translations && trans_dir.is_dir() {
        let backup_dir = root.join("UniLex_Translation_Backup");
        copy_dir_recursive(&trans_dir, &backup_dir)
            .map_err(|e| format!("备份译文目录失败: {}", e))?;
        backup_note = format!("\n已自动备份原有译文至: {}", backup_dir.display());
    }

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
            removed.push(item);
        } else if p.is_file() {
            fs::remove_file(&p).map_err(|e| format!("删除文件 {} 失败: {}", item, e))?;
            removed.push(item);
        }
    }

    if removed.is_empty() {
        Ok("该目录未发现 BepInEx / XUnity 汉化文件，无需清理。".into())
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

    for raw_line in existing.lines() {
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
}
