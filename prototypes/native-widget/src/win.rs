//! Narrow x64 bindings for one owned preview surface and an offscreen DIB test.
//! No calls to Explorer, desktop shell, DWM overlay, system settings, or other windows.
use crate::card::{Frame, cpu_delta};
use std::cell::RefCell;
use std::ffi::c_void;
use std::ptr::{null, null_mut};
use std::time::{Duration, Instant};

type Handle = *mut c_void;
const BG: u32 = 0x0020_1814; // COLORREF BGR: dark neutral.
const ACCENT: u32 = 0x00ee_d3_79;
const INK: u32 = 0x00fa_f7_f1;
const MUTED: u32 = 0x00b9_b2_a4;
const WM_CREATE: u32 = 0x0001;
const WM_DESTROY: u32 = 0x0002;
const WM_PAINT: u32 = 0x000f;
const WM_TIMER: u32 = 0x0113;
const WM_DPICHANGED: u32 = 0x02e0;
const TIMER: usize = 1;

#[repr(C)]
#[derive(Default, Clone, Copy)]
struct Rect {
    left: i32,
    top: i32,
    right: i32,
    bottom: i32,
}

#[repr(C)]
#[derive(Default)]
struct Point {
    x: i32,
    y: i32,
}

#[repr(C)]
struct Paint {
    dc: Handle,
    erase: i32,
    rect: Rect,
    restore: i32,
    inc_update: i32,
    reserved: [u8; 32],
}

#[repr(C)]
struct Msg {
    window: Handle,
    message: u32,
    wparam: usize,
    lparam: isize,
    time: u32,
    point: Point,
    private: u32,
}

#[repr(C)]
struct Class {
    style: u32,
    callback: extern "system" fn(Handle, u32, usize, isize) -> isize,
    class_extra: i32,
    window_extra: i32,
    instance: Handle,
    icon: Handle,
    cursor: Handle,
    background: Handle,
    menu: *const u16,
    name: *const u16,
}

#[repr(C)]
#[derive(Default)]
struct FileTime {
    low: u32,
    high: u32,
}

#[repr(C)]
#[derive(Default)]
struct Memory {
    size: u32,
    load: u32,
    total: u64,
    available: u64,
    total_page: u64,
    avail_page: u64,
    total_virtual: u64,
    avail_virtual: u64,
    avail_extended: u64,
}

#[repr(C)]
struct DibHeader {
    size: u32,
    width: i32,
    height: i32,
    planes: u16,
    bit_count: u16,
    rest: [u32; 6],
}

const _: () = {
    assert!(size_of::<FileTime>() == 8);
    assert!(size_of::<Memory>() == 64);
    assert!(size_of::<DibHeader>() == 40);
    assert!(size_of::<Class>() == 72);
    assert!(size_of::<Paint>() == 72);
    assert!(size_of::<Msg>() == 48);
};

#[link(name = "kernel32")]
unsafe extern "system" {
    fn GetModuleHandleW(name: *const u16) -> Handle;
    fn GetSystemTimes(idle: *mut FileTime, kernel: *mut FileTime, user: *mut FileTime) -> i32;
    fn GetActiveProcessorGroupCount() -> u16;
    fn GlobalMemoryStatusEx(state: *mut Memory) -> i32;
}

#[link(name = "user32")]
unsafe extern "system" {
    fn SetProcessDpiAwarenessContext(context: Handle) -> i32;
    fn GetDpiForWindow(window: Handle) -> u32;
    fn GetDpiForSystem() -> u32;
    fn RegisterClassW(class: *const Class) -> u16;
    fn CreateWindowExW(ex_style: u32, class: *const u16, title: *const u16, style: u32,
        x: i32, y: i32, w: i32, h: i32, parent: Handle, menu: Handle, instance: Handle, param: Handle) -> Handle;
    fn ShowWindow(window: Handle, show: i32) -> i32;
    fn DestroyWindow(window: Handle) -> i32;
    fn PostQuitMessage(status: i32);
    fn GetMessageW(message: *mut Msg, window: Handle, first: u32, last: u32) -> i32;
    fn TranslateMessage(message: *const Msg) -> i32;
    fn DispatchMessageW(message: *const Msg) -> isize;
    fn DefWindowProcW(window: Handle, message: u32, wp: usize, lp: isize) -> isize;
    fn SetTimer(window: Handle, id: usize, elapsed: u32, callback: Handle) -> usize;
    fn KillTimer(window: Handle, id: usize) -> i32;
    fn IsIconic(window: Handle) -> i32;
    fn IsWindowVisible(window: Handle) -> i32;
    fn InvalidateRect(window: Handle, rectangle: *const Rect, erase: i32) -> i32;
    fn GetClientRect(window: Handle, rectangle: *mut Rect) -> i32;
    fn BeginPaint(window: Handle, paint: *mut Paint) -> Handle;
    fn EndPaint(window: Handle, paint: *const Paint) -> i32;
    fn FillRect(dc: Handle, rect: *const Rect, brush: Handle) -> i32;
    fn DrawTextW(dc: Handle, text: *const u16, len: i32, rect: *mut Rect, format: u32) -> i32;
}

