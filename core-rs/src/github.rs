use crate::progress::{self, download_bytes_with_progress};
use reqwest::blocking::{Client, Response};
use reqwest::redirect;
use serde::{Deserialize, Serialize};
use std::fs::{self, File};
use std::io::{Cursor, Write};
use std::path::Path;
use std::thread;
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

#[derive(Deserialize, Clone, Debug)]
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
    #[serde(default)]
    pub xunity_melon_url: String,
    #[serde(default)]
    pub xunity_melon_il2cpp_url: String,
    #[serde(default)]
    pub tmp_font_bundle_url: String,
    pub bepinex5_version: String,
    pub bepinex5_x64_url: String,
    pub bepinex5_x86_url: String,
    pub bepinex6_il2cpp_version: String,
    pub bepinex6_il2cpp_x64_url: String,
    pub bepinex6_il2cpp_x86_url: String,
    #[serde(default)]
    pub bepinex6_be_version: String,
    #[serde(default)]
    pub bepinex6_be_il2cpp_x64_url: String,
    #[serde(default)]
    pub bepinex6_be_il2cpp_x86_url: String,
}

#[derive(Serialize)]
pub struct AppUpdateInfo {
    pub current_version: String,
    pub latest_version: String,
    pub has_update: bool,
    pub is_prerelease: bool,
    pub release_notes: String,
    pub download_url: String,
    pub asset_name: String,
    pub html_url: String,
}

pub fn build_api_client() -> Result<Client, String> {
    Client::builder()
        .user_agent("UniLex/1.2")
        .pool_max_idle_per_host(0)
        .connect_timeout(Duration::from_secs(12))
        .timeout(Duration::from_secs(25))
        .build()
        .map_err(|e| format!("创建 HTTP 客户端失败: {}", e))
}

fn build_no_redirect_client() -> Result<Client, String> {
    Client::builder()
        .user_agent("UniLex/1.2")
        .pool_max_idle_per_host(0)
        .redirect(redirect::Policy::none())
        .connect_timeout(Duration::from_secs(12))
        .timeout(Duration::from_secs(20))
        .build()
        .map_err(|e| format!("创建 HTTP 客户端失败: {}", e))
}

pub fn build_download_client() -> Result<Client, String> {
    Client::builder()
        .user_agent("UniLex/1.2")
        .pool_max_idle_per_host(0)
        .connect_timeout(Duration::from_secs(15))
        .timeout(Duration::from_secs(300))
        .build()
        .map_err(|e| format!("创建 HTTP 下载客户端失败: {}", e))
}

fn get_with_retry(
    client: &Client,
    url: &str,
    accept: Option<&str>,
    label: &str,
) -> Result<Response, String> {
    let mut last_err = String::new();
    for attempt in 1..=3 {
        let mut req = client.get(url);
        if let Some(a) = accept {
            req = req.header("Accept", a);
        }
        match req.send() {
            Ok(resp) => return Ok(resp),
            Err(e) => {
                last_err = e.to_string();
                if attempt < 3 {
                    thread::sleep(Duration::from_millis(450 * attempt as u64));
                }
            }
        }
    }
    Err(format!("请求 {} 失败（已重试 3 次）: {}", label, last_err))
}

fn fetch_json<T: for<'de> Deserialize<'de>>(
    client: &Client,
    url: &str,
    label: &str,
) -> Result<T, String> {
    let resp = get_with_retry(client, url, Some("application/vnd.github+json"), label)?;

    let status = resp.status();
    if !status.is_success() {
        if status.as_u16() == 403 {
            return Err(format!("请求 {} 被 GitHub API 限流 (HTTP 403)", label));
        }
        return Err(format!(
            "请求 {} 返回异常状态码: HTTP {}",
            label,
            status.as_u16()
        ));
    }

    resp.json::<T>()
        .map_err(|e| format!("解析 {} JSON 失败: {}", label, e))
}

