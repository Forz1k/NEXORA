# Workshop offline trust boundary

A future catalog entry can enter preview only after RSA-PSS/SHA-256 verification against a trusted public key supplied independently of the package. Verify exact UTF-8 bytes, app version, a small allowlist of asset paths and per-file SHA-256/size. Reject duplicate JSON fields and names, oversize manifests/assets, incompatible app versions and unknown metadata. Accepting metadata does not make artwork or JSON safe to parse with a renderer; content syntax validation is separate.

No production key, service, network clients, archive extraction, file installation or publishing in this slice. CI creates ephemeral keys and synthetic assets, and does not sign a release or create any external resource.

## Local showcase

The installed Workshop page lists three application-bundled demonstration cards. Search, category and version filters run entirely in process and no card has an asset URL or install action. These demo cards are not the public catalog and are intentionally separate from the signed metadata trust boundary.

## Local archive validator
The core can verify an already-open, bounded ZIP stream against an independently supplied trusted key. It checks a small single-volume ZIP directory before the general reader, then admits exactly the signed manifest, binary signature and named assets. Resource bytes are streamed for size and SHA-256, with no files written. Unknown extra entries, duplicate Windows names, link/reparse metadata and unsupported ZIP features are rejected. This is format and provenance validation; it does not parse PNG, WebP or JSON resources. No picker, installed command, production trust key, upload, download, extraction to disk or external service is wired to it.
