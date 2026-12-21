# NEXORA V19 desktop QA candidate

This is a private test candidate, not an installer or a release. The V18 ZIP is an immutable reference.
Windows PowerShell x64, ordinary user rights, and the normal execution policy are sufficient for preflight.
Compare the original outer archive SHA-256 with the independent delivery pin before opening the ZIP.
Open `BUILD_IDENTITY.json` only from that verified outer archive, then use its exact values below:

```powershell
$pin=Get-Content -LiteralPath .\BUILD_IDENTITY.json -Raw | ConvertFrom-Json
$params=@{
  ProgramsZip=(Join-Path $PWD 'NEXORA_V19_Programs.zip')
  ExpectedZipSha256=$pin.programsZipSha256
  ExpectedZipBytes=$pin.programsZipBytes
  ExpectedManifestSha256=$pin.programsManifestSha256
  ExpectedCommit=$pin.sourceCommit
  ExpectedTree=$pin.sourceTree
}
.\Start-NexoraV19DesktopQA.ps1 @params
# Only after approval to create a fresh isolated fixture on fixed NTFS:
.\Start-NexoraV19DesktopQA.ps1 @params -Mode Stage -ConfirmStage
```

Staging does not start any binary. It copies only the fixed silent MP4 to the new profile. The preparation command binds the sole non-primary display and seeds its synthetic widget layout. Add `-ConfirmOwnSurfaceCapture` to Stage only for explicitly approved capture of the test-owned render surfaces. It prints a local stage path; do not export that path. The app-local
runtime requires no global .NET installation and no environment override. Do not copy additional files
into `app-local`. Invoke `app-local\Nexora.exe --desktop-studio-v19-qa` only after appropriate consent
and exact-stage verification. First invoke `app-local\Nexora.exe --qa-v19-prepare-wallpaper-secondary` to verify and import the test video into that isolated profile without touching the desktop. Do not launch the historical V18 package during a V19 run.

Use only the synthetic fixtures and a verified secondary display. Preserve the current wallpaper and
widget setup. Use the actual Native Tray menu; do not substitute a direct apphost call and do not claim a
menu scenario if it was not followed. Confirm Studio's original PID has exited while the same Host
generation remains; the separate managed desktop renderer may remain. Use `Get-NexoraV19DesktopSnapshot.ps1 -Stage <local stage> -Phase <phase>` to record only those process identities and counters. The phase label is not proof of a UI action or a window being visible. Verify five visible widgets and
looping silent video, then check hold/recovery using only the own workload agreed with the owner.
Finish through the menu and verify absence of the exact test processes and restoration of the prior
desktop state. Capture only the test-owned render surfaces, never the full screen. Do not restart
Explorer, change DPI or sleep, or start games as part of this scenario. Conditions not directly observed
remain NOT_RUN/BLOCKED even when preflight passes.
