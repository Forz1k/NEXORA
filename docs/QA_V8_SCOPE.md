# NEXORA V8 acceptance boundaries

V8 is a draft PR candidate, not release approval. V7's 60-client video observations belong to V7; they are not a physical V8 qualification.

## System Care

- The Windows Recycle Bin operation is separate from previewed file rules. It requires a selected fixed local drive, matching volume identity, a matching current count/enumerable byte total, and two user decisions (NEXORA and the native Shell dialog). It does not silently select a drive or empty all bins.
- Count and byte comparisons are conservative drift detection, not a file-level snapshot. The Shell acts on the entire current bin of the selected volume. A changed or partially emptied bin is not displayed as success. Size is logical; disk free-space changes are not inferred.
- `SHQUERYRBINFO` on x64 uses offsets 0/8/16 and size 24 according to the Windows SDK header. A physical x64 adapter test must use a disposable volume or disposable Windows user/VM, not the owner's Recycle Bin.
- An isolated NEXORA profile is **not** an isolated Windows user or browser profile. Real-cache QA uses a disposable user/VM plus test browser profile, no account sync, no outside data, and no disabled browser sandbox. Keep Windows cleanup broad actions separate from previewed file rules.
- Official sources: [Windows SDK shellapi.h](https://github.com/microsoft/win32metadata/blob/main/generation/WinSDK/RecompiledIdlHeaders/um/shellapi.h), [SHQueryRecycleBin](https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shqueryrecyclebinw), [SHEmptyRecycleBin](https://learn.microsoft.com/windows/win32/api/shellapi/nf-shellapi-shemptyrecyclebinw), [Storage Sense](https://learn.microsoft.com/windows/configuration/storage/storage-sense).

## Gaming

- Automatic detection uses a read-only process generation and conservative confirmation; temporary priority changes are not expanded. A bounded unknown streak can release only a session already started by NEXORA, not declare that a game exited.
- No changes to Defender, Firewall, drivers, services, workstation permissions or permanent power settings. The existing single-process opt-in lease is not an atomic priority transaction and is not promoted to multi-process recovery.
- No claims of game FPS/ping improvement until controlled physical comparisons.

## Physical acceptance not part of Linux Foundation

Run the exact Windows installer first, then test on 19045 and a Windows 11 candidate. Validate the selected disposable volume with known files and a second preserved volume, including cancel and partial results. After UI/shell tests, check 100% and 125% DPI. For PresentMon, first validate an ordinary foreground graphics process with standard interactive UAC, then run repeatable game pairs. No one should disable browser sandbox or grant permanent elevated access to the runner.