/// 从 GitHub 网页端 expanded_assets HTML 中提取所有真实下载链接（完全不受 api.github.com 60次/小时 限流影响）
fn parse_expanded_assets_html(html: &str) -> Vec<GhAsset> {
    let mut assets = Vec::new();
    let mut seen = Vec::new();
    let needle = "href=\"/";
    let mut pos = 0;

    while let Some(found) = html[pos..].find(needle) {
        let start = pos + found + 6; // 指向 '/'
        if let Some(end_rel) = html[start..].find('"') {
            let href = &html[start..start + end_rel];
            if href.contains("/releases/download/") {
                let full_url = format!("https://github.com{}", href);
                if !seen.contains(&full_url) {
                    let raw_name = href.rsplit('/').next().unwrap_or_default();
                    let name = raw_name.split('?').next().unwrap_or(raw_name).to_string();
                    if !name.is_empty() {
                        seen.push(full_url.clone());
                        assets.push(GhAsset {
                            name,
                            browser_download_url: full_url,
                        });
                    }
                }
            }
            pos = start + end_rel + 1;
        } else {
            break;
        }
    }

    assets
}

fn fetch_tag_assets_via_web(
    client: &Client,
    owner: &str,
    repo: &str,
    tag: &str,
) -> Result<Vec<GhAsset>, String> {
    let url = format!(
        "https://github.com/{}/{}/releases/expanded_assets/{}",
        owner, repo, tag
    );
    let label = format!("{}/{} 附件列表", owner, repo);
    let resp = get_with_retry(client, &url, None, &label)?;

    if !resp.status().is_success() {
        return Err(format!(
            "获取 {} 返回 HTTP {}",
            label,
            resp.status().as_u16()
        ));
    }

    let html = resp
        .text()
        .map_err(|e| format!("读取附件列表内容失败: {}", e))?;
    Ok(parse_expanded_assets_html(&html))
}

/// 通过 `https://github.com/{owner}/{repo}/releases/latest` 的 302 Location 头获取最新 Tag（无 API 限流、无需下载大 HTML）
/// 返回 `Ok(None)` 表示该仓库尚未发布任何 Release。
fn fetch_latest_release_via_web(
    client: &Client,
    owner: &str,
    repo: &str,
) -> Result<Option<GhRelease>, String> {
    let no_redir = build_no_redirect_client()?;
    let latest_url = format!("https://github.com/{}/{}/releases/latest", owner, repo);
    let label = format!("{}/{} 最新 Release", owner, repo);
    let resp = get_with_retry(&no_redir, &latest_url, None, &label)?;

    let status = resp.status();
    if status.as_u16() == 404 {
        return Ok(None);
    }

    let target_url = if status.is_redirection() {
        resp.headers()
            .get(reqwest::header::LOCATION)
            .and_then(|v| v.to_str().ok())
            .unwrap_or("")
            .to_string()
    } else if status.is_success() {
        resp.url().as_str().to_string()
    } else {
        return Err(format!(
            "访问 {} 返回 HTTP {}",
            label,
            status.as_u16()
        ));
    };

    let tag_marker = "/releases/tag/";
    let tag = match target_url.find(tag_marker) {
        Some(idx) => {
            let tail = &target_url[idx + tag_marker.len()..];
            tail.split(['?', '#']).next().unwrap_or("").trim().to_string()
        }
        None => return Ok(None),
    };

    if tag.is_empty() {
        return Ok(None);
    }

    let assets = fetch_tag_assets_via_web(client, owner, repo, &tag)?;
    let html_url = if target_url.starts_with("http") {
        target_url
    } else {
        format!("https://github.com{}", target_url)
    };
    Ok(Some(GhRelease {
        tag_name: tag,
        html_url,
        body: None,
        prerelease: false,
        assets,
    }))
}

