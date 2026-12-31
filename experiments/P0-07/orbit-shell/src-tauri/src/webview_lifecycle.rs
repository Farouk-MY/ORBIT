use std::sync::Arc;
use std::time::Instant;
use tauri::WebviewWindow;

#[cfg(windows)]
use webview2_com::{
    Microsoft::Web::WebView2::Win32::ICoreWebView2_3, TrySuspendCompletedHandler,
};
#[cfg(windows)]
use windows_core::Interface;

/// Attempts to hide the WebView2 controller (`put_IsVisible(FALSE)`) and asynchronously suspend
/// the hidden capsule WebView via `ICoreWebView2_3::TrySuspend` (Part J2).
/// Reports exact runtime outcome (`HRESULT` + `BOOL isSuccessful` + `get_IsSuspended`) via callback.
#[cfg(windows)]
pub fn try_suspend_capsule_webview<F>(win: &WebviewWindow, on_complete: F) -> Result<(), String>
where
    F: FnOnce(bool, bool, bool, String) + Send + 'static,
{
    let cb = Arc::new(std::sync::Mutex::new(Some(on_complete)));
    let cb_clone = Arc::clone(&cb);

    win.with_webview(move |platform_wv| unsafe {
        let controller = platform_wv.controller();

        // Precondition required by Microsoft ICoreWebView2_3::TrySuspend docs: IsVisible MUST be FALSE.
        if let Err(err) = controller.SetIsVisible(false) {
            if let Some(done) = cb_clone.lock().ok().and_then(|mut g| g.take()) {
                done(
                    false,
                    false,
                    false,
                    format!("ICoreWebView2Controller::SetIsVisible(false) failed: {}", err),
                );
            }
            return;
        }

        let core_wv = match controller.CoreWebView2() {
            Ok(wv) => wv,
            Err(err) => {
                if let Some(done) = cb_clone.lock().ok().and_then(|mut g| g.take()) {
                    done(false, false, false, format!("CoreWebView2() failed: {}", err));
                }
                return;
            }
        };

        let wv3: ICoreWebView2_3 = match core_wv.cast() {
            Ok(c) => c,
            Err(err) => {
                if let Some(done) = cb_clone.lock().ok().and_then(|mut g| g.take()) {
                    done(
                        false,
                        false,
                        false,
                        format!("QueryInterface(ICoreWebView2_3) failed: {}", err),
                    );
                }
                return;
            }
        };

        let wv3_for_cb = wv3.clone();
        let cb_for_handler = Arc::clone(&cb_clone);
        let handler = TrySuspendCompletedHandler::create(Box::new(
            move |hr_res: windows::core::Result<()>, is_successful: bool| {
                let hr_ok = hr_res.is_ok();
                let mut is_suspended_prop = windows::core::BOOL(0);
                let queried_suspended = wv3_for_cb
                    .IsSuspended(&mut is_suspended_prop)
                    .map(|_| is_suspended_prop.as_bool())
                    .unwrap_or(false);

                let detail = match hr_res {
                    Ok(()) => format!(
                        "TrySuspend completed: hr=S_OK, isSuccessful={}, IsSuspended={}",
                        is_successful, queried_suspended
                    ),
                    Err(ref e) => format!(
                        "TrySuspend callback HRESULT error: {}, isSuccessful={}, IsSuspended={}",
                        e, is_successful, queried_suspended
                    ),
                };

                if let Some(done) = cb_for_handler.lock().ok().and_then(|mut g| g.take()) {
                    done(hr_ok, is_successful, queried_suspended, detail);
                }
                Ok(())
            },
        ));

        if let Err(err) = wv3.TrySuspend(&handler) {
            if let Some(done) = cb_clone.lock().ok().and_then(|mut g| g.take()) {
                done(
                    false,
                    false,
                    false,
                    format!("ICoreWebView2_3::TrySuspend call failed: {}", err),
                );
            }
        }
    })
    .map_err(|e| format!("with_webview(TrySuspend) dispatch failed: {}", e))
}

/// Synchronously resumes the capsule WebView (`ICoreWebView2_3::Resume` + `put_IsVisible(TRUE)`)
/// and invokes `on_resumed` with the elapsed WebView wakeup latency in milliseconds.
#[cfg(windows)]
pub fn resume_capsule_webview<F>(win: &WebviewWindow, on_resumed: F) -> Result<(), String>
where
    F: FnOnce(f64, String) + Send + 'static,
{
    let t0 = Instant::now();
    win.with_webview(move |platform_wv| unsafe {
        let controller = platform_wv.controller();
        let mut notes: Vec<String> = Vec::new();

        if let Ok(core_wv) = controller.CoreWebView2() {
            if let Ok(wv3) = core_wv.cast::<ICoreWebView2_3>() {
                match wv3.Resume() {
                    Ok(()) => notes.push(String::from("Resume=S_OK")),
                    Err(e) => notes.push(format!("Resume=Err({})", e)),
                }
            }
        }

        match controller.SetIsVisible(true) {
            Ok(()) => notes.push(String::from("SetIsVisible(true)=S_OK")),
            Err(e) => notes.push(format!("SetIsVisible(true)=Err({})", e)),
        }

        let elapsed_ms = (t0.elapsed().as_secs_f64() * 1000.0 * 1000.0).round() / 1000.0;
        on_resumed(elapsed_ms, notes.join(", "));
    })
    .map_err(|e| format!("with_webview(Resume) dispatch failed: {}", e))
}
