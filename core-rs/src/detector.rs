use serde::Serialize;
use std::fs::{self, File};
use std::io::{Read, Seek, SeekFrom};
use std::path::{Path, PathBuf};

#[derive(Serialize, Clone, Debug)]
pub struct GameInfo {
    pub game_dir: String,
    pub exe_name: Option<String>,
    pub data_dir_name: Option<String>,
    pub arch: String,       // "x64" | "x86" | "Unknown"
    pub backend: String,    // "Mono" | "IL2CPP" | "NotUnity"
    pub has_bepinex: bool,
    pub has_xunity: bool,
    pub has_config: bool,
    pub translation_dir: Option<String>,
}

const IGNORED_EXE_SUBSTRINGS: &[&str] = &[
    "unitycrashhandler",
    "crashreport",
    "unins",
    "uninstall",
    "vc_redist",
    "dxsetup",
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

    // 1. 扫描 *_Data 目录以精准定位 Unity 主程序名及 Managed 后端
    let mut data_dir_name: Option<String> = None;
    let mut data_prefix: Option<String> = None;
    let mut has_managed = false;
    let mut has_il2cpp_data = false;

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

                    if is_mono_dir || is_il2cpp_dir || p.join("globalgamemanagers").exists() || p.join("data.unity3d").exists() {
                        data_prefix = Some(folder_name.trim_end_matches("_Data").to_string());
                        data_dir_name = Some(folder_name);
                        if is_mono_dir {
                            has_managed = true;
                        }
                        if is_il2cpp_dir {
                            has_il2cpp_data = true;
                        }
                        break;
                    }
                }
            }
        }
    }

    // 2. 查找游戏主 exe：优先匹配 <DataPrefix>.exe，其次扫描根目录 .exe（不区分大小写，排除崩溃处理/卸载程序）
    let mut exe_path: Option<PathBuf> = None;
    if let Some(ref prefix) = data_prefix {
        let candidate = root.join(format!("{}.exe", prefix));
        if candidate.is_file() {
            exe_path = Some(candidate);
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

    // 3. 判断 Mono 还是 IL2CPP
    let has_game_assembly = root.join("GameAssembly.dll").exists();
    let backend = if (has_game_assembly || has_il2cpp_data) && !has_managed {
        "IL2CPP"
    } else if has_managed {
        "Mono"
    } else {
        "NotUnity"
    }
    .to_string();

    // 4. 检查现有 BepInEx / XUnity / 配置 / 译文目录状态
    let bepinex_dir = root.join("BepInEx");
    let has_doorstop = root.join("winhttp.dll").exists()
        || root.join("doorstop_config.ini").exists()
        || root.join("version.dll").exists();
    let has_bepinex = bepinex_dir.is_dir() && has_doorstop;

    let plugins_dir = bepinex_dir.join("plugins");
    let has_xunity = plugins_dir.join("XUnity.AutoTranslator").is_dir()
        || plugins_dir.join("XUnity.AutoTranslator.Plugin.Core.dll").is_file();

    let has_config = bepinex_dir
        .join("config")
        .join("AutoTranslatorConfig.ini")
        .is_file();

    let trans_path = bepinex_dir.join("Translation");
    let translation_dir = if trans_path.is_dir() {
        Some(trans_path.to_string_lossy().to_string())
    } else {
        None
    };

    Ok(GameInfo {
        game_dir: trimmed.to_string(),
        exe_name,
        data_dir_name,
        arch,
        backend,
        has_bepinex,
        has_xunity,
        has_config,
        translation_dir,
    })
}

/// 读取 PE Header 判断 x64 (0x8664) 或 x86 (0x014c)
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