/// 优先走无 API 限流的 GitHub 网页通道，失败时自动回退至 api.github.com
fn fetch_latest_release_resilient(
    client: &Client,
    owner: &str,
    repo: &str,
    label: &str,
) -> Result<Option<GhRelease>, String> {
    match fetch_latest_release_via_web(client, owner, repo) {
        Ok(rel_opt) => Ok(rel_opt),
        Err(web_err) => {
            let api_url = format!(
                "https://api.github.com/repos/{}/{}/releases/latest",
                owner, repo
            );
            let resp = client
                .get(&api_url)
                .header("Accept", "application/vnd.github+json")
                .send()
                .map_err(|api_err| {
                    format!(
                        "获取 {} 失败（网页通道: {}；API 通道: {}）",
                        label, web_err, api_err
                    )
                })?;

            if resp.status().as_u16() == 404 {
                return Ok(None);
            }
            if !resp.status().is_success() {
                return Err(format!(
                    "获取 {} 失败（网页通道: {}；API 状态码: HTTP {}）",
                    label,
                    web_err,
                    resp.status().as_u16()
                ));
            }
            let rel = resp
                .json::<GhRelease>()
                .map_err(|e| format!("解析 {} JSON 失败: {}", label, e))?;
            Ok(Some(rel))
        }
    }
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

fn parse_bepinex_be_html(html: &str) -> (String, String, String) {
    let mut version = String::new();
    let mut x64_url = String::new();
    let mut x86_url = String::new();

    let needle = "href=\"";
    let mut pos = 0;
    while let Some(found) = html[pos..].find(needle) {
        let start = pos + found + needle.len();
        if let Some(end_rel) = html[start..].find('"') {
            let href = &html[start..start + end_rel];
            if href.contains("BepInEx-Unity.IL2CPP-win-") && href.ends_with(".zip") {
                let full = if href.starts_with("http") {
                    href.to_string()
                } else if href.starts_with('/') {
                    format!("https://builds.bepinex.dev{}", href)
                } else {
                    format!("https://builds.bepinex.dev/{}", href)
                };

                if x64_url.is_empty() && href.contains("win-x64") {
                    x64_url = full;
                    if version.is_empty() {
                        if let Some(idx) = href.find("6.0.0-be.") {
                            let tail = &href[idx..];
                            let v = tail
                                .split(['+', '%', '.'])
                                .take(4)
                                .collect::<Vec<_>>()
                                .join(".");
                            version = v;
                        }
                    }
                } else if x86_url.is_empty() && href.contains("win-x86") {
                    x86_url = full;
                }
                if !x64_url.is_empty() && !x86_url.is_empty() {
                    break;
                }
            }
            pos = start + end_rel + 1;
        } else {
            break;
        }
    }

    (version, x64_url, x86_url)
}

fn fetch_bepinex6_be(client: &Client) -> (String, String, String) {
    if let Ok(resp) = get_with_retry(
        client,
        "https://builds.bepinex.dev/projects/bepinex_be",
        None,
        "BepInEx 6 Bleeding Edge",
    ) {
        if resp.status().is_success() {
            if let Ok(html) = resp.text() {
                return parse_bepinex_be_html(&html);
            }
        }
    }
    (String::new(), String::new(), String::new())
}

pub fn check_github_updates() -> Result<UpdateInfo, String> {
    let client = build_api_client()?;

    let xunity = fetch_latest_release_resilient(
        &client,
        "bbepis",
        "XUnity.AutoTranslator",
        "XUnity.AutoTranslator 更新",
    )?
    .ok_or_else(|| "未找到 XUnity.AutoTranslator Release".to_string())?;

    let bepinex5 = fetch_latest_release_resilient(
        &client,
        "BepInEx",
        "BepInEx",
        "BepInEx 5 更新",
    )?
    .ok_or_else(|| "未找到 BepInEx Release".to_string())?;

    // 尝试查找最新包含 Unity.IL2CPP Windows 构建的 BepInEx 6 预发布版；
    // 若 api.github.com 限流 403，自动通过网页通道兜底获取 v6.0.0-pre.2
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

    if bepinex6_il2cpp_x64_url.is_empty() && bepinex6_il2cpp_x86_url.is_empty() {
        let fallback_tag = "v6.0.0-pre.2";
        if let Ok(assets) = fetch_tag_assets_via_web(&client, "BepInEx", "BepInEx", fallback_tag) {
            let x64 = find_asset_url(&assets, &["Unity.IL2CPP", "win-x64", ".zip"], &[]);
            let x86 = find_asset_url(&assets, &["Unity.IL2CPP", "win-x86", ".zip"], &[]);
            if !x64.is_empty() || !x86.is_empty() {
                bepinex6_il2cpp_version = fallback_tag.to_string();
                bepinex6_il2cpp_x64_url = x64;
                bepinex6_il2cpp_x86_url = x86;
            }
        }
    }

    let (bepinex6_be_version, bepinex6_be_il2cpp_x64_url, bepinex6_be_il2cpp_x86_url) =
        fetch_bepinex6_be(&client);

    Ok(UpdateInfo {
        xunity_version: xunity.tag_name,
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
        xunity_melon_url: find_asset_url(
            &xunity.assets,
            &["XUnity.AutoTranslator-MelonMod", ".zip"],
            &["IL2CPP"],
        ),
        xunity_melon_il2cpp_url: find_asset_url(
            &xunity.assets,
            &["XUnity.AutoTranslator-MelonMod-IL2CPP", ".zip"],
            &[],
        ),
        tmp_font_bundle_url: find_asset_url(&xunity.assets, &["TMP_Font_AssetBundles"], &[]),
        bepinex5_version: bepinex5.tag_name,
        bepinex5_x64_url: find_asset_url(&bepinex5.assets, &["win_x64", ".zip"], &[]),
        bepinex5_x86_url: find_asset_url(&bepinex5.assets, &["win_x86", ".zip"], &[]),
        bepinex6_il2cpp_version,
        bepinex6_il2cpp_x64_url,
        bepinex6_il2cpp_x86_url,
        bepinex6_be_version,
        bepinex6_be_il2cpp_x64_url,
        bepinex6_be_il2cpp_x86_url,
    })
}

fn is_running_standalone_build() -> bool {
    std::env::current_exe()
        .ok()
        .and_then(|p| p.parent().map(|d| d.to_path_buf()))
        .map(|app_dir| {
            app_dir.join("coreclr.dll").is_file()
                || app_dir.join("Microsoft.ui.xaml.dll").is_file()
        })
        .unwrap_or(false)
}

fn select_app_update_asset<'a>(assets: &'a [GhAsset], is_standalone: bool) -> Option<&'a GhAsset> {
    if is_standalone {
        assets
            .iter()
            .find(|a| {
                let n = a.name.to_ascii_lowercase();
                n.contains("standalone") && n.contains("win-x64") && n.ends_with(".zip")
            })
            .or_else(|| {
                assets.iter().find(|a| {
                    let n = a.name.to_ascii_lowercase();
                    n.contains("win-x64") && n.ends_with(".zip")
                })
            })
            .or_else(|| assets.iter().find(|a| a.name.ends_with(".zip")))
    } else {
        assets
            .iter()
            .find(|a| {
                let n = a.name.to_ascii_lowercase();
                n.contains("portable") && n.contains("win-x64") && n.ends_with(".zip")
            })
            .or_else(|| {
                assets.iter().find(|a| {
                    let n = a.name.to_ascii_lowercase();
                    n.contains("win-x64") && !n.contains("standalone") && n.ends_with(".zip")
                })
            })
            .or_else(|| {
                assets.iter().find(|a| {
                    let n = a.name.to_ascii_lowercase();
                    n.contains("win-x64") && n.ends_with(".zip")
                })
            })
            .or_else(|| assets.iter().find(|a| a.name.ends_with(".zip")))
    }
}

