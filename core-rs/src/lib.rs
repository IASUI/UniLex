mod cache;
mod detector;
mod github;
mod ini;
mod installer;
mod progress;
mod tmp_font;

use serde::Serialize;
use std::ffi::{CStr, CString};
use std::os::raw::c_char;
use std::panic::{catch_unwind, AssertUnwindSafe};

#[derive(Serialize)]
struct ApiResponse<T: Serialize> {
    ok: bool,
    data: Option<T>,
    error: Option<String>,
}

fn to_c_json<T: Serialize>(res: Result<T, String>) -> *mut c_char {
    let payload = match res {
        Ok(data) => ApiResponse {
            ok: true,
            data: Some(data),
            error: None,
        },
        Err(err) => ApiResponse {
            ok: false,
            data: None,
            error: Some(err),
        },
    };
    let json = serde_json::to_string(&payload)
        .unwrap_or_else(|_| r#"{"ok":false,"data":null,"error":"JSON 序列化失败"}"#.into());
    let sanitized = json.replace('\0', "");
    CString::new(sanitized)
        .unwrap_or_else(|_| CString::new(r#"{"ok":false,"error":"CString 构造失败"}"#).unwrap())
        .into_raw()
}

fn ffi_guard<T: Serialize, F: FnOnce() -> Result<T, String>>(f: F) -> *mut c_char {
    match catch_unwind(AssertUnwindSafe(f)) {
        Ok(res) => to_c_json(res),
        Err(_) => to_c_json::<()>(Err("Rust 内核发生未预期异常 (panic intercepted)".into())),
    }
}

fn from_c_str(ptr: *const c_char) -> String {
    if ptr.is_null() {
        return String::new();
    }
    unsafe { CStr::from_ptr(ptr).to_string_lossy().into_owned() }
}

#[no_mangle]
pub extern "C" fn detect_game(dir_ptr: *const c_char) -> *mut c_char {
    ffi_guard(|| detector::detect_unity_game(&from_c_str(dir_ptr)))
}

#[no_mangle]
pub extern "C" fn check_updates() -> *mut c_char {
    ffi_guard(github::check_github_updates)
}

#[no_mangle]
pub extern "C" fn install_and_configure(config_json_ptr: *const c_char) -> *mut c_char {
    ffi_guard(|| {
        let raw = from_c_str(config_json_ptr);
        let cfg = serde_json::from_str::<installer::InstallConfig>(&raw)
            .map_err(|e| format!("配置 JSON 解析失败: {}", e))?;
        installer::install_and_configure(cfg)
    })
}

#[no_mangle]
pub extern "C" fn save_config_only(config_json_ptr: *const c_char) -> *mut c_char {
    ffi_guard(|| {
        let raw = from_c_str(config_json_ptr);
        let cfg = serde_json::from_str::<installer::InstallConfig>(&raw)
            .map_err(|e| format!("配置 JSON 解析失败: {}", e))?;
        installer::save_config_only(cfg)
    })
}

#[no_mangle]
pub extern "C" fn read_game_config(dir_ptr: *const c_char) -> *mut c_char {
    ffi_guard(|| installer::read_game_config(&from_c_str(dir_ptr)))
}

#[no_mangle]
pub extern "C" fn uninstall_l10n(config_json_ptr: *const c_char) -> *mut c_char {
    ffi_guard(|| {
        let raw = from_c_str(config_json_ptr);
        let cfg = if raw.trim_start().starts_with('{') {
            serde_json::from_str::<installer::UninstallConfig>(&raw)
                .map_err(|e| format!("卸载参数 JSON 解析失败: {}", e))?
        } else {
            installer::UninstallConfig {
                game_dir: raw,
                backup_translations: true,
            }
        };
        installer::uninstall_l10n(cfg)
    })
}

#[no_mangle]
pub extern "C" fn get_cache_info(cache_dir_ptr: *const c_char) -> *mut c_char {
    ffi_guard(|| cache::get_cache_info(&from_c_str(cache_dir_ptr)))
}

#[no_mangle]
pub extern "C" fn clear_cache(cache_dir_ptr: *const c_char) -> *mut c_char {
    ffi_guard(|| cache::clear_cache(&from_c_str(cache_dir_ptr)))
}

#[no_mangle]
pub extern "C" fn check_app_update(
    owner_ptr: *const c_char,
    repo_ptr: *const c_char,
    current_version_ptr: *const c_char,
) -> *mut c_char {
    ffi_guard(|| {
        let owner = from_c_str(owner_ptr);
        let repo = from_c_str(repo_ptr);
        let current = from_c_str(current_version_ptr);
        github::check_app_update(&owner, &repo, &current, false)
    })
}

#[no_mangle]
pub extern "C" fn check_app_update_channel(
    owner_ptr: *const c_char,
    repo_ptr: *const c_char,
    current_version_ptr: *const c_char,
    include_prerelease: u8,
) -> *mut c_char {
    ffi_guard(|| {
        let owner = from_c_str(owner_ptr);
        let repo = from_c_str(repo_ptr);
        let current = from_c_str(current_version_ptr);
        github::check_app_update(&owner, &repo, &current, include_prerelease != 0)
    })
}

#[no_mangle]
pub extern "C" fn download_app_update(
    download_url_ptr: *const c_char,
    mirror_ptr: *const c_char,
    target_zip_ptr: *const c_char,
) -> *mut c_char {
    ffi_guard(|| {
        let url = from_c_str(download_url_ptr);
        let mirror = from_c_str(mirror_ptr);
        let target = from_c_str(target_zip_ptr);
        github::download_app_update(&url, &mirror, &target)
    })
}

#[no_mangle]
pub extern "C" fn set_progress_callback(cb: Option<progress::ProgressCallbackFn>) {
    progress::set_callback(cb);
}

#[no_mangle]
pub extern "C" fn cancel_current_operation() {
    progress::request_cancel();
}

#[no_mangle]
pub extern "C" fn free_string(ptr: *mut c_char) {
    if !ptr.is_null() {
        unsafe {
            let _ = CString::from_raw(ptr);
        }
    }
}
