# NEXORA contribution guidance
- Target Windows 10 22H2 x64 (19045) first; Windows 11 x64 is secondary; use ordinary user rights, offline core, and independent modules.
- Keep main stable. Major work lives on feature branches and in PRs; update roadmap, changelog, and implementation evidence.
- Build, review, test the actual entry point in Windows, and record any unmet gate. Do not label cross-compilation or a visual concept as runtime acceptance.
- Never store credentials, capture unrelated user content, disable Windows security, or activate experimental shell hooks by default.
- All system setting changes must be reversible and explicitly enabled. Privacy-sensitive inputs and network services are opt-in.
- No public distribution, external Cloudflare deployment, services with charges, or paid APIs without the owner's approval.
- Review upstream licenses before using external code or artwork; retain required notices. No code or product assets from TeachApp.