fn fetch_newest_any_release_via_web(
    client: &Client,
    owner: &str,
    repo: &str,
) -> Result<Option<GhRelease>, String> {
    let url = format!("https://github.com/{}/{}/releases", owner, repo);
    let label = format!("{}/{} 全部 Release（含测试版）", owner, repo);
    let resp = get_with_retry(client, &url, None, &label)?;
    if resp.status().as_u16() == 404 {
        return Ok(None);
    }
    if !resp.status().is_success() {
        return Err(format!("获取 {} 返回 HTTP {}", label, resp.status().as_u16()));
    }
    let html = resp
        .text()
        .map_err(|e| format!("读取 {} 页面失败: {}", label, e))?;

    let marker = format!("/{}/{}/releases/tag/", owner, repo);
    let marker_lower = marker.to_ascii_lowercase();
    let html_lower = html.to_ascii_lowercase();

    let mut pos = 0;
    let mut best_tag: Option<String> = None;
    while let Some(idx) = html_lower[pos..].find(&marker_lower) {
        let start = pos + idx + marker.len();
        if let Some(end_rel) = html[start..].find(['"', '\'', '?', '#', '<']) {
            let candidate = html[start..start + end_rel].trim().to_string();
            if !candidate.is_empty() {
                if best_tag
                    .as_deref()
                    .map(|cur| is_newer_version(cur, &candidate))
                    .unwrap_or(true)
                {
                    best_tag = Some(candidate);
                }
            }
            pos = start + end_rel;
        } else {
            break;
        }
    }

    let tag = match best_tag {
        Some(t) => t,
        None => return Ok(None),
    };

    let assets = fetch_tag_assets_via_web(client, owner, repo, &tag)?;
    let prerelease = tag.contains('-');
    Ok(Some(GhRelease {
        tag_name: tag.clone(),
        html_url: format!("https://github.com/{}/{}/releases/tag/{}", owner, repo, tag),
        body: None,
        prerelease,
        assets,
    }))
}

