# Workshop offline trust boundary

A future catalog entry can enter preview only after RSA-PSS/SHA-256 verification against a trusted public key supplied independently of the package. Verify exact UTF-8 bytes, app version, a small allowlist of asset paths and per-file SHA-256/size. Reject duplicate JSON fields and names, oversize manifests/assets, incompatible app versions and unknown metadata. Accepting metadata does not make artwork or JSON safe to parse with a renderer; content syntax validation is separate.

No production key, service, network clients, archive extraction, file installation or publishing in this slice. CI creates ephemeral keys and synthetic assets, and does not sign a release or create any external resource.

## Local showcase

The installed Workshop page lists three application-bundled demonstration cards. Search, category and version filters run entirely in process and no card has an asset URL or install action. These demo cards are not the public catalog and are intentionally separate from the signed metadata trust boundary.
