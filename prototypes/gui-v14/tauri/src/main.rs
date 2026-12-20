#![forbid(unsafe_code)]
use std::{path::PathBuf, sync::atomic::{AtomicBool, Ordering}};
use tauri::{WebviewUrl, WebviewWindowBuilder};

const DATA: &str = include_str!("../../fixture/dashboard.json");
const PAGES: [&str; 6] = ["overview", "system-care", "gaming-boost", "processes", "widgets", "settings"];
struct Proof { mode: bool, finished: AtomicBool }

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
    let qa = match std::env::args_os().skip(1).collect::<Vec<_>>().as_slice() {
        [] => false,
        [arg] if arg == "--qa-webview" => true,
        _ => std::process::exit(2)
    };
    let Some(directory) = unique_data_directory() else { std::process::exit(2) };
    tauri::Builder::default()
        .manage(Proof{mode:qa,finished:AtomicBool::new(false)})
        .invoke_handler(tauri::generate_handler![snapshot, complete_research, report_gui_ready])
        .setup(move |app| {
            let _window = WebviewWindowBuilder::new(app,"main",WebviewUrl::App("index.html".into()))
                .title("NEXORA GUI Research • Tauri v2")
                .inner_size(1024.0,720.0).min_inner_size(360.0,400.0)
                .data_directory(directory)
                .build()?;
            Ok(())
        })
        .run(tauri::generate_context!())
        .expect("research-only local WebView");
}
