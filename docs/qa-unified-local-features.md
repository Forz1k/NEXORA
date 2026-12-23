# Unified candidate: local features QA

This private validation draft extends #21 without changing the product scope or replacing the pinned #12. Windows 11 acceptance is deferred. This checks only a newly seeded synthetic profile, not any existing installation or real user settings.

- Verify profile-file import/export without opening the OS file dialog, including no overwrite.
- Check that preview leaves the seeded settings untouched, apply is saved, undo restores the seeded values, and undo does not overwrite a newer on-disk value.
- Check built-in offline Workshop samples, category/search and compatibility filters with no package installation.
- Hosted CI and actual Windows 10 client results are separate. The native route is nonactivating and requires a separate secondary display, a fresh local temporary directory and unchanged foreground. No Explorer, system settings, actual RGB, or audio manipulation.
