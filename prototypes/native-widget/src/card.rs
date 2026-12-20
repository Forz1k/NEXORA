#[derive(Clone, Copy, Debug, Default)]
pub struct Frame {
    pub cpu: Option<u64>,
    pub memory: Option<(u64, u64)>,
}

pub fn cpu_delta(a: [u64; 3], b: [u64; 3], milliseconds: u64) -> Option<u64> {
    if !(500..=8_000).contains(&milliseconds) {
        return None;
    }
    let idle = b[0].checked_sub(a[0])?;
    let kernel = b[1].checked_sub(a[1])?;
    let user = b[2].checked_sub(a[2])?;
    let elapsed = kernel.checked_add(user)?;
    if elapsed == 0 || idle > kernel {
        return None;
    }
    // Kernel time already includes idle. Scale in u128 to avoid overflowing FILETIME deltas.
    let busy = u128::from(elapsed - idle);
    Some(((busy * 100 + u128::from(elapsed) / 2) / u128::from(elapsed)) as u64)
}

impl Frame {
    pub fn lines(self) -> [String; 4] {
        let cpu = self.cpu.filter(|value| *value <= 100).map_or_else(
            || "CPU  —".to_owned(),
            |x| format!("CPU  {x}%"),
        );
        let ram = match self.memory {
            Some((total, available)) if total > 0 && available <= total => {
                let gib = 1_073_741_824.0;
                format!(
                    "RAM  {:.1} / {:.1} ГиБ",
                    (total - available) as f64 / gib,
                    total as f64 / gib,
                )
            }
            _ => "RAM  —".to_owned(),
        };
        [
            cpu,
            ram,
            "GPU / VRAM  —  ·  Сеть  —".to_owned(),
            "Предпросмотр · не привязан к рабочему столу".to_owned(),
        ]
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn windows_cpu_uses_deltas_and_excludes_idle() {
        assert_eq!(cpu_delta([0, 0, 0], [30, 50, 10], 1000), Some(50));
        assert_eq!(cpu_delta([3, 5, 0], [13, 15, 0], 500), Some(0));
        assert_eq!(cpu_delta([0, 0, 0], [0, 0, u64::MAX], 8000), Some(100));
        assert_eq!(cpu_delta([30, 50, 10], [0, 0, 0], 1000), None);
        assert_eq!(cpu_delta([0, 0, 0], [51, 50, 10], 1000), None);
        assert_eq!(cpu_delta([0, 0, 0], [0, 0, 0], 1000), None);
        assert_eq!(cpu_delta([0, 0, 0], [30, 50, 10], 499), None);
        assert_eq!(cpu_delta([0, 0, 0], [30, 50, 10], 8001), None);
    }

    #[test]
    fn unknown_and_invalid_readings_are_not_fabricated() {
        let labels = Frame { cpu: Some(0), memory: Some((0, 9)) }.lines();
        assert_eq!(&labels[..3], ["CPU  0%", "RAM  —", "GPU / VRAM  —  ·  Сеть  —"]);
        let labels = Frame::default().lines();
        assert_eq!(labels[0], "CPU  —");
        assert_eq!(labels[1], "RAM  —");
        let labels = Frame { cpu: Some(101), memory: Some((2 << 30, 1 << 30)) }.lines();
        assert_eq!(labels[0], "CPU  —");
        assert_eq!(labels[1], "RAM  1.0 / 2.0 ГиБ");
    }
}