fn fetch_newest_any_release_resilient(
    client: &Client,
    owner: &str,
    repo: &str,
    label: &str,
) -> Result<Option<GhRelease>, String> {
    match fetch_newest_any_release_via_web(client, owner, repo) {
        Ok(Some(rel)) => Ok(Some(rel)),
        Ok(None) => Ok(None),
        Err(web_err) => {
            let api_url = format!(
                "https://api.github.com/repos/{}/{}/releases?per_page=5",
                owner, repo
            );
            match fetch_json::<Vec<GhRelease>>(client, &api_url, label) {
                Ok(list) => Ok(list.into_iter().next()),
                Err(api_err) => Err(format!("{}；API 回退也失败：{}", web_err, api_err)),
            }
        }
    }
}

pub fn check_app_update(
    owner: &str,
    repo: &str,
    current_version: &str,
    include_prerelease: bool,
) -> Result<AppUpdateInfo, String> {
    let owner = owner.trim();
    let repo = repo.trim();
    if owner.is_empty() || repo.is_empty() {
        return Err("更新仓库配置不能为空".into());
    }

    let client = build_api_client()?;
    let rel_opt = if include_prerelease {
        fetch_newest_any_release_resilient(&client, owner, repo, "UniLex 测试版更新")?
    } else {
        fetch_latest_release_resilient(&client, owner, repo, "UniLex 应用更新")?
    };

    let release = match rel_opt {
        Some(r) => {
            // 正式版通道严格隔离：绝不把预发布版当作正式版推送
            if !include_prerelease && (r.prerelease || r.tag_name.contains('-')) {
                return Ok(AppUpdateInfo {
                    current_version: current_version.to_string(),
                    latest_version: current_version.to_string(),
                    has_update: false,
                    is_prerelease: false,
                    release_notes: String::new(),
                    download_url: String::new(),
                    asset_name: String::new(),
                    html_url: format!("https://github.com/{}/{}/releases", owner, repo),
                });
            }
            r
        }
        None => {
            return Ok(AppUpdateInfo {
                current_version: current_version.to_string(),
                latest_version: current_version.to_string(),
                has_update: false,
                is_prerelease: false,
                release_notes: String::new(),
                download_url: String::new(),
                asset_name: String::new(),
                html_url: format!("https://github.com/{}/{}/releases", owner, repo),
            });
        }
    };

    let asset = select_app_update_asset(&release.assets, is_running_standalone_build());

    let (asset_name, download_url) = match asset {
        Some(a) => (a.name.clone(), a.browser_download_url.clone()),
        None => (String::new(), String::new()),
    };

    let has_update = is_newer_version(current_version, &release.tag_name);
    let is_prerelease = release.prerelease || release.tag_name.contains('-');

    Ok(AppUpdateInfo {
        current_version: current_version.to_string(),
        latest_version: release.tag_name,
        has_update,
        is_prerelease,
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

fn parse_semver_full(v: &str) -> ((u64, u64, u64), Option<String>) {
    let trimmed = v.trim().trim_start_matches(['v', 'V']);
    let no_build = trimmed.split('+').next().unwrap_or(trimmed);
    let (core, pre) = match no_build.split_once('-') {
        Some((c, p)) if !p.is_empty() => (c, Some(p.to_ascii_lowercase())),
        _ => (no_build, None),
    };
    let mut parts = core.split('.').map(|s| s.parse::<u64>().unwrap_or(0));
    let tuple = (
        parts.next().unwrap_or(0),
        parts.next().unwrap_or(0),
        parts.next().unwrap_or(0),
    );
    (tuple, pre)
}

fn compare_prerelease(a: &str, b: &str) -> std::cmp::Ordering {
    let mut ia = a.split('.');
    let mut ib = b.split('.');
    loop {
        match (ia.next(), ib.next()) {
            (None, None) => return std::cmp::Ordering::Equal,
            (None, Some(_)) => return std::cmp::Ordering::Less,
            (Some(_), None) => return std::cmp::Ordering::Greater,
            (Some(sa), Some(sb)) => {
                let ord = match (sa.parse::<u64>(), sb.parse::<u64>()) {
                    (Ok(na), Ok(nb)) => na.cmp(&nb),
                    _ => sa.cmp(sb),
                };
                if ord != std::cmp::Ordering::Equal {
                    return ord;
                }
            }
        }
    }
}

fn is_newer_version(current: &str, latest: &str) -> bool {
    let (c_core, c_pre) = parse_semver_full(current);
    let (l_core, l_pre) = parse_semver_full(latest);
    if l_core != c_core {
        return l_core > c_core;
    }
    match (c_pre, l_pre) {
        (Some(_), None) => true,  // 1.5.0-beta.1 -> 1.5.0 正式版更高
        (None, Some(_)) => false, // 1.5.0 -> 1.5.0-beta.1 不算更新
        (None, None) => false,
        (Some(cp), Some(lp)) => compare_prerelease(&lp, &cp) == std::cmp::Ordering::Greater,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn test_semver_compare() {
        assert!(is_newer_version("1.0.0", "v1.0.1"));
        assert!(is_newer_version("1.1.1", "v1.2.0"));
        assert!(is_newer_version("v1.2.9", "v1.10.0"));
        assert!(!is_newer_version("1.0.0", "v1.0.0"));
        assert!(!is_newer_version("1.2.0", "v1.1.9"));
        // SemVer 预发布版本对比
        assert!(is_newer_version("1.4.0", "v1.5.0-beta.1"));
        assert!(is_newer_version("1.5.0-beta.1", "v1.5.0-beta.2"));
        assert!(is_newer_version("1.5.0-beta.2", "v1.5.0-beta.10"));
        assert!(is_newer_version("1.5.0-beta.1", "v1.5.0"));
        assert!(!is_newer_version("1.5.0", "v1.5.0-beta.1"));
        assert!(!is_newer_version("1.5.0-beta.1", "v1.5.0-beta.1"));
    }

    #[test]
    fn test_parse_expanded_assets_html() {
        let html = r#"
            <a href="/IASUI/UniLex/releases/download/v1.2.0/UniLex-Portable-win-x64.zip">zip</a>
            <a href="/IASUI/UniLex/releases/download/v1.2.0/UniLex-Setup-win-x64.exe">exe</a>
            <a href="/IASUI/UniLex/releases/download/v1.2.0/UniLex-Portable-win-x64.zip">dup</a>
        "#;
        let assets = parse_expanded_assets_html(html);
        assert_eq!(assets.len(), 2);
        assert_eq!(assets[0].name, "UniLex-Portable-win-x64.zip");
        assert_eq!(
            assets[0].browser_download_url,
            "https://github.com/IASUI/UniLex/releases/download/v1.2.0/UniLex-Portable-win-x64.zip"
        );
    }

    #[test]
    fn test_select_app_update_asset() {
        let assets = vec![
            GhAsset {
                name: "UniLex-Standalone-win-x64.zip".into(),
                browser_download_url: "https://example.com/standalone.zip".into(),
            },
            GhAsset {
                name: "UniLex-Portable-win-x64.zip".into(),
                browser_download_url: "https://example.com/portable.zip".into(),
            },
            GhAsset {
                name: "UniLex-Setup-win-x64.exe".into(),
                browser_download_url: "https://example.com/setup.exe".into(),
            },
        ];
        assert_eq!(
            select_app_update_asset(&assets, false).map(|a| a.name.as_str()),
            Some("UniLex-Portable-win-x64.zip")
        );
        assert_eq!(
            select_app_update_asset(&assets, true).map(|a| a.name.as_str()),
            Some("UniLex-Standalone-win-x64.zip")
        );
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