#[link(name = "gdi32")]
unsafe extern "system" {
    fn CreateSolidBrush(color: u32) -> Handle;
    fn DeleteObject(object: Handle) -> i32;
    fn GetStockObject(index: i32) -> Handle;
    fn CreateFontW(height: i32, width: i32, escapement: i32, orientation: i32, weight: i32,
        italic: u32, underline: u32, strike_out: u32, char_set: u32, output_precision: u32,
        clip_precision: u32, quality: u32, pitch: u32, name: *const u16) -> Handle;
    fn SelectObject(dc: Handle, object: Handle) -> Handle;
    fn SetTextColor(dc: Handle, color: u32) -> u32;
    fn SetBkMode(dc: Handle, mode: i32) -> i32;
    fn CreateCompatibleDC(dc: Handle) -> Handle;
    fn DeleteDC(dc: Handle) -> i32;
    fn CreateDIBSection(dc: Handle, bitmap: *const DibHeader, usage: u32,
        bits: *mut *mut c_void, section: Handle, offset: u32) -> Handle;
    fn GdiFlush() -> i32;
}

thread_local! {
    static VIEW: RefCell<View> = RefCell::new(View::new());
}

struct View {
    lifetime: Instant,
    previous: Option<(Instant, [u64; 3])>,
    refreshed: Option<Instant>,
    frame: Frame,
}

impl View {
    fn new() -> Self {
        Self { lifetime: Instant::now(), previous: None, refreshed: None, frame: Frame::default() }
    }

    fn sample(&mut self) {
        let now = Instant::now();
        self.refreshed = Some(now);
        let data = system_cpu();
        self.frame.cpu = self.previous.zip(data).and_then(|((at, before), after)| {
            cpu_delta(before, after, now.saturating_duration_since(at).as_millis() as u64)
        });
        self.previous = data.map(|values| (now, values));
        self.frame.memory = system_memory();
    }

    fn pause(&mut self) {
        self.previous = None;
        self.frame = Frame::default();
    }
}

fn system_cpu() -> Option<[u64; 3]> {
    let (mut idle, mut kernel, mut user) = (FileTime::default(), FileTime::default(), FileTime::default());
    // SAFETY: all outputs are writable FILETIME structures; no handle or privilege is needed.
    if unsafe { GetActiveProcessorGroupCount() != 1 || GetSystemTimes(&mut idle, &mut kernel, &mut user) == 0 } {
        return None;
    }
    Some([idle, kernel, user].map(|t| u64::from(t.high) << 32 | u64::from(t.low)))
}

fn system_memory() -> Option<(u64, u64)> {
    let mut memory = Memory { size: size_of::<Memory>() as u32, ..Memory::default() };
    // SAFETY: the sized, writable struct is initialized for this documented read-only call.
    (unsafe { GlobalMemoryStatusEx(&mut memory) } != 0 && memory.total > 0 && memory.available <= memory.total)
        .then_some((memory.total, memory.available))
}

fn fill(dc: Handle, color: u32, rect: Rect) -> bool {
    // SAFETY: only called on a live paint/memory DC. The brush is created and released here.
    unsafe {
        let brush = CreateSolidBrush(color);
        if brush.is_null() {
            return false;
        }
        let filled = FillRect(dc, &rect, brush) != 0;
        DeleteObject(brush);
        filled
    }
}

