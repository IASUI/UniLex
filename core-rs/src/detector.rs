use serde::Serialize;
use std::fs::{self, File};
use std::io::{Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};

#[derive(Serialize, Clone, Debug)]
pub struct GameInfo {
    pub game_dir: String,
    pub exe_name: Option<String>,
    pub data_dir_name: Option<String>,
    pub unity_version: Option<String>,
    pub arch: String,                  // "x64" | "x86" | "Unknown"
    pub backend: String,               // "Mono" | "IL2CPP" | "NotUnity"
    pub has_bepinex: bool,
    pub has_reipatcher: bool,
    pub has_melonloader: bool,
    pub has_xunity: bool,
    pub has_tmp: bool,
    pub has_config: bool,
    pub config_path: Option<String>,
    pub translation_dir: Option<String>,
    pub active_loader: String,         // "BepInEx" | "ReiPatcher" | "MelonLoader" | "None"
    pub recommended_loader: String,    // "BepInEx" | "BepInEx6BE" | "ReiPatcher" | "MelonMod" | "None"
    pub recommendation_reason: String,
    pub launch_target: Option<String>,
}

const IGNORED_EXE_SUBSTRINGS: &[&str] = &[
    "unitycrashhandler",
    "crashreport",
    "unins",
    "uninstall",
    "vc_redist",
    "dxsetup",
    "setupreipatcher",
    "reipatcher",
];

