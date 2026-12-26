# V26 — engineering status before final integration
| Work | Status | Evidence / limits |
|---|---|---|
| P1 explicit media session choice | AUTOMATED QA PASSED (component) | actual Windows two distinct same-app owned sessions, selected noncurrent control and removal fence; prior FAIL retained. |
| P3 ordinary Windows provisioned cert | AUTOMATED QA PASSED (component hosted fixture) | exact leaf-only owned test provisioning, read-only app, real TLS, revocation latch, fresh approval, zero observed residue. Owner provisioning itself and physical client remain NOT_RUN. |
| P3.3 synthetic memory-only transfer | AUTOMATED QA PASSED (component) | 4,416 authored bytes, digest verified, no publication, actual Windows 33/33; partial abort/revoke/race and symlink/hardlink sentinels. No real file destination or phone. |
| P3 combined | AUTOMATED QA PASSED (component) | 60 core, 45 TLS, 33 transfer, 26 store fixture in exact Windows CI. |
| P4 typed appearance sequence | AUTOMATED QA PASSED (lab) | 21 unit, 17 actual CLI incl 60s expiry, preview/undo conflict preserved. Windows component gate; in-app editor tracked separately. |
| P1/P3 physical | BLOCKED | No real owner PC, real iPhone, separate consent required. |
| P2 voice/chat/AI | UNAVAILABLE | Basic SDK cannot safely accept arbitrary text. Official plan sharing needs registered client and permission. |
| P5 full wallpaper/widget evolution | NOT STARTED | Existing engine preserved; V25 Power widget implemented and hosted tested. |
| REL | BLOCKED | No main merge, public installer or final acceptance. |
