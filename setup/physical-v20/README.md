# NEXORA V20: private desktop test candidate

Not an installer, publisher-signed release, or completed physical QA. The frozen V19 baseline is a separate Library file. Do not copy previous binaries, profiles or results into this run.

## 1. Verify and stage

Check the outer ZIP with ordinary x64 Windows PowerShell before opening it:

```powershell
Get-FileHash -LiteralPath .\NEXORA_Physical_QA_V20_Complete_Bundle.zip -Algorithm SHA256
```

Compare with the independent SHA-256 delivered alongside the archive. Extract only that approved complete bundle to a new directory. Use the exact values from its `BUILD_IDENTITY.json`:

```powershell
$pin=Get-Content -LiteralPath .\BUILD_IDENTITY.json -Raw | ConvertFrom-Json
$params=@{
  ProgramsZip=(Join-Path $PWD 'NEXORA_V20_Programs.zip')
  ExpectedZipSha256=$pin.programsZipSha256
  ExpectedZipBytes=$pin.programsZipBytes
  ExpectedManifestSha256=$pin.programsManifestSha256
  ExpectedCommit=$pin.sourceCommit
  ExpectedTree=$pin.sourceTree
}
.\Start-NexoraV20DesktopQA.ps1 @params
# Only with permission to stage the disposable fixture on fixed NTFS:
$stageReceipt=.\Start-NexoraV20DesktopQA.ps1 @params -Mode Stage -ConfirmStage | ConvertFrom-Json
$stage=$stageReceipt.localStage
$app=Join-Path $stage 'app-local\Nexora.exe'
```

Verification and staging never execute a binary. Use `-ConfirmOwnSurfaceCapture` with Stage only if capture of the application's own synthetic surfaces was separately approved. The legacy stage name is intentional; the exact source, tree, Programs hash, run ID and edition distinguish V20. Do not export the localStage path. Do not run these commands under Administrator or bypass execution policy.

## 2. Read-only diagnosis, then separately consented Explorer preparation

Use one verified secondary monitor. Record the expected display and original desktop state without collecting private screen content. Check each test app's actual exit code. For a GUI app launched from a script use `Start-Process -PassThru -Wait`; immediate prompt return is not a result.

1. `--qa-v20-wallpaper-layer` produces `profile/v20-wallpaper-layer-readonly.json` in the exact isolated stage. This only inspects the shell. Exit 0 means the receipt was written, not necessarily that a suitable layer exists.
2. `--qa-v19-prepare-wallpaper-secondary` verifies and selects the bundled silent 8 s, 1280×720, 30 FPS synthetic video and widget configuration in the profile. It is not the Explorer step and does not prove a rendered frame.
3. **Only when no pre-existing safe layer is available and the owner separately approves the single supported request** use `--qa-v20-prepare-wallpaper-layer --confirm-explorer-layer-secondary`. Read `profile/v20-wallpaper-layer-prepare.json`. This is not a blanket permission to retry; record before/after, request outcome and exact block if any. Do not restart Explorer, change DPI, suspend the machine or place an overlay above icons. An unresolved topology remains BLOCKED.

Run sequentially and use a fresh stage for a later independent run. Do not invent a successful receipt when the stock shell cannot support the scenario.

## 3. Integrated desktop phases

1. Launch the staged Studio using `--desktop-studio-v19-qa` after the relevant physical consent. Verify exactly one Host, one Desktop Worker and one Studio. Start the fixed video and five widgets on the verified secondary display.
2. Visually confirm the **actual desktop** displays the moving synthetic pattern below desktop icons. Record technical layer evidence, frame counter growth and at least two completed loops in this same phase. Decoding and desktop attachment are separate facts; native surfaces or D3D11 alone do not prove physical visibility or hardware decoding. Prefer capture of the application's own surfaces; do not capture the rest of the desktop.
3. Close Studio completely. Verify the same exact Host and Worker generations remain, there is no Studio generation, and both five visible widgets and **visibly moving** video continue. Test hold and release: expected resources pause/release, no wallpaper appears above icons, and the same workload resumes. Then reopen Studio using the real Native Tray menu; a direct command to run Studio does not qualify.
4. Only after a successful short integrated phase and consent for the optional time budget, run the recorder `Measure-NexoraV20Desktop.ps1`. Observe video and widgets together while Studio is closed, perform the planned hold/release/reopen cycles, and keep the raw output. The recorder samples only verified own processes; a completed record is not a visual or hardware-decode PASS. Incomplete samples or premature exit are not a successful soak. Do not run other heavy tests in parallel.
5. Exit via the Native Tray. Confirm absence of the same originally observed test processes and restoration of the pre-test desktop. Preserve actual pause/release/decoder/cleanup markers. Report UNAVAILABLE for missing counters. Never run real cleanup, run games, change global settings, or access personal files by using this bundle.

`Get-NexoraV19DesktopSnapshot.ps1` is the established record-only snapshot helper, shipped unchanged and source-bound; its v19 schema and phase labels are not V19 binaries, and phase labels are not proof of actions. Preserve `STATUS=NOT_RUN` or `BLOCKED` when a phase lacks evidence. Do not treat individual video and widget passes as a combined phase.

For independent post-run analysis (optional Python, not required on the physical test PC), validate the original recorder JSONL using `verify-desktop-resources-v20.py` with `--source`, `--tree`, `--run`, `--seconds` and `--step` from the external pins, staging receipt and agreed test. A truncated, wrong-run or understated-duration capture is not accepted. The JSONL records observed process counters only; record separately the GPU source and the functional visual checkpoints.