pub fn detect_unity_game(dir: &str) -> Result<GameInfo, String> {
    let trimmed = dir.trim();
    if trimmed.is_empty() {
        return Err("请先选择或输入 Unity 游戏根目录".into());
    }

    let root = Path::new(trimmed);
    if !root.is_dir() {
        return Err("指定的路径不是有效的文件夹".into());
    }

    // 1. 扫描 *_Data 目录以精准定位 Unity 主程序名、后端、TMP 组件与引擎版本
    let mut data_dir_path: Option<PathBuf> = None;
    let mut data_dir_name: Option<String> = None;
    let mut data_prefix: Option<String> = None;
    let mut has_managed = false;
    let mut has_il2cpp_data = false;
    let mut has_tmp = false;

    if let Ok(entries) = fs::read_dir(root) {
        for entry in entries.flatten() {
            let p = entry.path();
            if p.is_dir() {
                let folder_name = p.file_name().unwrap_or_default().to_string_lossy().to_string();
                if folder_name.ends_with("_Data") && folder_name.len() > 5 {
                    let managed_dir = p.join("Managed");
                    let is_mono_dir = managed_dir.join("Assembly-CSharp.dll").exists()
                        || managed_dir.join("UnityEngine.dll").exists()
                        || managed_dir.join("UnityEngine.CoreModule.dll").exists();
                    let is_il2cpp_dir = p.join("il2cpp_data").is_dir();

                    if is_mono_dir
                        || is_il2cpp_dir
                        || p.join("globalgamemanagers").exists()
                        || p.join("mainData").exists()
                        || p.join("data.unity3d").exists()
                    {
                        data_prefix = Some(folder_name.trim_end_matches("_Data").to_string());
                        data_dir_name = Some(folder_name);
                        data_dir_path = Some(p.clone());
                        if is_mono_dir {
                            has_managed = true;
                            has_tmp = managed_dir.join("Unity.TextMeshPro.dll").is_file()
                                || managed_dir.join("TextMeshPro-1.0.55.56.0b12.dll").is_file()
                                || fs::read_dir(&managed_dir)
                                    .map(|rd| {
                                        rd.flatten().any(|f| {
                                            f.file_name()
                                                .to_string_lossy()
                                                .to_lowercase()
                                                .contains("textmeshpro")
                                        })
                                    })
                                    .unwrap_or(false);
                        }
                        if is_il2cpp_dir {
                            has_il2cpp_data = true;
                            // IL2CPP 检查 global-metadata.dat 中是否引用 TextMeshPro
                            let meta = p.join("il2cpp_data").join("Metadata").join("global-metadata.dat");
                            if let Ok(mut mf) = File::open(&meta) {
                                let mut buf = Vec::new();
                                if mf.take(2 * 1024 * 1024).read_to_end(&mut buf).is_ok() {
                                    has_tmp = buf
                                        .windows(b"TextMeshPro".len())
                                        .any(|w| w == b"TextMeshPro");
                                }
                            }
                        }
                        break;
                    }
                }
            }
        }
    }

    // 2. 查找游戏主 exe
    let mut exe_path: Option<PathBuf> = None;
    if let Some(ref prefix) = data_prefix {
        let candidate = root.join(format!("{}.exe", prefix));
        if candidate.is_file() {
            exe_path = Some(candidate);
        } else if let Ok(entries) = fs::read_dir(root) {
            let target_lower = format!("{}.exe", prefix).to_lowercase();
            for entry in entries.flatten() {
                let p = entry.path();
                if p.is_file()
                    && p.file_name()
                        .unwrap_or_default()
                        .to_string_lossy()
                        .to_lowercase()
                        == target_lower
                {
                    exe_path = Some(p);
                    break;
                }
            }
        }
    }

    if exe_path.is_none() {
        if let Ok(entries) = fs::read_dir(root) {
            let mut candidates: Vec<PathBuf> = entries
                .flatten()
                .map(|e| e.path())
                .filter(|p| {
                    p.is_file()
                        && p.extension()
                            .and_then(|s| s.to_str())
                            .map(|ext| ext.eq_ignore_ascii_case("exe"))
                            .unwrap_or(false)
                })
                .filter(|p| {
                    let lower = p
                        .file_name()
                        .unwrap_or_default()
                        .to_string_lossy()
                        .to_lowercase();
                    !IGNORED_EXE_SUBSTRINGS.iter().any(|k| lower.contains(k))
                })
                .collect();
            candidates.sort();
            exe_path = candidates.into_iter().next();
        }
    }

    let (exe_name, arch) = match exe_path {
        Some(ref p) => {
            let name = p.file_name().unwrap_or_default().to_string_lossy().to_string();
            let a = detect_pe_arch(p).unwrap_or_else(|| "Unknown".into());
            (Some(name), a)
        }
        None => (None, "Unknown".to_string()),
    };

    // 3. 检测 Unity 引擎版本
    let unity_version = data_dir_path.as_deref().and_then(detect_unity_version);

    // 4. 判断 Mono 还是 IL2CPP
    let has_game_assembly = root.join("GameAssembly.dll").exists();
    let backend = if (has_game_assembly || has_il2cpp_data) && !has_managed {
        "IL2CPP"
    } else if has_managed {
        "Mono"
    } else {
        "NotUnity"
    }
    .to_string();

    // 5. 检测已安装的 Mod 加载器（MelonLoader / BepInEx / ReiPatcher）
    let bepinex_dir = root.join("BepInEx");
    let has_doorstop = root.join("winhttp.dll").exists()
        || root.join("doorstop_config.ini").exists();
    let has_bepinex = bepinex_dir.is_dir() && has_doorstop;

    let has_reipatcher = root.join("ReiPatcher").join("ReiPatcher.exe").is_file();

    let has_melonloader = root.join("MelonLoader").is_dir()
        && (root.join("version.dll").exists() || root.join("dobby.dll").exists());

    // 6. 全自动决策引擎：根据已装加载器 + 后端 + Unity 主版本选出最稳方案
    let unity_major = unity_version.as_deref().and_then(parse_unity_major);
    let (recommended_loader, recommendation_reason) = if backend == "NotUnity" {
        (
            "None".to_string(),
            "未检测到 Unity 特征文件，请确认选择的是游戏根目录。".to_string(),
        )
    } else if has_melonloader {
        (
            "MelonMod".to_string(),
            format!(
                "检测到游戏已安装 MelonLoader，自动匹配 XUnity-MelonMod ({}) 避免与 BepInEx 冲突。",
                backend
            ),
        )
    } else if backend == "Mono" && unity_major.map(|m| m <= 4).unwrap_or(false) {
        (
            "ReiPatcher".to_string(),
            format!(
                "检测到老版 Unity {} (旧 Mono)，自动选用 ReiPatcher + GoogleTranslateCompat（规避 BepInEx 5.4 闪退与老 Mono TLS 1.2 失败）。",
                unity_version.as_deref().unwrap_or("4.x")
            ),
        )
    } else if backend == "IL2CPP" && unity_major.map(|m| m >= 2022).unwrap_or(false) {
        (
            "BepInEx6BE".to_string(),
            format!(
                "检测到新版 Unity {} (IL2CPP)，自动拉取 builds.bepinex.dev 最新 BepInEx 6 Bleeding Edge 以避免预发布旧版闪退。",
                unity_version.as_deref().unwrap_or("2022+")
            ),
        )
    } else if backend == "IL2CPP" {
        (
            "BepInEx".to_string(),
            format!(
                "检测到 IL2CPP 后端 ({})，自动匹配 BepInEx 6 IL2CPP + XUnity-IL2CPP。",
                arch
            ),
        )
    } else {
        (
            "BepInEx".to_string(),
            format!(
                "检测到现代 Mono 后端 ({} / {})，自动匹配 BepInEx 5 + XUnity-BepInEx。",
                unity_version.as_deref().unwrap_or("Unity 5+"),
                arch
            ),
        )
    };

    // 7. 检查 XUnity / 配置 / 译文状态
    let plugins_dir = bepinex_dir.join("plugins");
    let has_bepinex_xunity = plugins_dir.join("XUnity.AutoTranslator").is_dir()
        || plugins_dir.join("XUnity.AutoTranslator.Plugin.Core.dll").is_file();
    let has_reipatcher_xunity = data_dir_path
        .as_ref()
        .map(|d| d.join("Managed").join("XUnity.AutoTranslator.Plugin.Core.dll").is_file())
        .unwrap_or(false);
    let mods_dir = root.join("Mods");
    let has_melon_xunity = mods_dir.join("XUnity.AutoTranslator").is_dir()
        || mods_dir.join("XUnity.AutoTranslator.Plugin.Core.dll").is_file()
        || mods_dir.join("XUnity.AutoTranslator.Plugin.Core.Il2Cpp.dll").is_file();
    let has_xunity = has_bepinex_xunity || has_reipatcher_xunity || has_melon_xunity;

    let active_loader = if has_melonloader {
        "MelonLoader"
    } else if has_bepinex {
        "BepInEx"
    } else if has_reipatcher {
        "ReiPatcher"
    } else {
        "None"
    }
    .to_string();

    let bep_cfg = bepinex_dir.join("config").join("AutoTranslatorConfig.ini");
    let rp_cfg = root.join("AutoTranslator").join("Config.ini");
    let melon_cfg = root.join("UserData").join("AutoTranslator").join("Config.ini");
    let config_path = [
        (has_bepinex, &bep_cfg),
        (has_melonloader, &melon_cfg),
        (true, &rp_cfg),
        (true, &bep_cfg),
        (true, &melon_cfg),
    ]
    .iter()
    .find(|(cond, p)| *cond && p.is_file())
    .map(|(_, p)| p.to_string_lossy().to_string());
    let has_config = config_path.is_some();

    let bep_trans = bepinex_dir.join("Translation");
    let rp_trans = root.join("AutoTranslator").join("Translation");
    let melon_trans = root.join("UserData").join("AutoTranslator").join("Translation");
    let translation_dir = [
        (has_bepinex, &bep_trans),
        (has_melonloader, &melon_trans),
        (true, &rp_trans),
        (true, &bep_trans),
        (true, &melon_trans),
    ]
    .iter()
    .find(|(cond, p)| *cond && p.is_dir())
    .map(|(_, p)| p.to_string_lossy().to_string());

    let mut launch_target = exe_name.clone();
    if has_reipatcher && !has_bepinex && !has_melonloader {
        if let Ok(entries) = fs::read_dir(root) {
            for entry in entries.flatten() {
                let p = entry.path();
                if p.is_file() {
                    let fname = p.file_name().unwrap_or_default().to_string_lossy().to_string();
                    if fname.to_lowercase().ends_with("(patch and run).lnk") {
                        launch_target = Some(fname);
                        break;
                    }
                }
            }
        }
    }

    Ok(GameInfo {
        game_dir: trimmed.to_string(),
        exe_name,
        data_dir_name,
        unity_version,
        arch,
        backend,
        has_bepinex,
        has_reipatcher,
        has_melonloader,
        has_xunity,
        has_tmp,
        has_config,
        config_path,
        translation_dir,
        active_loader,
        recommended_loader,
        recommendation_reason,
        launch_target,
    })
}

