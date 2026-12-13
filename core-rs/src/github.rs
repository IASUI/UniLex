use crate::progress::{self, download_bytes_with_progress};
use reqwest::blocking::Client;
use serde::{Deserialize, Serialize};
use std::fs::{self, File};
use std::io::{Cursor, Write};
use std::path::Path;
use std::time::Duration;
use zip::ZipArchive;

#[derive(Deserialize)]
struct GhRelease {
    tag_name: String,
    #[serde(default)]
    html_url: String,
    #[serde(default)]
    body: Option<String>,
    #[serde(default)]
    prerelease: bool,
    #[serde(default)]
    assets: Vec<GhAsset>,
}

#[derive(Deserialize)]
struct GhAsset {
    name: String,
    browser_download_url: String,
}

#[derive(Serialize, Deserialize, Clone)]
pub struct UpdateInfo {
    pub xunity_version: String,
    pub xunity_mono_url: String,
    pub xunity_il2cpp_url: String,
    #[serde(default)]
    pub xunity_reipatcher_url: String,
    pub bepinex5_version: String,
    pub bepinex5_x64_url: String,
    pub bepinex5_x86_url: String,
    pub bepinex6_il2cpp_version: String,
    pub bepinex6_il2cpp_x64_url: String,
    pub bepinex6_il2cpp_x86_url: String,
}

#[derive(Serialize)]
pub struct AppUpdateInfo {
    pub current_version: String,
    pub latest_version: String,
    pub has_update: bool,
    pub release_notes: String,
    pub download_url: String,
    pub asset_name: String,
    pub html_url: String,
}

pub fn build_api_client() -> Result<Client, String> {
    Client::builder()
        .user_agent("UniLex/1.1")
        .connect_timeout(Duration::from_secs(12))
        .timeout(Duration::from_secs(25))
        .build()
        .map_err(|e| format!("创建 HTTP API 客户端失败: {}", e))
}

pub fn build_download_client() -> Result<Client, String> {
    Client::builder()
        .user_agent("UniLex/1.1")
        .connect_timeout(Duration::from_secs(15))
        .timeout(Duration::from_secs(300))
        .build()
        .map_err(|e| format!("创建 HTTP 下载客户端失败: {}", e))
}

fn fetch_json<T: for<'de> Deserialize<'de>>(
    client: &Client,
    url: &str,
    label: &str,
) -> Result<T, String> {
    let resp = client
        .get(url)
        .header("Accept", "application/vnd.github+json")
        .send()
        .map_err(|e| format!("请求 {} 失败: {}", label, e))?;

    let status = resp.status();
    if !status.is_success() {
        if status.as_u16() == 403 {
            return Err(format!(
                "请求 {} 被 GitHub 限流 (HTTP 403)，请稍后重试或切换网络环境",
                label
            ));
        }
        return Err(format!("请求 {} 返回异常状态码: HTTP {}", label, status.as_u16()));
    }

    resp.json::<T>()
        .map_err(|e| format!("解析 {} JSON 失败: {}", label, e))
}

fn find_asset_url(assets: &[GhAsset], includes: &[&str], excludes: &[&str]) -> String {
    assets
        .iter()
        .find(|a| {
            includes.iter().all(|k| a.name.contains(k))
                && excludes.iter().all(|k| !a.name.contains(k))
        })
        .map(|a| a.browser_download_url.clone())
        .unwrap_or_default()
}

