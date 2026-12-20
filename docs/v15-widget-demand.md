# V15 desktop widget demand

The managed widget host keeps V14's per-tick HWND/process/thread ownership and
visibility checks. It no longer resolves a full monitor/work-area placement
on every normal tick: only initial attach, a changed parent position/size/DPI,
restored visibility, display notification, explicit monitor refresh, or a
five-second work-area confirmation can request it. This bounded fallback
covers work-area changes independent of the parent rectangle. Rejecting a
missing/moved monitor continues to use the existing bounded recovery, not
a top-level fallback or a move to a guessed display. There is no new timer
or background task. Steady non-network labels avoid writing unchanged WPF
text values and do not request wall time/CPU/memory for unrelated cards.

The isolated Windows Studio fixture records how often the work-area
provider is called, hides/reveals only its own test parent, verifies a notified
geometry update retains child HWNDs, and advances a synthetic time input to
confirm the fallback. Linux Foundation tests cover pure cadence boundaries
and invalidation only. No desktop, CPU/GPU, or frame-rate improvement is
claimed without physical measurements. WPF remains default; wallpaper media
renderer, background/owned window hosting contract, and Windows settings
are untouched.
