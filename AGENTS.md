# NEXORA contribution guidance
- Target Windows 10 22H2 x64 (19045) first; Windows 11 x64 is secondary; use ordinary user rights, offline core, and independent modules.
- Keep main stable. Major work lives on feature branches and in PRs; update roadmap, changelog, and implementation evidence.
- Build, review, test the actual entry point in Windows, and record any unmet gate. Do not label cross-compilation or a visual concept as runtime acceptance.
- Never store credentials, capture unrelated user content, disable Windows security, or activate experimental shell hooks by default.
- All system setting changes must be reversible and explicitly enabled. Privacy-sensitive inputs and network services are opt-in.
- No public distribution, external Cloudflare deployment, services with charges, or paid APIs without the owner's approval.
- Review upstream licenses before using external code or artwork; retain required notices. No code or product assets from TeachApp.

## CI artifact budget
- Every normal PR must still pass the full Windows build/test/install/launch/uninstall gate. A successful normal PR no longer publishes a large installer automatically.
- When a downloadable candidate is required, use the `ci:installer` PR label or prefix its title with `[installer]`; remove the opt-in when no longer needed. Installer artifacts from PRs and main pushes expire after one day; a manual workflow run retains its installer for seven days.
- Download and verify any artifact used for a later exact-package/upgrade test before it expires; do not silently substitute a different build or delete a pinned baseline. Keep private artifacts private. Failed-run diagnostics are retained for seven days; successful-run diagnostics for one day. Diagnostic upload failure must not mask a failed verification step.