pub fn check_github_updates() -> Result<UpdateInfo, String> {
    let client = build_api_client()?;

    let xunity: GhRelease = fetch_json(
        &client,
        "https://api.github.com/repos/bbepis/XUnity.AutoTranslator/releases/latest",
        "XUnity.AutoTranslator 更新",
    )?;

    let bepinex5: GhRelease = fetch_json(
        &client,
        "https://api.github.com/repos/BepInEx/BepInEx/releases/latest",
        "BepInEx 5 更新",
    )?;

    // 尝试查找最新包含 Unity.IL2CPP Windows 构建的 BepInEx 6 预发布版（失败不阻断 Mono 更新）
    let mut bepinex6_il2cpp_version = String::new();
    let mut bepinex6_il2cpp_x64_url = String::new();
    let mut bepinex6_il2cpp_x86_url = String::new();

    if let Ok(releases) = fetch_json::<Vec<GhRelease>>(
        &client,
        "https://api.github.com/repos/BepInEx/BepInEx/releases?per_page=15",
        "BepInEx 6 IL2CPP 列表",
    ) {
        for rel in releases.iter().filter(|r| r.prerelease || r.tag_name.contains('6')) {
            let x64 = find_asset_url(&rel.assets, &["Unity.IL2CPP", "win-x64", ".zip"], &[]);
            let x86 = find_asset_url(&rel.assets, &["Unity.IL2CPP", "win-x86", ".zip"], &[]);
            if !x64.is_empty() || !x86.is_empty() {
                bepinex6_il2cpp_version = rel.tag_name.clone();
                bepinex6_il2cpp_x64_url = x64;
                bepinex6_il2cpp_x86_url = x86;
                break;
            }
        }
    }

    Ok(UpdateInfo {
        xunity_version: xunity.tag_name,
        // 精准匹配 XUnity.AutoTranslator-BepInEx，避免误匹配 XUnity.ResourceRedirector
        xunity_mono_url: find_asset_url(
            &xunity.assets,
            &["XUnity.AutoTranslator-BepInEx", ".zip"],
            &["IL2CPP"],
        ),
        xunity_il2cpp_url: find_asset_url(
            &xunity.assets,
            &["XUnity.AutoTranslator-BepInEx-IL2CPP", ".zip"],
            &[],
        ),
        xunity_reipatcher_url: find_asset_url(
            &xunity.assets,
            &["XUnity.AutoTranslator-ReiPatcher", ".zip"],
            &[],
        ),
        bepinex5_version: bepinex5.tag_name,
        bepinex5_x64_url: find_asset_url(&bepinex5.assets, &["win_x64", ".zip"], &[]),
        bepinex5_x86_url: find_asset_url(&bepinex5.assets, &["win_x86", ".zip"], &[]),
        bepinex6_il2cpp_version,
        bepinex6_il2cpp_x64_url,
        bepinex6_il2cpp_x86_url,
    })
}

pub fn check_app_update(
    owner: &str,
    repo: &str,
    current_version: &str,
) -> Result<AppUpdateInfo, String> {
    let owner = owner.trim();
    let repo = repo.trim();
    if owner.is_empty() || repo.is_empty() {
        return Err("更新仓库配置不能为空".into());
    }

    let client = build_api_client()?;
    let url = format!("https://api.github.com/repos/{}/{}/releases/latest", owner, repo);

    let resp = client
        .get(&url)
        .header("Accept", "application/vnd.github+json")
        .send()
        .map_err(|e| format!("检查 UniLex 应用更新失败: {}", e))?;

    let status = resp.status();
    if status.as_u16() == 404 {
        // 仓库尚未发布任何 Release，视为已是最新
        return Ok(AppUpdateInfo {
            current_version: current_version.to_string(),
            latest_version: current_version.to_string(),
            has_update: false,
            release_notes: String::new(),
            download_url: String::new(),
            asset_name: String::new(),
            html_url: format!("https://github.com/{}/{}/releases", owner, repo),
        });
    }
    if !status.is_success() {
        if status.as_u16() == 403 {
            return Err("检查应用更新被 GitHub 限流 (HTTP 403)，请稍后重试".into());
        }
        return Err(format!("检查应用更新失败: HTTP {}", status.as_u16()));
    }

    let release: GhRelease = resp
        .json()
        .map_err(|e| format!("解析应用更新 JSON 失败: {}", e))?;

    let asset = release
        .assets
        .iter()
        .find(|a| a.name.to_lowercase().contains("win-x64") && a.name.ends_with(".zip"))
        .or_else(|| release.assets.iter().find(|a| a.name.ends_with(".zip")));

    let (asset_name, download_url) = match asset {
        Some(a) => (a.name.clone(), a.browser_download_url.clone()),
        None => (String::new(), String::new()),
    };

    let has_update = is_newer_version(current_version, &release.tag_name);

    Ok(AppUpdateInfo {
        current_version: current_version.to_string(),
        latest_version: release.tag_name,
        has_update,
        release_notes: release.body.unwrap_or_default(),
        download_url,
        asset_name,
        html_url: release.html_url,
    })
}

