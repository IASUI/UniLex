use crate::detector::{detect_unity_game, parse_unity_major, GameInfo};
use crate::installer::InstallConfig;
use serde::{Deserialize, Deserializer, Serialize};
use std::collections::HashMap;
use std::fs;
use std::path::Path;

#[derive(Serialize, Deserialize, Clone, Debug)]
pub struct IniEntry {
    pub section: String,
    pub key: String,
    pub value: String,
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

/// 兼容反序列化：当 JSON 字段显式为 `null` 时自动回退为默认值（例如空 Vec / 空 String）
pub fn deserialize_null_default<'de, D, T>(deserializer: D) -> Result<T, D::Error>
where
    T: Default + Deserialize<'de>,
    D: Deserializer<'de>,
{
    let opt = Option::deserialize(deserializer)?;
    Ok(opt.unwrap_or_default())
}

pub fn write_translator_ini(
    ini_path: &Path,
    cfg: &InstallConfig,
    info: &GameInfo,
) -> Result<(), String> {
    let is_legacy_unity = info
        .unity_version
        .as_deref()
        .and_then(parse_unity_major)
        .map(|m| m <= 4)
        .unwrap_or(false);

    // Unity 4.x 旧 Mono 2.0 不支持 TLS 1.2，自动升级为 FullNET GoogleTranslateCompat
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

    // Unity 4.x 不支持 Font.CreateDynamicFontFromOSFont，强制保护 OverrideFont 留空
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
        owned_updates.push((
            "DeepLLegitimate".into(),
            "ApiKey".into(),
            cfg.deepl_auth_key.trim().to_string(),
        ));
    }
    if !cfg.baidu_app_id.trim().is_empty() || !cfg.baidu_app_secret.trim().is_empty() {
        owned_updates.push((
            "Baidu".into(),
            "BaiduAppId".into(),
            cfg.baidu_app_id.trim().to_string(),
        ));
        owned_updates.push((
            "Baidu".into(),
            "BaiduAppSecret".into(),
            cfg.baidu_app_secret.trim().to_string(),
        ));
    }
    if !cfg.google_api_key.trim().is_empty() {
        owned_updates.push((
            "GoogleLegitimate".into(),
            "GoogleAPIKey".into(),
            cfg.google_api_key.trim().to_string(),
        ));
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

/// 读取游戏已有 INI 配置用于回填界面（自动兼容首行 UTF-8 BOM）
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
        reload_translations_on_file_change: get_bool(
            "Behaviour",
            "ReloadTranslationsOnFileChange",
            true,
        ),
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

/// 智能无损合并 INI 配置：保留已有注释、节与自定义键，仅更新或补充指定的键值
pub fn merge_ini_content(existing: &str, entries: &[(&str, &str, String)]) -> String {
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
                    if let Some(val) =
                        pending.remove(&(e_sec.to_lowercase(), e_key.to_lowercase()))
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

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn test_merge_ini_preserves_custom_keys_and_handles_bom() {
        let existing = "\u{feff}[Service]\r\nEndpoint=BingTranslate\r\nCustomKey=KeepMe\r\n\r\n[General]\r\nLanguage=ja\r\n";
        let updates = vec![
            ("Service", "Endpoint", "GoogleTranslateV2".to_string()),
            ("General", "Language", "zh-CN".to_string()),
            ("General", "FromLanguage", "en".to_string()),
            (
                "Behaviour",
                "FallbackFontTextMeshPro",
                "arialuni_sdf".to_string(),
            ),
        ];
        let merged = merge_ini_content(existing, &updates);
        assert!(merged.starts_with("[Service]\r\nEndpoint=GoogleTranslateV2"));
        assert!(merged.contains("CustomKey=KeepMe"));
        assert!(merged.contains("Language=zh-CN"));
        assert!(merged.contains("FromLanguage=en"));
        assert!(merged.contains("[Behaviour]\r\nFallbackFontTextMeshPro=arialuni_sdf"));
    }

    #[test]
    fn test_null_extra_ini_entries_deserializes_empty() {
        let json = r#"{"game_dir":"C:\\g","endpoint":"GoogleTranslateV2","from_lang":"ja","target_lang":"zh-CN","extra_ini_entries":null}"#;
        let cfg: InstallConfig = serde_json::from_str(json).expect("must accept null array");
        assert!(cfg.extra_ini_entries.is_empty());
    }
}
