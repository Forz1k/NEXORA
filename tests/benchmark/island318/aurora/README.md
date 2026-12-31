# V318 localized Aurora experiment (not a release gate)

Run only if the independent owned-window pixel-parity fixture accepts the
moving-only GDI+ clip. Explicit marker `[V318_AURORA_EXPERIMENT]` permits a
separate hosted Windows job comparing exact G and the exact experimental
candidate in AB/BA/BA/AB order (8 fresh processes). G gets **only**
`perf_qa.rs` from the exact candidate (compiled only in tests); byte
identity of that fixture and staged tree, native executable SHA, source
trees, environment and per-process receipts are recorded. The pinned
Windows Release test executable is selected by the existing Cargo artifact
selector, and the same owned-subprocess verifier executes it with a private
fresh profile. Neither the owner PC nor any real source is accessed.

One warmup open/close, then 20 actual Aurora open/close cycles per process.
The exact original timer/paint pump, process CPU meter and successful own
present bookkeeping are reused. The original timing fixture disables broad
ambient animation whilst still drawing the actual local halo and approved
portrait/avatar. No fixed-progress injection, capture, providers, section
profiler or 900-second soak. Every cycle must actually open/close, present
in both directions and terminate the owned window. Operation counts and
timestamps are independently reconciled against the raw successful-present
trace.

The reducer preserves all pairs, shows separate kernel+user CPU, CPU per
cycle/present, resource counters, counts and p50/95/99/max gaps. Natural
timer count/rate variation >5% in any pair or median p95/p99 >1ms / max >5ms
is a review flag, not an accepted speed improvement. Candidate CPU must
improve overall and per successful present in at least 3/4 pairs, with
negative medians. A clean exploratory result still needs independent
review, exact byte parity and full uninstrumented V318 timing. This is not
display FPS or physical evidence.
