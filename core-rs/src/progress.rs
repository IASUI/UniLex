use reqwest::blocking::Client;
use std::ffi::CString;
use std::io::Read;
use std::os::raw::c_char;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Mutex;
use std::time::{Duration, Instant};

pub type ProgressCallbackFn = extern "C" fn(
    stage: *const c_char,
    downloaded: u64,
    total: u64,
    speed_bps: u64,
);

static CANCEL_FLAG: AtomicBool = AtomicBool::new(false);
static CALLBACK: Mutex<Option<ProgressCallbackFn>> = Mutex::new(None);

pub fn set_callback(cb: Option<ProgressCallbackFn>) {
    if let Ok(mut guard) = CALLBACK.lock() {
        *guard = cb;
    }
}

pub fn reset_cancel() {
    CANCEL_FLAG.store(false, Ordering::SeqCst);
}

pub fn request_cancel() {
    CANCEL_FLAG.store(true, Ordering::SeqCst);
}

pub fn is_cancelled() -> bool {
    CANCEL_FLAG.load(Ordering::SeqCst)
}

pub fn check_cancelled() -> Result<(), String> {
    if is_cancelled() {
        Err("操作已由用户取消".into())
    } else {
        Ok(())
    }
}

pub fn report(stage: &str, downloaded: u64, total: u64, speed_bps: u64) {
    let cb_opt = CALLBACK.lock().ok().and_then(|g| *g);
    if let Some(cb) = cb_opt {
        let sanitized = stage.replace('\0', "");
        if let Ok(c_stage) = CString::new(sanitized) {
            cb(c_stage.as_ptr(), downloaded, total, speed_bps);
        }
    }
}

/// 分块流式下载，带实时进度、速率统计、代理抖动自动重试（最多 3 次）与随时取消支持
pub fn download_bytes_with_progress(
    client: &Client,
    url: &str,
    label: &str,
) -> Result<Vec<u8>, String> {
    let mut last_err = String::new();
    for attempt in 1..=3 {
        check_cancelled()?;
        if attempt == 1 {
            report(&format!("正在连接 {}...", label), 0, 0, 0);
        } else {
            report(
                &format!("网络波动，正在第 {}/3 次重试连接 {}...", attempt, label),
                0,
                0,
                0,
            );
            std::thread::sleep(Duration::from_millis(600 * attempt as u64));
            check_cancelled()?;
        }

        match download_once(client, url, label) {
            Ok(bytes) => return Ok(bytes),
            Err(err) => {
                if is_cancelled() {
                    return Err(err);
                }
                last_err = err;
            }
        }
    }
    Err(last_err)
}

fn download_once(client: &Client, url: &str, label: &str) -> Result<Vec<u8>, String> {
    check_cancelled()?;

    let mut resp = client.get(url).send().map_err(|e| {
        if e.is_timeout() {
            format!("连接或响应超时 ({})：请检查网络或尝试切换 GitHub 加速镜像", label)
        } else {
            format!("请求 {} 失败: {}", label, e)
        }
    })?;

    check_cancelled()?;

    if !resp.status().is_success() {
        return Err(format!(
            "下载 {} 失败 (HTTP {}): {}",
            label,
            resp.status().as_u16(),
            url
        ));
    }

    let total = resp.content_length().unwrap_or(0);
    let mut data = if total > 0 && total < 256 * 1024 * 1024 {
        Vec::with_capacity(total as usize)
    } else {
        Vec::new()
    };

    let stage_text = format!("正在下载 {}", label);
    report(&stage_text, 0, total, 0);

    let mut buf = [0u8; 65536];
    let mut downloaded: u64 = 0;
    let mut window_bytes: u64 = 0;
    let mut window_start = Instant::now();
    let mut last_emit = Instant::now();
    let mut current_speed: u64 = 0;

    loop {
        check_cancelled()?;
        let n = resp.read(&mut buf).map_err(|e| {
            if e.kind() == std::io::ErrorKind::TimedOut || e.kind() == std::io::ErrorKind::WouldBlock {
                format!("下载 {} 断流超时，建议切换 GitHub 加速镜像重试", label)
            } else {
                format!("读取 {} 下载流中断: {}", label, e)
            }
        })?;

        if n == 0 {
            break;
        }

        data.extend_from_slice(&buf[..n]);
        downloaded += n as u64;
        window_bytes += n as u64;

        let win_elapsed = window_start.elapsed();
        if win_elapsed >= Duration::from_millis(400) {
            current_speed = ((window_bytes as f64) / win_elapsed.as_secs_f64()) as u64;
            window_bytes = 0;
            window_start = Instant::now();
        }

        if last_emit.elapsed() >= Duration::from_millis(120) {
            report(&stage_text, downloaded, total, current_speed);
            last_emit = Instant::now();
        }
    }

    check_cancelled()?;
    report(&stage_text, downloaded, if total > 0 { total } else { downloaded }, current_speed);
    Ok(data)
}
