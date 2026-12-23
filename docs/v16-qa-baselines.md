# V16 QA baselines and fixture scope

The historical V15 source is e6aa8d683b4443c2ecd3cf6e979b9f78c3ba50d4,
tree c79dc0fb1a94d28f60461e54baafe70c45aa2e53. The following
digests identify the original physical kit, not a new V16 bundle:

- outer ZIP: 94117a6be47e94d339a41249a2af757c74202850ccd29a29e41783cae27838ac
- embedded Runner: 013c7bec60ac2dafb45a45aa657a69dca27ec6caaafd8f9c3f53723774f0dc09

Verify both before an authorized V15 physical run. Integrity-only is distinct
from RunSafe; a long run, user profiles, desktop changes and games constitute
separate physical scenarios. Hosted Windows never counts as physical evidence.
The V15 workflow and its hour transcript remain bound to the historical commit.
V16 ordinary CI does not repeat that empty headless hour.

## System Care destructive capability

The Rust test harness separates planning, scope-generation verification, policy,
execution and receipts. A consumed token can refer only to the fixture's two
fixed candidate slots. There is no constructor accepting a real path and no
production or FFI entry point. Production deletion remains the managed
executor; native scan observations do not constitute permission to remove.
The Windows adapter retains the exact generated handle, validates the path,
local NTFS volume, one link, stream inventory and bounded byte seal, and marks
disposition only through that handle. A confirmed earlier removal remains in
the report if the scope becomes unavailable later. Logical bytes count only
confirmed removals; they do not represent measured free disk space.

Preservation refers to the result of apply. The test teardown disposes only its
exact still-owned synthetic objects, including intentionally excluded leaves.
