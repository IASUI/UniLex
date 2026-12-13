#![windows_subsystem = "windows"]

use std::env;
use std::ffi::OsStr;
use std::fs;
use std::os::windows::ffi::OsStrExt;
use std::path::{Path, PathBuf};
use std::process::Command;

const HKEY_CURRENT_USER: isize = 0x80000001u32 as i32 as isize;
const HKEY_LOCAL_MACHINE: isize = 0x80000002u32 as i32 as isize;
const KEY_READ: u32 = 0x20019;
const KEY_WOW64_64KEY: u32 = 0x0100;
const KEY_WOW64_32KEY: u32 = 0x0200;
const ERROR_SUCCESS: i32 = 0;

const MB_YESNO: u32 = 0x04;
const MB_ICONERROR: u32 = 0x10;
const MB_ICONWARNING: u32 = 0x30;
const IDYES: i32 = 6;
const SW_SHOWNORMAL: i32 = 1;
const SW_RESTORE: i32 = 9;
const SYNCHRONIZE: u32 = 0x0010_0000;
const SINGLE_INSTANCE_MUTEX: &str = r"Local\UniLex_SingleInstance_8E3C6B72";

const DOTNET8_DOWNLOAD_URL: &str = "https://aka.ms/dotnet/8.0/windowsdesktop-runtime-win-x64.exe";
const WASDK17_DOWNLOAD_URL: &str =
    "https://aka.ms/windowsappsdk/1.7/latest/windowsappruntimeinstall-x64.exe";

#[link(name = "user32")]
extern "system" {
    fn MessageBoxW(
        hwnd: *mut core::ffi::c_void,
        text: *const u16,
        caption: *const u16,
        utype: u32,
    ) -> i32;
    fn FindWindowW(class_name: *const u16, window_name: *const u16) -> *mut core::ffi::c_void;
    fn ShowWindow(hwnd: *mut core::ffi::c_void, cmd_show: i32) -> i32;
    fn SetForegroundWindow(hwnd: *mut core::ffi::c_void) -> i32;
}

#[link(name = "kernel32")]
extern "system" {
    fn OpenMutexW(desired_access: u32, inherit_handle: i32, name: *const u16) -> isize;
    fn CloseHandle(handle: isize) -> i32;
}

#[link(name = "advapi32")]
extern "system" {
    fn RegOpenKeyExW(
        hkey: isize,
        subkey: *const u16,
        options: u32,
        sam_desired: u32,
        phk_result: *mut isize,
    ) -> i32;

    fn RegEnumValueW(
        hkey: isize,
        index: u32,
        value_name: *mut u16,
        lpcch_value_name: *mut u32,
        reserved: *mut u32,
        lp_type: *mut u32,
        lp_data: *mut u8,
        lpcb_data: *mut u32,
    ) -> i32;

    fn RegEnumKeyExW(
        hkey: isize,
        index: u32,
        name: *mut u16,
        lpcch_name: *mut u32,
        reserved: *mut u32,
        class: *mut u16,
        lpcch_class: *mut u32,
        last_write_time: *mut core::ffi::c_void,
    ) -> i32;

    fn RegCloseKey(hkey: isize) -> i32;
}

#[link(name = "shell32")]
extern "system" {
    fn ShellExecuteW(
        hwnd: *mut core::ffi::c_void,
        operation: *const u16,
        file: *const u16,
        parameters: *const u16,
        directory: *const u16,
        show_cmd: i32,
    ) -> isize;
}

fn to_wide(s: &str) -> Vec<u16> {
    let mut v: Vec<u16> = OsStr::new(s).encode_wide().collect();
    v.push(0);
    v
}

fn show_error(msg: &str) {
    let text = to_wide(msg);
    let title = to_wide("UniLex 启动失败");
    unsafe {
        MessageBoxW(
            core::ptr::null_mut(),
            text.as_ptr(),
            title.as_ptr(),
            MB_ICONERROR,
        );
    }
}

