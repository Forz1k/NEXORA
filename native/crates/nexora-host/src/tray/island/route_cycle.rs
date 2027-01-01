//! Deterministic cycle over only the routes admitted by the current painted scene.
pub(crate) fn step<T: Copy + Eq>(current: Option<T>, shift: bool, available: &[T]) -> Option<T> {
    let n = available.len();
    if n == 0 {
        return None;
    }
    let next = current
        .and_then(|t| available.iter().position(|a| *a == t))
        .map_or(if shift { n - 1 } else { 0 }, |i| {
            if shift { (i + n - 1) % n } else { (i + 1) % n }
        });
    Some(available[next])
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn forward_reverse_wrap_and_never_choose_an_absent_slot() {
        // All subsets, not just the normal six-button layout.
        for mask in 0..64 {
            let available: Vec<_> = (0..6).filter(|i| mask & (1 << i) != 0).collect();
            for reverse in [false, true] {
                let mut target = None;
                let mut expected = available.clone();
                if reverse {
                    expected.reverse();
                }
                for x in expected.iter().cycle().take(expected.len() * 2) {
                    target = step(target, reverse, &available);
                    assert_eq!(target, Some(*x));
                }
                if expected.is_empty() {
                    assert_eq!(step(Some(3), reverse, &available), None);
                }
                assert_eq!(
                    step(Some(6), reverse, &available),
                    expected.first().copied()
                );
            }
        }
    }
}