fn render(dc: Handle, viewport: Rect, dpi: u32, frame: Frame) -> bool {
    let pixels = |dip: i32| dip * dpi.clamp(96, 240) as i32 / 96;
    let inset = pixels(15);
    if !fill(dc, BG, viewport) {
        return false;
    }
    if viewport.right < 2 * inset || viewport.bottom < pixels(35) {
        return true;
    }
    let band = Rect { bottom: pixels(3), ..viewport };
    if !fill(dc, ACCENT, band) {
        return false;
    }
    // SAFETY: DC is owned on this thread. Release only our created font, after restoring
    // the old selection. A borrowed default stock font needs no cleanup.
    unsafe {
        let family: Vec<_> = "Segoe UI".encode_utf16().chain([0]).collect();
        let owned_font = CreateFontW(-pixels(16), 0, 0, 0, 400, 0, 0, 0, 1, 0, 0, 5, 0, family.as_ptr());
        let font = if owned_font.is_null() { GetStockObject(17) } else { owned_font };
        let prior_font = SelectObject(dc, font);
        let prior_mode = SetBkMode(dc, 1); // TRANSPARENT
        let prior_color = SetTextColor(dc, ACCENT);
        let line = |text: &str, y: i32, color: u32| {
            let at = pixels(y);
            if at + pixels(15) <= viewport.bottom {
                let mut area = Rect { left: inset, top: at, right: viewport.right - inset, bottom: at + pixels(25) };
                let wide: Vec<u16> = text.encode_utf16().collect();
                SetTextColor(dc, color);
                // length excludes a terminator. SINGLELINE | END_ELLIPSIS | NOPREFIX.
                DrawTextW(dc, wide.as_ptr(), wide.len() as i32, &mut area, 0x8820);
            }
        };
        line("NEXORA · СИСТЕМНЫЕ РЕСУРСЫ", 15, ACCENT);
        for (i, label) in frame.lines().into_iter().enumerate() {
            line(&label, 45 + i as i32 * 25, if i < 2 { INK } else { MUTED });
        }
        if !prior_font.is_null() && prior_font as isize != -1 {
            SelectObject(dc, prior_font);
        }
        if !owned_font.is_null() { DeleteObject(owned_font); }
        if prior_mode != 0 { SetBkMode(dc, prior_mode); }
        if prior_color != u32::MAX { SetTextColor(dc, prior_color); }
    }
    true
}

extern "system" fn window_proc(window: Handle, message: u32, wp: usize, lp: isize) -> isize {
    // SAFETY: Windows supplies the callback's own live HWND and message values. Painting and
    // timer handles are scoped to this HWND; externally supplied lparam is never dereferenced.
    unsafe {
        match message {
            WM_CREATE => {
                VIEW.with_borrow_mut(|state| state.sample());
                if SetTimer(window, TIMER, 2_000, null_mut()) == 0 { -1 } else { 0 }
            }
            WM_TIMER if wp == TIMER => {
                let expired = VIEW.with_borrow(|state| state.lifetime.elapsed() >= Duration::from_secs(600));
                if expired {
                    DestroyWindow(window);
                } else if IsWindowVisible(window) == 0 || IsIconic(window) != 0 {
                    VIEW.with_borrow_mut(View::pause);
                } else {
                    let sampled = VIEW.with_borrow_mut(|state| {
                        if state.refreshed.is_some_and(|at| at.elapsed() < Duration::from_millis(1900)) {
                            return false;
                        }
                        state.sample();
                        true
                    });
                    if sampled { InvalidateRect(window, null(), 0); }
                }
                0
            }
            WM_PAINT => {
                let mut paint: Paint = std::mem::zeroed();
                let dc = BeginPaint(window, &mut paint);
                if !dc.is_null() {
                    let mut area = Rect::default();
                    if GetClientRect(window, &mut area) != 0 {
                        let frame = VIEW.with_borrow(|state| state.frame);
                        render(dc, area, GetDpiForWindow(window), frame);
                    }
                    EndPaint(window, &paint);
                }
                0
            }
            WM_DPICHANGED => {
                // Use the DPI queried from our HWND at the next paint; no foreign pointer is read.
                InvalidateRect(window, null(), 0);
                0
            }
            WM_DESTROY => {
                KillTimer(window, TIMER);
                PostQuitMessage(0);
                0
            }
            _ => DefWindowProcW(window, message, wp, lp),
        }
    }
}

