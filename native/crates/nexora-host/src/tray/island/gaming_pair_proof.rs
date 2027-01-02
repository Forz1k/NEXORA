// Compiled ONLY for a disposable hosted package. Never exposes a message, CLI switch, image,
// capture target, PID or control. Tests the actual product WndProc on its own thread and DIB.
use super::{Island, Rect, paint::PaintTestDib};
use std::io::{self, Write};
#[link(name = "user32")]
unsafe extern "system" {
    fn SendMessageW(w: super::Raw, msg: u32, a: usize, b: isize) -> isize;
}
pub(super) fn write(island: &Island) -> io::Result<()> {
    let v11 = std::env::var("GITHUB_REF").as_deref()
        == Ok("refs/heads/feature/gaming-hub-v1-1-physical-visual")
        && std::env::var("GITHUB_EVENT_NAME").as_deref() == Ok("push")
        && std::env::var("NEXORA_GAMING_ICON_PAIR").as_deref() == Ok("1");
    if std::env::var("NEXORA_GAMING_ISLAND_LOCAL_PRINT_QA").as_deref() != Ok("1")
        || std::env::var("NEXORA_ISOLATED_CLIPBOARD_QA").as_deref() != Ok("1")
        || std::env::var("GITHUB_ACTIONS").as_deref() != Ok("true")
        || std::env::var("RUNNER_ENVIRONMENT").as_deref() != Ok("github-hosted")
        || std::env::var("GITHUB_REPOSITORY").as_deref() != Ok("Forz1k/NEXORA")
        || (!v11
            && !matches!(
                std::env::var("GITHUB_REF").as_deref(),
                Ok("refs/heads/feature/gaming-hub-v1-island-snapshot"
                    | "refs/heads/feature/gaming-hub-v3-measured-reports"
                    | "refs/heads/feature/gaming-hub-v5-live-alerts"
                    | "refs/heads/feature/gaming-hub-v8-lifecycle"
                    | "refs/heads/feature/gaming-hub-v13-device-slots")
            ))
    {
        return Err(io::ErrorKind::PermissionDenied.into());
    }
    let w = island.data.window.get();
    let mut r = Rect::default();
    let mut pid = 0;
    if w.is_null()
        || unsafe { super::super::GetWindowThreadProcessId(w, &mut pid) } == 0
        || pid != std::process::id()
        || unsafe { super::GetClientRect(w, &mut r) } == 0
        || !(32..=1200).contains(&r.r)
        || !(12..=400).contains(&r.b)
    {
        return Err(io::ErrorKind::InvalidData.into());
    }
    let dib = PaintTestDib::new(r.r, r.b);
    let mut both = 0;
    for (msg, sentinel) in [(0x317, 0x00ff17e7u32), (0x318, 0x0013d5fau32)] {
        dib.reset(sentinel);
        unsafe { SendMessageW(w, msg, dib.dc as usize, 4) };
        let out = dib.snapshot(); // volatile owned memory only; never export the pixels
        let this = if out.iter().all(|v| *v == sentinel) {
            b'P'
        } else {
            let mut ink = out
                .iter()
                .copied()
                .map(|v| v & 0xffffff)
                .filter(|v| *v != sentinel);
            if ink.next().is_some_and(|first| ink.any(|v| v != first)) {
                b'C'
            } else {
                b'?'
            }
        };
        both = if both == 0 || both == this {
            this
        } else {
            b'?'
        };
    }
    // E5-only in-process diagnostic: state classes, never export a synthetic numerical value or pixels.
    // These letters are possible only when both actual external paint messages were first proven denied.
    if both == b'P'
        && let Some(view) = super::paint::visible_game(&island.data)
        && view.alert.is_some()
    {
        both = if view.mean100.is_some() { b'B' } else { b'A' };
    }
    if both == b'P'
        && let Some(n) = super::paint::visible_game(&island.data).and_then(|v| v.cue)
    {
        both = if n.phase == 2 { b'L' } else { b'E' };
    }
    if both == b'P'
        && std::env::var("GITHUB_REF").as_deref()
            == Ok("refs/heads/feature/gaming-hub-v13-device-slots")
        && let Some(v) = super::paint::visible_game(&island.data)
        && v.priority == 501
    {
        both = if v.board.is_some_and(|b| {
            b.temp == Some(64) && b.busy == Some(0) && b.vram == Some((0, 3u64 << 30))
        }) {
            b'D'
        } else if v.board.is_none() {
            b'U'
        } else {
            b'?'
        };
    }
    if v11 && both == b'P' && island.data.game_tile.borrow().is_some() {
        let d = &*island.data;
        let c = d.compact_layout(d.logical(r.r)).core;
        if c.r - c.l < 88 || !d.frame.get().is_some_and(|g| g.compact()) {
            return Err(io::ErrorKind::InvalidData.into());
        }
        // Same private render routine, exactly the mark lane; no screen source or pixel output.
        if !super::paint::render_actual(dib.dc, w, d) {
            return Err(io::ErrorKind::InvalidData.into());
        }
        let a = dib.snapshot();
        let tile = d.game_tile.take();
        let ok = super::paint::render_actual(dib.dc, w, d);
        d.game_tile.replace(tile);
        if !ok {
            return Err(io::ErrorKind::InvalidData.into());
        }
        let b = dib.snapshot();
        let mut changed = 0;
        for y in d.dip((c.t + c.b) / 2 - 10)..d.dip((c.t + c.b) / 2 + 10) {
            for x in d.dip(c.l + 12)..d.dip(c.l + 32) {
                if x < 0 || y < 0 || x >= r.r || y >= r.b {
                    return Err(io::ErrorKind::InvalidData.into());
                }
                let i = (y * r.r + x) as usize;
                if ((a[i] ^ b[i]) & 0x00ff_ffff) != 0 {
                    changed += 1;
                }
            }
        }
        both = if changed >= 12 { b'I' } else { b'?' };
    }
    io::stdout().write_all(&[both])?;
    io::stdout().flush()
}
