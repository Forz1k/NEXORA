//! The owner's Island appearance, chosen in Studio: accent theme, size, opacity, placement and
//! how it opens. Five bounded numbers in one local text file; no command, path or text is
//! accepted from it. Studio posts a registered message only to say "read the file again".
use std::sync::OnceLock;

const HEAD: &str = "nexora-island-look 1";

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(super) struct Look {
    /// 0 Aurora, 1 Obsidian, 2 Ocean, 3 Sakura, 4 Pure.
    pub(super) theme: u8,
    /// Percent of the system scale.
    pub(super) scale: u32,
    /// Percent; the lower bound keeps text readable.
    pub(super) opacity: u32,
    /// Touches the upper screen edge instead of floating below it.
    pub(super) edge: bool,
    /// Opens by click only, not by hover.
    pub(super) click: bool,
}
impl Default for Look {
    fn default() -> Self {
        Self {
            theme: 0,
            scale: 100,
            opacity: 100,
            edge: false,
            click: false,
        }
    }
}
impl Look {
    /// Anything unexpected rejects the whole file, so a damaged one means the default look.
    pub(super) fn parse(text: &str) -> Option<Self> {
        let rest = text.trim_end().strip_prefix(HEAD)?;
        let mut parts = [0u32; 5];
        let mut words = rest.split_ascii_whitespace();
        for slot in &mut parts {
            *slot = words.next()?.parse().ok()?;
        }
        let [theme, scale, opacity, edge, click] = parts;
        (words.next().is_none()
            && theme <= 4
            && (80..=120).contains(&scale)
            && (60..=100).contains(&opacity)
            && edge <= 1
            && click <= 1)
            .then_some(Self {
                theme: theme as u8,
                scale,
                opacity,
                edge: edge == 1,
                click: click == 1,
            })
    }
    pub(super) fn alpha(self) -> u8 {
        (self.opacity * 255 / 100) as u8
    }
    /// Moves only the violet family of the approved palette. Status colors keep their meaning.
    pub(super) fn tint(self, color: u32) -> u32 {
        if self.theme == 0 {
            return color;
        }
        let [r, g, b] = [16, 8, 0].map(|shift| ((color >> shift) & 255) as f32 / 255.);
        let (max, min) = (r.max(g).max(b), r.min(g).min(b));
        let (light, span) = ((max + min) / 2., max - min);
        let hue = if span < 0.001 {
            250.
        } else if max == r {
            (60. * (g - b) / span).rem_euclid(360.)
        } else if max == g {
            60. * (b - r) / span + 120.
        } else {
            60. * (r - g) / span + 240.
        };
        if !(225. ..=290.).contains(&hue) {
            return color;
        }
        let level = 1. - (2. * light - 1.).abs();
        let part = if level < 0.001 { 0. } else { span / level };
        let (hue, part, light) = match self.theme {
            1 => (hue, part * 0.10, light * 0.82),
            2 => (hue - 40., part, light),
            3 => (hue + 74., part * 0.92, light),
            // Pure: the same steps on a light body, so the ink becomes dark.
            _ => (hue, part * 0.45, 1. - light * 0.86),
        };
        let span = (1. - (2. * light - 1.).abs()) * part.clamp(0., 1.);
        let base = light - span / 2.;
        let step = hue.rem_euclid(360.) / 60.;
        let mid = span * (1. - (step % 2. - 1.).abs());
        let (r, g, b) = match step as u32 {
            0 => (span, mid, 0.),
            1 => (mid, span, 0.),
            2 => (0., span, mid),
            3 => (0., mid, span),
            4 => (mid, 0., span),
            _ => (span, 0., mid),
        };
        [r, g, b].into_iter().fold(0, |acc, v| {
            (acc << 8) | ((v + base).clamp(0., 1.) * 255.).round() as u32
        })
    }
    pub(super) fn load() -> Self {
        profile_text("island-look.txt")
            .and_then(|v| Self::parse(&v))
            .unwrap_or_default()
    }
}

