# V20 desktop-layout rollback guard

V19 strictly reads the raw desktop-widgets-v1.json array. It rejects Slot, Panel and Font even if set to zero. A V20-only card is not automatically flattened, discarded or silently applied to V19.

Before explicitly applying the first expanded layout, Studio preserves exact prior V19-compatible bytes once in desktop-widgets-v19-rollback.json. It never overwrites that copy. If the previous layout file did not exist, the copy is an empty V19 layout (no prior cards). If an earlier V20 build already replaced the only old copy, NEXORA cannot reconstruct it; the modern layout remains unchanged and is not reported as compatible. If V19 copy creation fails, that attempted change from a legacy layout is not saved.

"Save a V19 copy…" reads the active file if V19-compatible, otherwise its verified frozen copy, and writes only to the new destination chosen outside the active profile. It does not import, restore, change the live profile, start a worker, write the opt-in marker or authorize background rendering. V20's separate .nexora-widgets.json export still preserves the expanded draft.

Downgrading is not automatic. Keep separate backups of the modern profile and the V19-compatible export. If you choose to restore the exported desktop layout, first exit Studio and Native Host, use a separate V19 profile or retain the modern active file, then place the exact exported bytes under V19's desktop-widgets-v1.json name. Do not copy or reuse a runtime opt-in marker across profiles. Display slots must exist on the restored PC. This protects the desktop placement file, not complete cross-version installation, process lifecycle or other profile schemas.
