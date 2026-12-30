[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# No privilege escalation, installer, desktop, personal notification access or
# artifact upload. This executes the approved safe-mode WPF entry point only.
if (!$IsWindows -or ![Environment]::Is64BitProcess -or
    $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
    $env:GITHUB_EVENT_NAME -cne 'push' -or $env:GITHUB_REF -cne 'refs/heads/feature/standby-v2-combined-qa') {
    throw 'Exact combined hosted direct push required.'
}
$event=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
if ($event.repository.full_name -cne $env:GITHUB_REPOSITORY -or $event.ref -cne $env:GITHUB_REF -or
    $event.after -cne $env:GITHUB_SHA -or $event.deleted -ne $false) { throw 'Unexpected event.' }
$repo=Split-Path -Parent $PSScriptRoot
$identity=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $repo
if ($identity.sourceCommit -cne $env:GITHUB_SHA -or $identity.testedCommit -cne $env:GITHUB_SHA -or
    $identity.sourceRelationship -cne 'direct-checkout' -or !$identity.treesEquivalent -or !$identity.sourceTreeVerifiedByCheckout) {
    throw 'Exact clean checkout required.'
}
Set-Location $repo
git merge-base --is-ancestor 6bd64ae4e51654e75d457cba3ec9354996d961f1 HEAD
if ($LASTEXITCODE -ne 0) { throw 'Unexpected original P2A ancestry.' }
$parentTree=(git rev-parse '6bd64ae4e51654e75d457cba3ec9354996d961f1^{tree}').Trim()
if ($LASTEXITCODE -ne 0 -or $parentTree -cne 'bbb9f4231e9983839dd58aeb95a9b5a2cf5757a2') { throw 'Unexpected original P2A tree.' }
$surface=(git rev-parse 'HEAD:src/Nexora.App/StandbySurface.cs').Trim()
if ($LASTEXITCODE -ne 0 -or $surface -cne 'a5a8c8b850825c84d115389fe17bd21104e48aac') { throw 'V1.1 surface blob drift.' }
$qa=(git rev-parse 'HEAD:src/Nexora.App/StandbyPreviewQa.cs').Trim()
if ($LASTEXITCODE -ne 0 -or $qa -cne '4eac3f60655340c3e4de2d960fe22668346dbce8') { throw 'V1.1 preview QA blob drift.' }
function Digest([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }
$local=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
function AssertVirgin {
    if ((Test-Path -LiteralPath (Join-Path $local 'NEXORA')) -or
        (Test-Path -LiteralPath (Join-Path $local 'Programs/NEXORA')) -or
        @(Get-Process -Name Nexora,nexora-host,Nexora.Connect -ErrorAction SilentlyContinue).Count) { throw 'Not an unused hosted profile.' }
}
AssertVirgin
$dir=Join-Path ([IO.Path]::GetTempPath()) ('NEXORA-smoke-standby-combined-'+[guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $dir) { throw 'Fresh synthetic profile required.' }
$app=(Resolve-Path 'src/Nexora.App/bin/Release/net10.0-windows/Nexora.exe').Path
$assembly=(Resolve-Path 'src/Nexora.App/bin/Release/net10.0-windows/Nexora.dll').Path
$core=(Resolve-Path 'src/Nexora.App/bin/Release/net10.0-windows/Nexora.Core.dll').Path
$apphash=Digest $app;$assemblyhash=Digest $assembly;$corehash=Digest $core
$proc=Start-Process -FilePath $app -ArgumentList @('--smoke-test','--data-dir',('"'+$dir+'"')) -PassThru
try {
    if (!$proc.WaitForExit(120000)) { throw 'Owned synthetic Studio smoke timed out.' }
    if ($proc.ExitCode -ne 0) { throw "Owned Studio smoke exited $($proc.ExitCode)." }
    if ((Digest $app) -cne $apphash -or (Digest $assembly) -cne $assemblyhash -or (Digest $core) -cne $corehash) { throw 'Candidate binary drift.' }
    $again=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $repo
    if ($again.sourceCommit -cne $identity.sourceCommit -or $again.sourceTree -cne $identity.sourceTree -or
        $again.testedCommit -cne $env:GITHUB_SHA -or !$again.sourceTreeVerifiedByCheckout -or !$again.treesEquivalent) { throw 'Candidate source drift.' }
    if (!(Select-String -Quiet -LiteralPath (Join-Path $dir 'nexora.log') -Pattern ' smoke_passed$')) { throw 'No terminal Studio smoke receipt.' }
    if (Test-Path -LiteralPath (Join-Path $dir 'standby-layout-v1.json')) { throw 'Read-only preview persisted configuration.' }
    if ((Get-Item -LiteralPath $dir).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Synthetic profile root is a reparse point.' }
    $expected=@(foreach($preset in @('liquid-aurora','oled-night','minimal','sakura')) {
        "smoke-standby-$preset.png";"smoke-standby-$preset-expanded.png"
    })
    $files=@(Get-ChildItem -LiteralPath $dir -File -Filter 'smoke-standby-*.png')
    if ($files.Count -ne 8 -or @(Compare-Object -ReferenceObject ($expected|Sort-Object) -DifferenceObject ($files.Name|Sort-Object) -CaseSensitive).Count -ne 0) {
        throw 'Expected exactly eight named independent WPF preview renders.'
    }
    Add-Type -AssemblyName System.Drawing
    $digests=@()
    foreach ($preset in @('liquid-aurora','oled-night','minimal','sakura')) {
        foreach ($state in @('collapsed','expanded')) {
            $suffix=if($state -ceq 'expanded'){'-expanded'}else{''}
            $file=Get-Item -LiteralPath (Join-Path $dir ("smoke-standby-$preset$suffix.png"))
            if ($file.Length -lt 1024 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Preview missing or unsafe.' }
            $bmp=[System.Drawing.Bitmap]::new($file.FullName)
            try {
                if ($bmp.Width -ne 1440 -or $bmp.Height -ne 810 -or $bmp.RawFormat.Guid -ne [System.Drawing.Imaging.ImageFormat]::Png.Guid) { throw 'Unexpected PNG format.' }
                [void]$bmp.GetPixel(720,405)
            } finally { $bmp.Dispose() }
            $digest=Digest $file.FullName
            if ($digest -cnotmatch '^[a-f0-9]{64}$') { throw 'Invalid PNG digest.' }
            $digests+=$digest
            Write-Host "STANDBY_COMBINED_PREVIEW preset=$preset state=$state file=$($file.Name) width=1440 height=810 bytes=$($file.Length) sha256=$digest"
        }
    }
    if (@($digests | Sort-Object -Unique).Count -ne 8) { throw 'Duplicate preview images.' }
    AssertVirgin
    Write-Host "STANDBY_COMBINED_WPF_SYNTHETIC_PREVIEW=PASS commit=$($identity.sourceCommit) tree=$($identity.sourceTree) pid=$($proc.Id) exit=0 tests=tab,expand,collapse,keyboard-move,safe-mode-denial,stack-bounds,renders=8 app=$apphash studio=$assemblyhash core=$corehash"
    Write-Host 'STANDBY_COMBINED_LIVE_CLOSED_STUDIO=NOT_RUN STANDBY_COMBINED_PHYSICAL=NOT_RUN STANDBY_INSTALLER=NOT_RUN STANDBY_NOTIFICATION_LISTENER=NOT_RUN'
} finally {
    # Only the Process object created above can be force-stopped, after timeout.
    if (!$proc.HasExited) { $proc.Kill(); [void]$proc.WaitForExit(5000) }
    $proc.Dispose()
}
# Output stays ephemeral in the hosted runner; no artifact upload and no
# claim of independent artistic or physical acceptance from hashes alone.