pub fn download_app_update(
    download_url: &str,
    mirror_prefix: &str,
    target_zip_path: &str,
) -> Result<String, String> {
    if download_url.trim().is_empty() {
        return Err("更新包下载地址为空".into());
    }

    progress::reset_cancel();

    let client = build_download_client()?;
    let final_url = apply_mirror(download_url, mirror_prefix);
    let label = download_url
        .split('?')
        .next()
        .and_then(|s| s.rsplit('/').next())
        .filter(|s| !s.is_empty())
        .unwrap_or("UniLex 更新包");

    let bytes = download_bytes_with_progress(&client, &final_url, label)?;

    progress::check_cancelled()?;
    progress::report("正在校验更新压缩包完整性...", 0, 0, 0);

    // 校验是否为合法 ZIP 包，防止镜像返回错误 HTML 页覆盖程序
    let archive = ZipArchive::new(Cursor::new(&bytes))
        .map_err(|e| format!("下载的更新文件不是有效的 ZIP 压缩包: {}", e))?;
    if archive.len() == 0 {
        return Err("下载的更新压缩包为空".into());
    }

    progress::report("正在保存更新包...", 0, 0, 0);
    let out_path = Path::new(target_zip_path);
    if let Some(parent) = out_path.parent() {
        fs::create_dir_all(parent).map_err(|e| format!("创建临时更新目录失败: {}", e))?;
    }

    let mut file = File::create(out_path).map_err(|e| format!("写入更新包失败: {}", e))?;
    file.write_all(&bytes)
        .map_err(|e| format!("保存更新包内容失败: {}", e))?;

    Ok(target_zip_path.to_string())
}

pub fn apply_mirror(url: &str, mirror_prefix: &str) -> String {
    let prefix = mirror_prefix.trim();
    if prefix.is_empty() {
        url.to_string()
    } else if prefix.ends_with('/') {
        format!("{}{}", prefix, url)
    } else {
        format!("{}/{}", prefix, url)
    }
}

fn parse_semver(v: &str) -> (u64, u64, u64) {
    let trimmed = v.trim().trim_start_matches(['v', 'V']);
    let core = trimmed.split('-').next().unwrap_or(trimmed);
    let mut parts = core.split('.').map(|s| s.parse::<u64>().unwrap_or(0));
    (
        parts.next().unwrap_or(0),
        parts.next().unwrap_or(0),
        parts.next().unwrap_or(0),
    )
}

fn is_newer_version(current: &str, latest: &str) -> bool {
    parse_semver(latest) > parse_semver(current)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn test_semver_compare() {
        assert!(is_newer_version("1.0.0", "v1.0.1"));
        assert!(is_newer_version("v1.2.9", "v1.10.0"));
        assert!(!is_newer_version("1.0.0", "v1.0.0"));
        assert!(!is_newer_version("1.2.0", "v1.1.9"));
    }

    #[test]
    fn test_apply_mirror() {
        assert_eq!(apply_mirror("https://a.com/x.zip", ""), "https://a.com/x.zip");
        assert_eq!(
            apply_mirror("https://a.com/x.zip", "https://ghfast.top"),
            "https://ghfast.top/https://a.com/x.zip"
        );
        assert_eq!(
            apply_mirror("https://a.com/x.zip", "https://ghfast.top/"),
            "https://ghfast.top/https://a.com/x.zip"
        );
    }
}
