#![forbid(unsafe_code)]
use std::{path::PathBuf, sync::atomic::{AtomicBool, Ordering}};
use tauri::{WebviewUrl, WebviewWindowBuilder};

const DATA: &str = include_str!("../../fixture/dashboard.json");
const PAGES: [&str; 6] = ["overview", "system-care", "gaming-boost", "processes", "widgets", "settings"];
struct Proof { mode: bool, pixels: bool, finished: AtomicBool }

fn fixture_origin(url: &str) -> bool {
    matches!(url, "http://tauri.localhost/" | "http://tauri.localhost/index.html" |
        "https://tauri.localhost/" | "https://tauri.localhost/index.html" |
        "tauri://localhost/" | "tauri://localhost/index.html")
}


#[tauri::command]
fn snapshot(state: tauri::State<'_, Proof>) -> Result<serde_json::Value, String> {
    let value: serde_json::Value = serde_json::from_str(DATA).map_err(|e| e.to_string())?;
    Ok(serde_json::json!({"fixture":value,"qa":state.mode}))
}

#[tauri::command]
fn report_gui_ready(window: tauri::WebviewWindow, state: tauri::State<'_, Proof>) -> Result<(), &'static str> {
    if state.mode || window.label() != "main" || state.finished.swap(true, Ordering::SeqCst) {
        return Err("unexpected research readiness");
    }
    #[cfg(windows)]
    if state.pixels {
        use std::io::Write;
        // Only the explicit, bounded QA launch can request one image. The
        // regular UI and functional six-page run cannot capture anything.
        let origin = window.url().map_err(|_| "origin")?;
        if !fixture_origin(origin.as_str()) { return Err("non-fixture origin"); }
        use tauri::Manager;
        let app = window.app_handle().clone();
        window.with_webview(move |webview| {
            let on_complete = app.clone();
            let result = nexora_owned_webview_preview::capture(&webview.controller(), move |result| {
                let code = match result {
                    Ok(bytes) => {
                        let mut out = std::io::stdout().lock();
                        if out.write_all(&bytes).and_then(|_| out.flush()).is_ok() { 0 } else { 4 }
                    },
                    Err(reason) => { eprintln!("owned-preview: {reason}"); 3 }
                };
                on_complete.exit(code);
            });
            if let Err(reason) = result { eprintln!("owned-preview: {reason}"); app.exit(3); }
        }).map_err(|_| "capture dispatch")?;
        return Ok(());
    }
    println!("NEXORA_GUI_READY v15 tauri");
    Ok(())
}

#[tauri::command]
fn complete_research(
    app: tauri::AppHandle, window: tauri::WebviewWindow, state: tauri::State<'_, Proof>,
    visited: Vec<String>,
) -> Result<(), &'static str> {
    if !state.mode || window.label() != "main" || visited.len() != PAGES.len()
        || visited.iter().map(String::as_str).ne(PAGES) {
        return Err("unexpected research navigation");
    }
    if state.finished.swap(true, Ordering::SeqCst) { return Err("duplicate QA result"); }
    let version = tauri::webview_version().map_err(|_| "WebView version unavailable")?;
    println!("{}", serde_json::json!({
        "schema":"nexora.tauri.webview.v14","result":"PASS","pages":PAGES,"pid":std::process::id(),
        "provider":if cfg!(windows) {"WebView2"} else {"WebKitGTK"},"engineVersion":version,
        "scope":"embedded local UI and Tauri IPC fixture, not user data or product startup"
    }));
    app.exit(0);
    Ok(())
}

fn unique_data_directory() -> Option<PathBuf> {
    let path=std::env::temp_dir().join(format!(
        "nexora-v14-tauri-{}-{}",
        std::process::id(),
        std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).ok()?.as_nanos()
    ));
    std::fs::create_dir(&path).ok()?;
    Some(path)
}

fn main() {
    let (qa, pixels) = match std::env::args_os().skip(1).collect::<Vec<_>>().as_slice() {
        [] => (false, false),
        [arg] if arg == "--qa-webview" => (true, false),
        #[cfg(windows)]
        [arg] if arg == "--qa-owned-preview" => (false, true),
        _ => std::process::exit(2)
    };
    let Some(directory) = unique_data_directory() else { std::process::exit(2) };
    tauri::Builder::default()
        .manage(Proof{mode:qa,pixels,finished:AtomicBool::new(false)})
        .invoke_handler(tauri::generate_handler![snapshot, complete_research, report_gui_ready])
        .setup(move |app| {
            let _window = WebviewWindowBuilder::new(app,"main",WebviewUrl::App("index.html".into()))
                .on_navigation(move |url| !pixels || fixture_origin(url.as_str()))
                .title("NEXORA GUI Research • Tauri v2")
                .inner_size(1024.0,720.0).min_inner_size(360.0,400.0)
                .data_directory(directory)
                .build()?;
            Ok(())
        })
        .run(tauri::generate_context!())
        .expect("research-only local WebView");
}

#[cfg(test)]
mod capture_origin_tests {
    use super::fixture_origin;
    #[test]
    fn only_the_embedded_overview_is_a_pixel_source() {
        for u in ["http://tauri.localhost/", "https://tauri.localhost/index.html", "tauri://localhost/"] {
            assert!(fixture_origin(u));
        }
        for u in ["", "http://localhost/", "https://tauri.localhost/other", "about:blank",
            "https://tauri.localhost.invalid/", "https://tauri.localhost/?q=x", "file:///test"] {
            assert!(!fixture_origin(u));
        }
    }
}
