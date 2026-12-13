use crate::cache::get_or_download_archive;
use crate::detector::{parse_unity_major, GameInfo};
use crate::github::UpdateInfo;
use crate::installer::InstallConfig;
use crate::progress;
use sevenz_rust::{Password, SevenZReader};
use std::fs::{self, File};
use std::path::Path;
use zip::ZipArchive;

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

pub fn pick_best_tmp_font_entry(entries: &[String], unity_major: Option<u32>) -> Option<String> {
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
        let mut archive =
            ZipArchive::new(file).map_err(|e| format!("解析 TMP 字体 ZIP 失败: {}", e))?;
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
        let basename = chosen
            .rsplit(['/', '\\'])
            .next()
            .unwrap_or(&chosen)
            .to_string();
        let out_path = game_root.join(&basename);
        progress::report(&format!("正在提取适配的 TMP 中文字体: {}", basename), 0, 0, 0);
        let mut src = archive.by_name(&chosen).map_err(|e| e.to_string())?;
        let mut dst = File::create(&out_path).map_err(|e| format!("写入 TMP 字体失败: {}", e))?;
        std::io::copy(&mut src, &mut dst).map_err(|e| format!("解压 TMP 字体失败: {}", e))?;
        return Ok(basename);
    }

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
    let basename = chosen
        .rsplit(['/', '\\'])
        .next()
        .unwrap_or(&chosen)
        .to_string();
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

pub fn maybe_install_tmp_fallback_font(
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

    progress::report(
        "检测到 TextMeshPro，正在准备官方中文回退字体包（首次约 180MB，后续全游戏复用）...",
        0,
        0,
        0,
    );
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

#[cfg(test)]
mod tests {
    use super::*;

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
