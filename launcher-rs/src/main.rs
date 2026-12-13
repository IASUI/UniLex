#![windows_subsystem = "windows"]

use std::env;
use std::ffi::OsStr;
use std::os::windows::ffi::OsStrExt;
use std::process::Command;

#[link(name = "user32")]
extern "system" {
    fn MessageBoxW(hwnd: *mut core::ffi::c_void, text: *const u16, caption: *const u16, utype: u32) -> i32;
}

fn show_error(msg: &str) {
    let mut text: Vec<u16> = OsStr::new(msg).encode_wide().collect();
    text.push(0);
    let mut title: Vec<u16> = OsStr::new("UniLex 启动失败").encode_wide().collect();
    title.push(0);
    unsafe {
        MessageBoxW(core::ptr::null_mut(), text.as_ptr(), title.as_ptr(), 0x10);
    }
}

fn main() {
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

    let args: Vec<_> = env::args_os().skip(1).collect();
    if let Err(e) = Command::new(&app_exe)
        .args(args)
        .current_dir(&app_dir)
        .spawn()
    {
        show_error(&format!(
            "无法启动 UniLex 主程序：{}\n\n请确认已安装 .NET 8 Desktop Runtime 与 Windows App Runtime 1.7。",
            e
        ));
    }
}
