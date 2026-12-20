//! An opt-in Rust widget renderer. No shell window, settings or filesystem modifications.
#[cfg(any(test, all(windows, target_arch = "x86_64")))]
mod card;
#[cfg(all(windows, target_arch = "x86_64"))]
mod win;

use std::process::ExitCode;

#[derive(Clone, Copy, PartialEq, Eq, Debug)]
enum Mode {
    Offscreen,
    Preview,
}

fn mode(args: impl IntoIterator<Item = std::ffi::OsString>) -> Option<Mode> {
    let mut args = args.into_iter();
    let first = args.next()?;
    if args.next().is_some() {
        return None;
    }
    if first == "--self-test" {
        Some(Mode::Offscreen)
    } else if first == "--preview" {
        Some(Mode::Preview)
    } else {
        None
    }
}

fn main() -> ExitCode {
    let Some(mode) = mode(std::env::args_os().skip(1)) else {
        eprintln!("Usage: nexora-native-widget-preview --self-test | --preview");
        return ExitCode::from(2);
    };
    #[cfg(all(windows, target_arch = "x86_64"))]
    return ExitCode::from(match mode {
        Mode::Offscreen => win::offscreen(),
        Mode::Preview => win::preview(),
    });
    #[cfg(not(all(windows, target_arch = "x86_64")))]
    {
        let _ = mode;
        println!("{}", r#"{"schema":"nexora.widget-preview.v13","outcome":"NOT_RUN","reason":"Windows x64 GDI required","desktopAcceptance":false}"#);
        ExitCode::from(2)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn only_a_single_explicit_switch_can_open_a_preview() {
        assert_eq!(mode([]), None);
        assert_eq!(mode(["--self-test".into()]), Some(Mode::Offscreen));
        assert_eq!(mode(["--preview".into()]), Some(Mode::Preview));
        assert_eq!(mode(["--preview".into(), "--self-test".into()]), None);
        assert_eq!(mode(["--wallpaper".into()]), None);
    }
}
