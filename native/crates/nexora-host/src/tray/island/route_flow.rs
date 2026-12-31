//! Geometry of the six passive public route bodies. No user state, handles,
//! media, raster copies or animation clocks. Input is the presented aperture
//! in DIPs (including a carried/reversed shell), not an assumed spring time.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub(crate) struct RouteFlow {
    pub(crate) width: i32,
    pub(crate) x0: i32,
    pub(crate) lift: i32,
}

impl RouteFlow {
    pub(crate) fn layout(
        left: i32,
        right: i32,
        height: i32,
        target_width: i32,
        target_height: i32,
        utility: bool,
    ) -> Option<Self> {
        if right <= left || target_width <= 0 || target_height < 68 {
            return None;
        }
        // Tall pages borrow some space below the travelling header until the
        // real navigation fits. Sound/Power already start directly below it.
        let settle = target_height.min(270);
        let rise = if utility { 17 } else { 58 };
        let travel = settle - 48;
        let lift = (rise * (settle - height).clamp(0, travel) + travel / 2) / travel;
        Some(Self {
            width: (right - left).min(target_width),
            x0: left,
            lift,
        })
    }
}

/// Retain the single approved uncompressed portrait box (including its
/// DPI rounding). Constrain both dimensions by one uniform scale when
/// either column width or work-area height runs out.
pub(crate) fn contain_portrait(w: i32, h: i32, available_w: i32, available_h: i32) -> (i32, i32) {
    let (a, b) = (available_w.clamp(1, w), available_h.clamp(1, h));
    if i64::from(a) * i64::from(h) <= i64::from(b) * i64::from(w) {
        (
            a,
            ((i64::from(a) * i64::from(h) + i64::from(w) / 2) / i64::from(w)).clamp(1, i64::from(b))
                as i32,
        )
    } else {
        (
            ((i64::from(b) * i64::from(w) + i64::from(h) / 2) / i64::from(h)).clamp(1, i64::from(a))
                as i32,
            b,
        )
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn original_portrait_box_or_uniform_contain_never_stretches() {
        for dpi in [76, 96, 120, 144, 168, 192] {
            let dp = |v: i32| (v * dpi + 48) / 96;
            let (w, h) = (dp(206), dp(272));
            for aw in [dp(56), dp(124), w, w + 40] {
                for ah in [dp(72), dp(125), h, h + 35] {
                    let (x, y) = contain_portrait(w, h, aw, ah);
                    assert!(x <= aw && y <= ah && x <= w && y <= h);
                    assert!((x * h - y * w).abs() <= h.max(w)); // <1 px quantization
                }
            }
            assert_eq!(contain_portrait(w, h, w, h), (w, h));
        }
    }

    #[test]
    fn aperture_retargets_without_endpoint_handoff_or_direction_history() {
        for target in [340, 408, 550, 640, 850] {
            for (height, utility, first_ink) in [
                (230, true, 62),
                (250, true, 62),
                (307, false, 118),
                (400, false, 112),
                (540, false, 105),
                (566, false, 106),
            ] {
                let frame = |p: i32| {
                    let mix =
                        |a: i32, b: i32| a + ((b - a) as f32 * p as f32 / 200.).round() as i32;
                    let left = mix(188, 17);
                    RouteFlow::layout(
                        left,
                        left + mix(197, target),
                        mix(36, height),
                        target,
                        height,
                        utility,
                    )
                    .unwrap()
                };
                let forward: Vec<_> = (0..=200).map(frame).collect();
                for (from, to) in [(200i32, 88i32), (88, 171), (171, 23), (23, 200)] {
                    for i in 0..=(from - to).abs() {
                        let p = if from > to { from - i } else { from + i };
                        assert_eq!(frame(p), forward[p as usize]);
                        assert!(first_ink - frame(p).lift >= 42);
                    }
                }
                assert!(forward.windows(2).all(|s| s[1].lift <= s[0].lift
                    && s[1].width >= s[0].width
                    && (s[1].lift - s[0].lift).abs() <= 2));
                assert_eq!(
                    frame(200),
                    RouteFlow {
                        width: target,
                        x0: 17,
                        lift: 0
                    }
                );
                assert_eq!(frame(195).lift, 0);
            }
        }
    }

    #[test]
    fn refuses_degenerate_extent_and_never_extends_beyond_rest_width() {
        assert!(RouteFlow::layout(10, 10, 180, 640, 400, false).is_none());
        assert!(RouteFlow::layout(0, 200, 80, 0, 400, false).is_none());
        assert!(RouteFlow::layout(0, 200, 36, 640, 55, true).is_none());
        let carried = RouteFlow::layout(17, 890, 341, 640, 400, false).unwrap();
        assert_eq!(
            carried,
            RouteFlow {
                width: 640,
                x0: 17,
                lift: 0
            }
        );
    }
}
