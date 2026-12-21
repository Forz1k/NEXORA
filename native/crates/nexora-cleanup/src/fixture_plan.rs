//! Test-only execution policy. The production library has no mutation entry.
//! Filesystem authority is supplied by the already-owned disposable Windows adapter.
use std::io;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(crate) enum Decision {
    NotSelected,
    CancelledBeforeMutation,
    Changed,
    Blocked,
    ScopeUnavailable,
    DispositionUnconfirmed,
    Removed,
}

#[derive(Clone, Debug, Eq, PartialEq)]
pub(crate) struct Report {
    pub(crate) decisions: [Decision; 2],
    pub(crate) logical_bytes_removed: usize,
}

pub(crate) trait OwnedScope {
    type Generation: Copy + Eq;
    type Seal: Eq;

    fn verified_generation(&self) -> io::Result<Self::Generation>;
    fn observe(&self, slot: usize) -> io::Result<Self::Seal>;
    fn approved_size(&self, slot: usize, seal: &Self::Seal) -> Option<usize>;
    fn remove_held(&mut self, slot: usize) -> io::Result<bool>;
}

// Not cloneable, serializable, publicly constructible or usable with a path.
pub(crate) struct Approved<G, S> {
    generation: G,
    items: [Option<(S, usize)>; 2],
}

pub(crate) fn approve<A: OwnedScope>(
    a: &A,
    selection: &[usize],
) -> io::Result<Approved<A::Generation, A::Seal>> {
    let rejected = || io::Error::other("invalid owned fixture plan");
    if selection.is_empty() || selection.len() > 2 {
        return Err(rejected());
    }
    let generation = a.verified_generation()?;
    let mut items = [None, None];
    for &slot in selection {
        let place = items
            .get_mut(slot)
            .filter(|x| x.is_none())
            .ok_or_else(rejected)?;
        let seal = a.observe(slot)?;
        let size = a.approved_size(slot, &seal).ok_or_else(rejected)?;
        *place = Some((seal, size));
    }
    Ok(Approved { generation, items })
}

pub(crate) fn apply<A: OwnedScope>(
    a: &mut A,
    plan: Approved<A::Generation, A::Seal>,
    mut cancelled: impl FnMut() -> bool,
) -> io::Result<Report> {
    if a.verified_generation()? != plan.generation {
        return Err(io::Error::other("fixture scope differs from approved plan"));
    }
    let mut out = Report {
        decisions: [Decision::NotSelected; 2],
        logical_bytes_removed: 0,
    };
    let mut scope_lost = false;
    // Once observed, cancellation cannot be withdrawn for this one-use approval.
    let mut stop = false;
    let mut cancelled = || {
        if !stop {
            stop = cancelled();
        }
        stop
    };
    for (slot, approval) in plan.items.into_iter().enumerate() {
        let Some((approved, size)) = approval else {
            continue;
        };
        out.decisions[slot] = if cancelled() {
            Decision::CancelledBeforeMutation
        } else if scope_lost || !a.verified_generation().is_ok_and(|g| g == plan.generation) {
            scope_lost = true;
            Decision::ScopeUnavailable
        } else {
            match a.observe(slot) {
                Err(_) => Decision::Blocked,
                Ok(observed) if observed != approved => Decision::Changed,
                Ok(_) if cancelled() => Decision::CancelledBeforeMutation,
                Ok(_) if !a.verified_generation().is_ok_and(|g| g == plan.generation) => {
                    scope_lost = true;
                    Decision::ScopeUnavailable
                }
                Ok(_) => match a.remove_held(slot) {
                    Ok(true) => {
                        out.logical_bytes_removed += size;
                        Decision::Removed
                    }
                    Ok(false) => Decision::DispositionUnconfirmed,
                    Err(_) => Decision::Blocked,
                },
            }
        };
    }
    Ok(out)
}

#[cfg(test)]
mod tests {
    use super::*;
    #[derive(Default)]
    struct Mock {
        lost_after: Option<usize>,
        unavailable: Option<usize>,
        not_confirmed: Option<usize>,
        calls: Vec<usize>,
        payload: [u8; 2],
    }
    impl OwnedScope for Mock {
        type Generation = usize;
        type Seal = u8;
        fn verified_generation(&self) -> io::Result<usize> {
            if self.lost_after == Some(self.calls.len()) {
                return Err(io::Error::other("fixture unavailable"));
            }
            Ok(1)
        }
        fn observe(&self, slot: usize) -> io::Result<u8> {
            if self.unavailable == Some(slot) {
                return Err(io::Error::other("fixture unavailable"));
            }
            Ok(self.payload[slot])
        }
        fn approved_size(&self, _: usize, s: &u8) -> Option<usize> {
            (*s == 0).then_some(1)
        }
        fn remove_held(&mut self, slot: usize) -> io::Result<bool> {
            self.calls.push(slot);
            Ok(self.not_confirmed != Some(slot))
        }
    }

    #[test]
    fn keeps_already_confirmed_receipt_when_scope_lost_mid_batch() {
        let mut a = Mock::default();
        let p = approve(&a, &[0, 1]).unwrap();
        a.lost_after = Some(1);
        let r = apply(&mut a, p, || false).unwrap();
        assert_eq!(r.decisions, [Decision::Removed, Decision::ScopeUnavailable]);
        assert_eq!(a.calls, [0]);
        assert_eq!(r.logical_bytes_removed, 1);
    }

    #[test]
    fn unconfirmed_and_inaccessible_are_not_counted() {
        let mut a = Mock::default();
        let p = approve(&a, &[0, 1]).unwrap();
        a.not_confirmed = Some(0);
        a.unavailable = Some(1);
        let r = apply(&mut a, p, || false).unwrap();
        assert_eq!(
            r.decisions,
            [Decision::DispositionUnconfirmed, Decision::Blocked]
        );
        assert_eq!(r.logical_bytes_removed, 0);
        assert_eq!(a.calls, [0]);
    }

    #[test]
    fn cancellation_after_first_item_preserves_the_partial_receipt() {
        let mut a = Mock::default();
        let p = approve(&a, &[0, 1]).unwrap();
        let mut checkpoints = 0;
        let r = apply(&mut a, p, || {
            checkpoints += 1;
            checkpoints >= 3
        })
        .unwrap();
        assert_eq!(
            r.decisions,
            [Decision::Removed, Decision::CancelledBeforeMutation]
        );
        assert_eq!(a.calls, [0]);
        assert_eq!(r.logical_bytes_removed, 1);
    }

    #[test]
    fn cancellation_and_drift_do_not_mutate() {
        let mut a = Mock::default();
        let p = approve(&a, &[0, 1]).unwrap();
        a.payload[0] = 9;
        let mut observed = 0;
        let r = apply(&mut a, p, || {
            observed += 1;
            observed == 3 // after the second slot's seal, before a mutation
        })
        .unwrap();
        assert_eq!(
            r.decisions,
            [Decision::Changed, Decision::CancelledBeforeMutation]
        );
        assert!(a.calls.is_empty());
    }

    #[test]
    fn cancellation_cannot_be_withdrawn_for_this_approval() {
        let mut a = Mock::default();
        let p = approve(&a, &[0, 1]).unwrap();
        let mut count = 0;
        let r = apply(&mut a, p, || {
            count += 1;
            count == 2
        })
        .unwrap();
        assert_eq!(r.decisions, [Decision::CancelledBeforeMutation; 2]);
        assert_eq!(r.logical_bytes_removed, 0);
        assert!(a.calls.is_empty());
    }
}