fn show_yes_no_warning(title: &str, msg: &str) -> bool {
    let text = to_wide(msg);
    let cap = to_wide(title);
    let res = unsafe {
        MessageBoxW(
            core::ptr::null_mut(),
            text.as_ptr(),
            cap.as_ptr(),
            MB_YESNO | MB_ICONWARNING,
        )
    };
    res == IDYES
}

fn open_url(url: &str) {
    let op = to_wide("open");
    let target = to_wide(url);
    unsafe {
        ShellExecuteW(
            core::ptr::null_mut(),
            op.as_ptr(),
            target.as_ptr(),
            core::ptr::null(),
            core::ptr::null(),
            SW_SHOWNORMAL,
        );
    }
}

fn dir_has_version_prefix(dir: &Path, prefix: &str) -> bool {
    let entries = match fs::read_dir(dir) {
        Ok(e) => e,
        Err(_) => return false,
    };
    for entry in entries.flatten() {
        if let Some(name) = entry.file_name().to_str() {
            if name.starts_with(prefix) && entry.path().is_dir() {
                return true;
            }
        }
    }
    false
}

fn reg_key_has_value_prefix(root: isize, subkey: &str, sam: u32, prefix: &str) -> bool {
    let subkey_w = to_wide(subkey);
    let mut hkey: isize = 0;
    let status = unsafe { RegOpenKeyExW(root, subkey_w.as_ptr(), 0, sam, &mut hkey) };
    if status != ERROR_SUCCESS {
        return false;
    }

    let mut found = false;
    let mut index: u32 = 0;
    let mut buf = [0u16; 256];
    loop {
        let mut len = buf.len() as u32;
        let res = unsafe {
            RegEnumValueW(
                hkey,
                index,
                buf.as_mut_ptr(),
                &mut len,
                core::ptr::null_mut(),
                core::ptr::null_mut(),
                core::ptr::null_mut(),
                core::ptr::null_mut(),
            )
        };
        if res != ERROR_SUCCESS {
            break;
        }
        let name = String::from_utf16_lossy(&buf[..len as usize]);
        if name.starts_with(prefix) {
            found = true;
            break;
        }
        index += 1;
    }

    unsafe {
        RegCloseKey(hkey);
    }
    found
}

fn has_dotnet8_desktop_runtime() -> bool {
    if let Ok(dotnet_root) = env::var("DOTNET_ROOT") {
        let p = PathBuf::from(dotnet_root)
            .join("shared")
            .join("Microsoft.WindowsDesktop.App");
        if dir_has_version_prefix(&p, "8.") {
            return true;
        }
    }

    let pf = env::var("ProgramFiles").unwrap_or_else(|_| r"C:\Program Files".to_string());
    let shared_dir = PathBuf::from(pf)
        .join("dotnet")
        .join("shared")
        .join("Microsoft.WindowsDesktop.App");
    if dir_has_version_prefix(&shared_dir, "8.") {
        return true;
    }

    let reg_path = r"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App";
    reg_key_has_value_prefix(HKEY_LOCAL_MACHINE, reg_path, KEY_READ | KEY_WOW64_32KEY, "8.")
        || reg_key_has_value_prefix(HKEY_LOCAL_MACHINE, reg_path, KEY_READ | KEY_WOW64_64KEY, "8.")
}

fn has_windows_app_runtime_1_7() -> bool {
    let subkey = to_wide(
        r"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages",
    );
    let mut hkey: isize = 0;
    let status = unsafe { RegOpenKeyExW(HKEY_CURRENT_USER, subkey.as_ptr(), 0, KEY_READ, &mut hkey) };
    if status != ERROR_SUCCESS {
        // 如果受限环境无法读取该注册表分支，放行交由系统启动器自行处理，避免误拦截
        return true;
    }

    let mut found = false;
    let mut index: u32 = 0;
    let mut buf = [0u16; 512];
    loop {
        let mut len = buf.len() as u32;
        let res = unsafe {
            RegEnumKeyExW(
                hkey,
                index,
                buf.as_mut_ptr(),
                &mut len,
                core::ptr::null_mut(),
                core::ptr::null_mut(),
                core::ptr::null_mut(),
                core::ptr::null_mut(),
            )
        };
        if res != ERROR_SUCCESS {
            break;
        }
        let name = String::from_utf16_lossy(&buf[..len as usize]).to_ascii_lowercase();
        if name.starts_with("microsoft.windowsappruntime.1.7_") && name.contains("_x64__") {
            found = true;
            break;
        }
        index += 1;
    }

    unsafe {
        RegCloseKey(hkey);
    }
    found
}

