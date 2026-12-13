use crate::github::{apply_mirror, UpdateInfo};
use crate::progress::{self, download_bytes_with_progress};
use reqwest::blocking::Client;
use serde::Serialize;
use std::fs::{self, File};
use std::io::{Cursor, Write};
use std::path::{Path, PathBuf};
use zip::ZipArchive;

#[derive(Serialize, Clone, Debug)]
pub struct CacheFileEntry {
    pub name: String,
    pub size_bytes: u64,
}

#[derive(Serialize, Clone, Debug)]
pub struct CacheInfo {
    pub cache_dir: String,
    pub file_count: usize,
    pub total_bytes: u64,
    pub files: Vec<CacheFileEntry>,
}

pub fn packages_dir(cache_root: &Path) -> PathBuf {
    cache_root.join("packages")
}

fn metadata_path(cache_root: &Path) -> PathBuf {
    cache_root.join("releases_cache.json")
}

pub fn save_releases_metadata(cache_root: &Path, info: &UpdateInfo) {
    if fs::create_dir_all(cache_root).is_ok() {
        if let Ok(json) = serde_json::to_string_pretty(info) {
            let _ = fs::write(metadata_path(cache_root), json);
        }
    }
}

pub fn load_releases_metadata(cache_root: &Path) -> Option<UpdateInfo> {
    let raw = fs::read_to_string(metadata_path(cache_root)).ok()?;
    serde_json::from_str::<UpdateInfo>(&raw).ok()
}

pub fn extract_asset_filename(url: &str) -> String {
    let without_query = url.split('?').next().unwrap_or(url);
    let raw = without_query.rsplit('/').next().unwrap_or("package.zip");
    let sanitized: String = raw
        .chars()
        .map(|c| {
            if c.is_ascii_alphanumeric() || matches!(c, '.' | '-' | '_') {
                c
            } else {
                '_'
            }
        })
        .collect();
    if sanitized.is_empty() || sanitized == "." || sanitized == ".." {
        "package.zip".to_string()
    } else {
        sanitized
    }
}

fn is_valid_zip_file(path: &Path) -> bool {
    if !path.is_file() {
        return false;
    }
    match File::open(path) {
        Ok(file) => match ZipArchive::new(file) {
            Ok(archive) => archive.len() > 0,
            Err(_) => false,
        },
        Err(_) => false,
    }
}

/// 若本地缓存存在且校验合法，直接复用本地 ZIP；否则下载并写入本地缓存。
/// 返回 `(zip 文件路径, 是否命中本地缓存)`。
pub fn get_or_download_zip(
    client: &Client,
    original_url: &str,
    mirror_prefix: &str,
    cache_root: &Path,
) -> Result<(PathBuf, bool), String> {
    let pkg_dir = packages_dir(cache_root);
    fs::create_dir_all(&pkg_dir).map_err(|e| format!("创建本地缓存目录失败: {}", e))?;

    let filename = extract_asset_filename(original_url);
    let cached_path = pkg_dir.join(&filename);

    if is_valid_zip_file(&cached_path) {
        progress::report(&format!("命中本地缓存: {}", filename), 0, 0, 0);
        return Ok((cached_path, true));
    }

    let final_url = apply_mirror(original_url, mirror_prefix);
    let bytes = download_bytes_with_progress(client, &final_url, &filename)?;

    progress::check_cancelled()?;
    progress::report(&format!("正在校验并写入本地缓存: {}", filename), 0, 0, 0);

    // 校验 ZIP 合法性后再落盘
    let archive = ZipArchive::new(Cursor::new(&bytes))
        .map_err(|e| format!("下载的文件不是有效 ZIP 包 ({}): {}", filename, e))?;
    if archive.len() == 0 {
        return Err(format!("下载的 ZIP 包为空: {}", filename));
    }

    let part_path = pkg_dir.join(format!("{}.part", filename));
    {
        let mut f = File::create(&part_path)
            .map_err(|e| format!("创建缓存临时文件失败: {}", e))?;
        f.write_all(&bytes)
            .map_err(|e| format!("写入缓存文件失败: {}", e))?;
    }

    if cached_path.exists() {
        let _ = fs::remove_file(&cached_path);
    }
    fs::rename(&part_path, &cached_path)
        .map_err(|e| format!("保存本地缓存文件失败: {}", e))?;

    Ok((cached_path, false))
}

fn is_valid_archive_magic(path: &Path) -> bool {
    let mut f = match File::open(path) {
        Ok(f) => f,
        Err(_) => return false,
    };
    let len = f.metadata().map(|m| m.len()).unwrap_or(0);
    if len < 64 {
        return false;
    }
    let mut header = [0u8; 6];
    if std::io::Read::read_exact(&mut f, &mut header).is_err() {
        return false;
    }
    // ZIP: PK\x03\x04  |  7z: 37 7A BC AF 27 1C
    (header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04)
        || header == [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C]
}