pub fn parse_unity_major(ver: &str) -> Option<u32> {
    ver.split('.').next()?.parse::<u32>().ok()
}

fn detect_unity_version(data_dir: &Path) -> Option<String> {
    let candidates = ["globalgamemanagers", "mainData", "data.unity3d", "level0"];
    for name in candidates {
        let p = data_dir.join(name);
        if let Ok(mut f) = File::open(&p) {
            let mut buf = [0u8; 4096];
            if let Ok(n) = f.read(&mut buf) {
                if let Some(v) = extract_unity_version_from_bytes(&buf[..n]) {
                    return Some(v);
                }
            }
        }
    }
    None
}

fn extract_unity_version_from_bytes(bytes: &[u8]) -> Option<String> {
    let mut i = 0;
    while i < bytes.len() {
        if bytes[i].is_ascii_digit() {
            let start = i;
            let mut end = i;
            while end < bytes.len()
                && (bytes[end].is_ascii_alphanumeric() || bytes[end] == b'.')
                && end - start < 24
            {
                end += 1;
            }
            if let Ok(candidate) = std::str::from_utf8(&bytes[start..end]) {
                if is_valid_unity_version(candidate) {
                    return Some(candidate.to_string());
                }
            }
            i = end;
        } else {
            i += 1;
        }
    }
    None
}