pub fn preview() -> u8 {
    // SAFETY: use only our module and a newly registered private top-level class. Any
    // handles/pointers supplied to creation are owned by this executable, not by Explorer.
    unsafe {
        SetProcessDpiAwarenessContext(-4isize as Handle); // PMv2, this process only.
        let instance = GetModuleHandleW(null());
        let name: Vec<_> = "NexoraV13NativePreview".encode_utf16().chain([0]).collect();
        let title: Vec<_> = "NEXORA · нативный предпросмотр".encode_utf16().chain([0]).collect();
        let class = Class { style: 3, callback: window_proc, class_extra: 0, window_extra: 0, instance,
            icon: null_mut(), cursor: null_mut(), background: null_mut(), menu: null(), name: name.as_ptr() };
        if instance.is_null() || RegisterClassW(&class) == 0 { return 1; }
        let dpi = GetDpiForSystem().clamp(96, 240) as i32;
        let window = CreateWindowExW(0, name.as_ptr(), title.as_ptr(), 0x00cf_0000, i32::MIN, i32::MIN,
            410 * dpi / 96, 236 * dpi / 96,
            null_mut(), null_mut(), instance, null_mut());
        if window.is_null() { return 1; }
        ShowWindow(window, 4); // SW_SHOWNOACTIVATE; no topmost or focus request.
        let mut message: Msg = std::mem::zeroed();
        loop {
            let result = GetMessageW(&mut message, null_mut(), 0, 0);
            if result <= 0 {
                if result < 0 { DestroyWindow(window); return 1; }
                return 0;
            }
            TranslateMessage(&message);
            DispatchMessageW(&message);
        }
    }
}

fn render_dib(frame: Frame, dpi: u32) -> bool {
    const WIDTH: i32 = 360;
    const HEIGHT: i32 = 190;
    let head = DibHeader { size: 40, width: WIDTH, height: -HEIGHT, planes: 1, bit_count: 32, rest: [0; 6] };
    // SAFETY: create only a private memory context and 32-bit bitmap; no HWND or display
    // surface is created. The bounded slice is read after GdiFlush and before bitmap deletion.
    unsafe {
        let dc = CreateCompatibleDC(null_mut());
        if dc.is_null() { return false; }
        let mut bits = null_mut();
        let bitmap = CreateDIBSection(dc, &head, 0, &mut bits, null_mut(), 0);
        let prior = if bitmap.is_null() { null_mut() } else { SelectObject(dc, bitmap) };
        let success = if prior.is_null() || prior as isize == -1 || bits.is_null() {
            false
        } else {
            let result = render(dc, Rect { right: WIDTH, bottom: HEIGHT, ..Rect::default() }, dpi, frame);
            if GdiFlush() == 0 || !result {
                false
            } else {
                let pixels = std::slice::from_raw_parts(bits.cast::<u32>(), (WIDTH * HEIGHT) as usize);
                let rgb = |p: u32| p & 0x00ff_ffff;
                let panel = rgb(pixels[3_600]);
                let accent = rgb(pixels[0]);
                panel != 0 && accent != panel &&
                    // Verify actual text pixels below the accent band, not just a solid background.
                    pixels[(WIDTH as usize) * 8..].iter().any(|&p| rgb(p) != panel && rgb(p) != 0)
            }
        };
        if !prior.is_null() && prior as isize != -1 { SelectObject(dc, prior); }
        if !bitmap.is_null() { DeleteObject(bitmap); }
        DeleteDC(dc);
        success
    }
}

pub fn offscreen() -> u8 {
    let mut view = View::new();
    view.sample();
    std::thread::sleep(Duration::from_millis(650));
    view.sample();
    let frame = view.frame;
    let result = render_dib(frame, 96) && render_dib(frame, 144);
    let status = if result { "PASS" } else { "FAILED" };
    let cpu = if frame.cpu.is_some() { "MEASURED" } else { "NOT_AVAILABLE" };
    let ram = if frame.memory.is_some() { "MEASURED" } else { "NOT_AVAILABLE" };
    let source = option_env!("NEXORA_SOURCE_COMMIT").filter(|sha| sha.len() == 40 &&
        sha.bytes().all(|c| c.is_ascii_digit() || (b'a'..=b'f').contains(&c))).unwrap_or("unbound");
    println!(r#"{{"schema":"nexora.widget-preview.v13","outcome":"{status}","scenario":"gdi-offscreen-96-144","source":"{source}","cpu":"{cpu}","ram":"{ram}","gpu":"NOT_AVAILABLE","desktopAcceptance":false}}"#);
    if result { 0 } else { 1 }
}