/// Tests never depend on the machine's profile.
#[cfg(test)]
pub(super) fn profile_text(_name: &str) -> Option<String> {
    None
}
/// One small text file from NEXORA's own profile folder.
#[cfg(not(test))]
pub(super) fn profile_text(name: &str) -> Option<String> {
    use std::io::Read;
    use std::os::windows::ffi::OsStringExt;
    #[repr(C)]
    struct Guid(u32, u16, u16, [u8; 8]);
    const LOCAL_APP_DATA: Guid = Guid(
        0xf1b3_2785,
        0x6fba,
        0x4fcf,
        [0x9d, 0x55, 0x7b, 0x8e, 0x7f, 0x15, 0x70, 0x91],
    );
    #[link(name = "shell32")]
    unsafe extern "system" {
        fn SHGetKnownFolderPath(
            folder: *const Guid,
            flags: u32,
            token: super::Raw,
            output: *mut *mut u16,
        ) -> i32;
    }
    #[link(name = "ole32")]
    unsafe extern "system" {
        fn CoTaskMemFree(value: super::Raw);
    }
    let mut home = std::ptr::null_mut();
    let result =
        unsafe { SHGetKnownFolderPath(&LOCAL_APP_DATA, 0, std::ptr::null_mut(), &mut home) };
    if home.is_null() {
        return None;
    }
    // SAFETY: a successful call returns a NUL-terminated buffer; reading stops at that NUL.
    let folder = (result >= 0).then(|| unsafe {
        let len = (0..32_767).take_while(|i| *home.add(*i) != 0).count();
        std::ffi::OsString::from_wide(std::slice::from_raw_parts(home, len))
    });
    unsafe { CoTaskMemFree(home.cast()) };
    let path = std::path::PathBuf::from(folder?).join("NEXORA").join(name);
    let mut text = String::new();
    std::fs::File::open(path)
        .ok()?
        .take(512)
        .read_to_string(&mut text)
        .ok()?;
    Some(text)
}

/// Shared with Studio by name. Zero means registration failed and never matches.
pub(super) fn message() -> u32 {
    #[link(name = "user32")]
    unsafe extern "system" {
        fn RegisterWindowMessageW(name: *const u16) -> u32;
    }
    static ID: OnceLock<u32> = OnceLock::new();
    *ID.get_or_init(|| unsafe {
        RegisterWindowMessageW(super::wide("NEXORA.Island.Look.v1").as_ptr())
    })
}

#[cfg(test)]
mod tests {
    use super::Look;
    #[test]
    fn only_a_complete_bounded_file_is_accepted() {
        assert_eq!(
            Look::parse("nexora-island-look 1 2 110 90 1 1\r\n"),
            Some(Look {
                theme: 2,
                scale: 110,
                opacity: 90,
                edge: true,
                click: true,
            })
        );
        for bad in [
            "",
            "nexora-island-look 1",
            "nexora-island-look 1 5 100 100 0 0",
            "nexora-island-look 1 0 300 100 0 0",
            "nexora-island-look 1 0 100 10 0 0",
            "nexora-island-look 1 0 100 100 2 0",
            "nexora-island-look 1 0 100 100 0 0 1",
            "nexora-island-look 1 0 -1 100 0 0",
            "nexora-island-look 2 0 100 100 0 0",
        ] {
            assert_eq!(Look::parse(bad), None, "{bad}");
        }
    }
    #[test]
    fn themes_move_violet_and_keep_status_colors() {
        let mut look = Look::default();
        assert_eq!(look.tint(0x533b86), 0x533b86);
        for theme in 1..=4 {
            look.theme = theme;
            assert_ne!(look.tint(0x533b86), 0x533b86);
            assert_eq!(look.tint(0x4fd18b), 0x4fd18b);
        }
        // Pure is light: the body is far brighter than its ink.
        let sum = |v: u32| (v >> 16) + ((v >> 8) & 255) + (v & 255);
        assert!(sum(look.tint(0x15132b)) > sum(look.tint(0xf3f5ff)) + 300);
    }
}
