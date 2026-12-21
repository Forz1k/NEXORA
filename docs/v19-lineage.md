# V19 integration base and release gate

V19 continues draft PR #41 on `feature/v18-product-runtime`. The branch cut started at
`ac9e382a449e36dcdb147738d94edc96bff6ddea` (tree `f3dc3c9824174c053e75102a9a1638871f6455b9`).
No branch rewrite, main merge, repository visibility change, or release is part of this work.

## Stack reconciliation

The V17 reviews were right that PR #39 and PR #40 diverged at
`586e11aa6070b9c07889d8579884715f72cbf9a6`. The two entries unique to #39's direct history
are the #38 widget cadence change (`b9c3e51`) and the #39 base-alignment merge (`305ed9d`).
The latter carries the former: compared to the divergence point, it introduces the widget documentation,
cadence policy, geometry deadline computation, widget host change and Foundation test.

PR #41 descends from the exact integration commit `687844d0d2c7e49e7f370c25cc4ebc54aa4e583f`.
Ordered parents are the reviewed heads of #39 (`305ed9dce308e4ec83147e068cc0e37e60605ce6`)
and #40 (`5b49b6487af93dd70efe740810836b290036c031`); #38 (`b9c3e51decae0a23bdc5697ff05386503c634457`)
is also an ancestor. The integration tree equals the #40 tree byte-for-byte:
`a82f1319d9274117ee5f90760462e4c9b649a79b`. This is an ancestry consolidation, not a reason to cherry-pick
the same two changes or replace the accepted physical artifact.

Content review of `DesktopWidgetHost.cs` and the Foundation test program against #39 shows that #40
retains geometry invalidation, the 50-ms boundary and quiet/hidden scheduling, plus the monotonic-clock
test and existing cadence tests. #40 extends network widgets with a shared adapter subscription,
2-second wait, sequence/freshness checks and disposal on hide. Foundation adds a test proving a
consumer timeout neither cancels nor restarts a shared read, plus plan comparison coverage.
Validate new changes on the exact #41 workflow-tested tree, not by inheriting this historical evidence.

## Keep these results separate

- V17 physical Runtime hour is historical; no replay without a new scenario.
- V18 physical candidate: `c177296e0ad71dd88b0aa52c6735458370baff23`; its bundle is immutable.
- V18 hosted Extended runs 50754946092 and 50757200248 failed. Retain them.
- V19 core, extended, portable payload and actual physical desktop/tray/Gaming checks are discrete gates.
  A hosted child launch does not prove a notification menu click or Explorer desktop attachment.
- No final release or merge to main before independent acceptance.