/// 缓存通用归档文件（支持 .7z 与 .zip，例如官方 TMP 字体资源包），同一版本只下载一次
pub fn get_or_download_archive(
    client: &Client,
    original_url: &str,
    mirror_prefix: &str,
    cache_root: &Path,
) -> Result<(PathBuf, bool), String> {
    let pkg_dir = packages_dir(cache_root);
    fs::create_dir_all(&pkg_dir).map_err(|e| format!("创建本地缓存目录失败: {}", e))?;

    let filename = extract_asset_filename(original_url);
    let cached_path = pkg_dir.join(&filename);

    if is_valid_archive_magic(&cached_path) {
        progress::report(&format!("命中本地缓存: {}", filename), 0, 0, 0);
        return Ok((cached_path, true));
    }

    let final_url = apply_mirror(original_url, mirror_prefix);
    let bytes = download_bytes_with_progress(client, &final_url, &filename)?;

    progress::check_cancelled()?;
    progress::report(&format!("正在校验并写入本地缓存: {}", filename), 0, 0, 0);

    if bytes.len() < 64 {
        return Err(format!("下载的归档文件过小或损坏: {}", filename));
    }
    let is_zip = bytes[0] == 0x50 && bytes[1] == 0x4B && bytes[2] == 0x03 && bytes[3] == 0x04;
    let is_7z = bytes[..6] == [0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C];
    if !is_zip && !is_7z {
        return Err(format!("下载的文件不是有效的 .7z / .zip 归档: {}", filename));
    }

    let part_path = pkg_dir.join(format!("{}.part", filename));
    {
        let mut f = File::create(&part_path)
            .map_err(|e| format!("创建缓存临时文件失败: {}", e))?;
        f.write_all(&bytes)
            .map_err(|e| format!("写入缓存文件失败: {}", e))?;
    }

    if cached_path.exists() {
        let _ = fs::remove_file(&cached_path);
    }
    fs::rename(&part_path, &cached_path)
        .map_err(|e| format!("保存本地缓存文件失败: {}", e))?;

    Ok((cached_path, false))
}

pub fn get_cache_info(cache_dir: &str) -> Result<CacheInfo, String> {
    let trimmed = cache_dir.trim();
    if trimmed.is_empty() {
        return Err("缓存目录路径为空".into());
    }
    let root = Path::new(trimmed);
    let pkg_dir = packages_dir(root);

    let mut files = Vec::new();
    let mut total_bytes: u64 = 0;

    if pkg_dir.is_dir() {
        if let Ok(entries) = fs::read_dir(&pkg_dir) {
            for entry in entries.flatten() {
                let path = entry.path();
                if path.is_file() {
                    let name = path
                        .file_name()
                        .unwrap_or_default()
                        .to_string_lossy()
                        .to_string();
                    if name.ends_with(".part") {
                        continue;
                    }
                    let size = entry.metadata().map(|m| m.len()).unwrap_or(0);
                    total_bytes += size;
                    files.push(CacheFileEntry {
                        name,
                        size_bytes: size,
                    });
                }
            }
        }
    }

    files.sort_by(|a, b| a.name.cmp(&b.name));

    Ok(CacheInfo {
        cache_dir: trimmed.to_string(),
        file_count: files.len(),
        total_bytes,
        files,
    })
}

pub fn clear_cache(cache_dir: &str) -> Result<String, String> {
    let trimmed = cache_dir.trim();
    if trimmed.is_empty() {
        return Err("缓存目录路径为空".into());
    }
    let root = Path::new(trimmed);
    let pkg_dir = packages_dir(root);
    let meta = metadata_path(root);

    let mut deleted_count = 0usize;
    if pkg_dir.is_dir() {
        for entry in fs::read_dir(&pkg_dir)
            .map_err(|e| format!("读取缓存目录失败: {}", e))?
            .flatten()
        {
            let p = entry.path();
            if p.is_file() {
                fs::remove_file(&p).map_err(|e| format!("删除缓存文件失败: {}", e))?;
                deleted_count += 1;
            }
        }
    }
    if meta.is_file() {
        let _ = fs::remove_file(&meta);
    }

    if deleted_count == 0 {
        Ok("本地缓存目录当前已为空。".into())
    } else {
        Ok(format!("已清理 {} 个本地缓存安装包。", deleted_count))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn test_extract_asset_filename() {
        assert_eq!(
            extract_asset_filename("https://github.com/bbepis/XUnity.AutoTranslator/releases/download/v5.6.4/XUnity.AutoTranslator-BepInEx-5.6.4.zip"),
            "XUnity.AutoTranslator-BepInEx-5.6.4.zip"
        );
        assert_eq!(
            extract_asset_filename("https://example.com/a/b/file.zip?token=123"),
            "file.zip"
        );
    }
}
