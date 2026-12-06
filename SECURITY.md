# NEXORA security and recovery

Run in the current user's context. No services, drivers, elevation, Defender changes, system file replacement, credential capture, Explorer injection or third-party scripts in Foundation. Autostart is opt-in and limited to NEXORA's own per-user registration; uninstall must remove it. No telemetry or account requirement and no automatic uploads. Logs omit unnecessary paths, credentials and personal information.

## State and recovery
Before future system setting changes, record original state, intended value, verification and rollback status. Restore only values still owned by NEXORA; preserve later manual changes. Make restore idempotent and report partial recovery explicitly. Write local state atomically using a temporary file in the same directory; validate schema/ranges, keep a backup and fall back safely after corruption. Safe start must open without applying pending effects. Independent host failure quarantines the affected module. Test crash, Explorer restart, display disconnect, install/upgrade/uninstall and reboot in disposable Windows environments before enabling system changes.

## Future untrusted content
Treat packs and media as data. Bound compressed/expanded bytes, file count, entry paths, dimensions and parser resources; reject traversal paths and links/reparse points, stage before promotion. No executable imports. For HTML, use a separate restricted host and validate containment; WebView2 alone is not the security boundary. Deny navigation outside assigned local origin, network, permissions, downloads, popups and native messaging/host objects by default. Gate until adverse tests pass. [WebView2 guidance](https://learn.microsoft.com/en-us/microsoft-edge/webview2/concepts/security)

## Delivery
Minimize Windows CI permissions, pin dependencies/actions, keep secrets out of PRs and builds. Check licenses and source provenance; require signed manifests/artifacts and size/hash checks before adding automatic updates. Release from an exact tested commit. No public artifacts, paid signing or infrastructure without owner approval. Report suspected security issues privately to the project owner; never post credentials or sensitive crash dumps in issues.