fn is_valid_unity_version(s: &str) -> bool {
    let parts: Vec<&str> = s.split('.').collect();
    if parts.len() != 3 {
        return false;
    }
    match parts[0].parse::<u32>() {
        Ok(v) if (3..=6).contains(&v) || (2017..=2035).contains(&v) || (6000..=7000).contains(&v) => {}
        _ => return false,
    }
    if parts[1].is_empty() || !parts[1].bytes().all(|b| b.is_ascii_digit()) {
        return false;
    }
    let p2 = parts[2].as_bytes();
    let mut idx = 0;
    while idx < p2.len() && p2[idx].is_ascii_digit() {
        idx += 1;
    }
    if idx == 0 || idx >= p2.len() {
        return false;
    }
    if !matches!(p2[idx], b'f' | b'p' | b'b' | b'a' | b'c') {
        return false;
    }
    let rest = &p2[idx + 1..];
    !rest.is_empty() && rest.iter().all(|b| b.is_ascii_digit())
}

fn detect_pe_arch(exe_path: &Path) -> Option<String> {
    let mut file = File::open(exe_path).ok()?;
    let mut dos = [0u8; 64];
    file.read_exact(&mut dos).ok()?;
    if &dos[0..2] != b"MZ" {
        return None;
    }
    let pe_offset = u32::from_le_bytes([dos[60], dos[61], dos[62], dos[63]]) as u64;
    file.seek(SeekFrom::Start(pe_offset)).ok()?;
    let mut pe_header = [0u8; 6];
    file.read_exact(&mut pe_header).ok()?;
    if &pe_header[0..4] != b"PE\0\0" {
        return None;
    }
    let machine = u16::from_le_bytes([pe_header[4], pe_header[5]]);
    match machine {
        0x8664 => Some("x64".into()),
        0x014c => Some("x86".into()),
        _ => Some("Unknown".into()),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn test_extract_unity_version() {
        assert_eq!(
            extract_unity_version_from_bytes(b"\x00\x01\x7b4.6.0f3\x00\x00foo"),
            Some("4.6.0f3".to_string())
        );
        assert_eq!(
            extract_unity_version_from_bytes(b"hdr\x002022.3.15f1\x00rest"),
            Some("2022.3.15f1".to_string())
        );
        assert_eq!(
            extract_unity_version_from_bytes(b"\x006000.0.23f1\x00"),
            Some("6000.0.23f1".to_string())
        );
    }
}
