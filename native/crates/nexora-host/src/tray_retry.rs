//! Bounded policy for the user-selected shell icon. No background polling.
#[derive(Clone, Copy, PartialEq, Eq, Debug)]
pub(crate) enum ShellStep {
    Registered,
    Retry(u32),
    Unavailable,
}

pub(crate) fn shell_step(registered: bool, failures: usize) -> ShellStep {
    if registered {
        ShellStep::Registered
    } else {
        [250, 750, 2000]
            .get(failures)
            .copied()
            .map_or(ShellStep::Unavailable, ShellStep::Retry)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn temporary_shell_unavailability_recovers_or_stops_without_an_idle_timer() {
        assert_eq!(shell_step(false, 0), ShellStep::Retry(250));
        assert_eq!(shell_step(false, 1), ShellStep::Retry(750));
        assert_eq!(shell_step(false, 2), ShellStep::Retry(2000));
        assert_eq!(shell_step(false, 3), ShellStep::Unavailable);
        assert_eq!(shell_step(false, usize::MAX), ShellStep::Unavailable);
        for at in 0..=4 {
            assert_eq!(shell_step(true, at), ShellStep::Registered);
        }
    }
}
