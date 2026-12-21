//! Single-purpose adapter for the existing, caller-owned WebView2 controller.
//! No HWND lookup, monitor capture, debugger, URL, file path or caller-supplied code.
#![cfg(windows)]
#![deny(unsafe_op_in_unsafe_fn)]
use webview2_com::Microsoft::Web::WebView2::Win32::{
    ICoreWebView2Controller, COREWEBVIEW2_CAPTURE_PREVIEW_IMAGE_FORMAT_PNG,
};
use webview2_com::CapturePreviewCompletedHandler;
use windows::Win32::System::Com::{IStream, STREAM_SEEK_END, STREAM_SEEK_SET};
use windows::Win32::UI::Shell::SHCreateMemStream;

// Shared with the runner's pipe cap. An unexpectedly large image is not evidence.
const MAX: u64 = 256 * 1024;

fn bytes(stream: &IStream) -> Result<Vec<u8>, &'static str> {
    let mut end = 0u64;
    // SAFETY: owned seekable in-memory stream; both out pointers live for the call.
    unsafe { stream.Seek(0, STREAM_SEEK_END, Some(&mut end)) }.map_err(|_| "size")?;
    if !(33..=MAX).contains(&end) { return Err("size-limit"); }
    unsafe { // SAFETY: seek uses no output pointer.
        stream.Seek(0, STREAM_SEEK_SET, None)
    }.map_err(|_| "rewind")?;
    let mut result = vec![0u8; end as usize];
    let mut offset = 0;
    while offset < result.len() {
        let dst = &mut result[offset..];
        let mut read = 0u32;
        // SAFETY: dst is valid and uniquely writable for its entire len <= MAX.
        unsafe { stream.Read(dst.as_mut_ptr().cast(), dst.len() as u32, Some(&mut read)) }
            .ok().map_err(|_| "read")?;
        if read == 0 || read as usize > dst.len() { return Err("short-read"); }
        offset += read as usize;
    }
    if !result.starts_with(b"\x89PNG\r\n\x1a\n") || &result[12..16] != b"IHDR" {
        return Err("not-png");
    }
    Ok(result)
}

/// Must be called in the WebView's apartment; Tauri supplies the live controller
/// inside with_webview. The completion callback executes on that same UI thread.
pub fn capture(controller: &ICoreWebView2Controller,
    done: impl FnOnce(Result<Vec<u8>, &'static str>) + 'static) -> Result<(), &'static str> {
    // SAFETY: the official interface and controller both belong to the calling apartment.
    let core = unsafe { controller.CoreWebView2() }.map_err(|_| "controller")?;
    // SAFETY: no external memory pointer; the shell owns the new empty memory stream.
    let stream = unsafe { SHCreateMemStream(None) }.ok_or("stream")?;
    let output = stream.clone();
    let handler = CapturePreviewCompletedHandler::create(Box::new(move |status| {
        done(status.map_err(|_| "preview").and_then(|_| bytes(&output)));
        Ok(())
    }));
    // SAFETY: WebView2 owns references for the async operation; output keeps the
    // stream alive until the callback. No direct screen/desktop access is possible.
    unsafe { core.CapturePreview(COREWEBVIEW2_CAPTURE_PREVIEW_IMAGE_FORMAT_PNG, &stream, &handler) }
        .map_err(|_| "capture-start")
}