fn preflight_check_runtimes(app_dir: &Path) -> bool {
    let dotnet_bundled = app_dir.join("coreclr.dll").is_file();
    let wasdk_bundled = app_dir.join("Microsoft.ui.xaml.dll").is_file()
        || app_dir.join("Microsoft.WindowsAppRuntime.dll").is_file();

    let missing_dotnet = !dotnet_bundled && !has_dotnet8_desktop_runtime();
    let missing_wasdk = !wasdk_bundled && !has_windows_app_runtime_1_7();

    if !missing_dotnet && !missing_wasdk {
        return true;
    }

    let mut missing_items = Vec::new();
    if missing_dotnet {
        missing_items.push("• .NET 8 Desktop Runtime (x64)");
    }
    if missing_wasdk {
        missing_items.push("• Windows App Runtime 1.7 (x64)");
    }

    let msg = format!(
        "检测到当前系统缺少以下必要运行库：\n\n{}\n\n\
        当前为精简版（复用系统运行库）。点击「是」将自动打开微软官方安装程序下载，安装完成后重新打开 UniLex 即可。\n\n\
        提示：你也可以使用标准安装版（UniLex-Setup-win-x64.exe，自动补装运行库）或独立绿色版（UniLex-Standalone-win-x64.zip，零依赖解压即用）。",
        missing_items.join("\n")
    );

    if show_yes_no_warning("UniLex 缺少系统运行库", &msg) {
        if missing_dotnet {
            open_url(DOTNET8_DOWNLOAD_URL);
        }
        if missing_wasdk {
            open_url(WASDK17_DOWNLOAD_URL);
        }
    }

    false
}

fn activate_existing_instance_if_running() -> bool {
    let mutex_name = to_wide(SINGLE_INSTANCE_MUTEX);
    let handle = unsafe { OpenMutexW(SYNCHRONIZE, 0, mutex_name.as_ptr()) };
    if handle == 0 {
        return false;
    }
    unsafe {
        CloseHandle(handle);
        let title = to_wide("UniLex · 译典");
        let hwnd = FindWindowW(core::ptr::null(), title.as_ptr());
        if !hwnd.is_null() {
            ShowWindow(hwnd, SW_RESTORE);
            SetForegroundWindow(hwnd);
        }
    }
    true
}

fn main() {
    if activate_existing_instance_if_running() {
        return;
    }

    let exe_path = match env::current_exe() {
        Ok(p) => p,
        Err(e) => {
            show_error(&format!("无法定位程序路径: {}", e));
            return;
        }
    };

    let root_dir = match exe_path.parent() {
        Some(d) => d,
        None => {
            show_error("无法获取程序根目录。");
            return;
        }
    };

    let app_dir = root_dir.join("app");
    let app_exe = app_dir.join("UniLex.App.exe");

    if !app_exe.is_file() {
        show_error(&format!(
            "未找到主程序文件：\n{}\n\n请确认完整解压了 UniLex 目录结构。",
            app_exe.display()
        ));
        return;
    }

    if !preflight_check_runtimes(&app_dir) {
        return;
    }

    let args: Vec<_> = env::args_os().skip(1).collect();
    if let Err(e) = Command::new(&app_exe)
        .args(args)
        .current_dir(&app_dir)
        .spawn()
    {
        show_error(&format!(
            "无法启动 UniLex 主程序：{}\n\n请确认已安装 .NET 8 Desktop Runtime (x64) 与 Windows App Runtime 1.7 (x64)。",
            e
        ));
    }
}
