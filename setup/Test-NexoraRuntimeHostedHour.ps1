[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ExactBuild,
    [Parameter(Mandatory)][string]$Output,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$ExpectedHead
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows') { throw 'This entry point is restricted to hosted Windows QA.' }

# The artifact was built by the preceding job in this run. Revalidate exact source
# and every transferable binary before any installed build is started.
$provenancePath = Join-Path $ExactBuild 'BUILD_PROVENANCE.json'
$p = Get-Content -LiteralPath $provenancePath -Raw | ConvertFrom-Json
$tested = (& git rev-parse HEAD).Trim()
if ($LASTEXITCODE) { throw 'Cannot read tested checkout SHA.' }
$tree = (& git rev-parse 'HEAD^{tree}').Trim()
if ($LASTEXITCODE -or $tree -cnotmatch '^[a-f0-9]{40}$' -or
    $p.schemaVersion -ne 1 -or $p.source.sourceCommit -cne $ExpectedHead -or
    $p.source.testedCommit -cne $tested -or $p.source.sourceTree -cne $tree -or
    $p.source.testedTree -cne $tree -or $p.source.environment -cne 'github-hosted-windows' -or
    $p.source.treesEquivalent -ne $true -or $p.source.sourceTreeVerifiedByCheckout -ne $true -or
    $p.physicalAcceptance -ne $false) { throw 'Hosted runtime input source identity does not match.' }

$bin = Join-Path $ExactBuild 'native-pilot-binaries'
$index = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($line in $p.files) {
    if ($line.path -cnotmatch '^(?:[\w.-]+/)*[\w.-]+$' -or $line.path -match '(?:^|/)\.{1,2}(?:/|$)' -or
        $line.sha256 -cnotmatch '^[a-f0-9]{64}$' -or $line.bytes -lt 0 -or !$index.TryAdd($line.path,$line.sha256)) {
        throw 'Invalid or duplicate build provenance entry.'
    }
    $item = Get-Item -LiteralPath (Join-Path $bin $line.path)
    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        $item.Length -ne $line.bytes -or (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant() -cne $line.sha256) {
        throw 'Hosted runtime build file differs from provenance.'
    }
}
foreach ($item in Get-ChildItem -LiteralPath $bin -Force -Recurse) {
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or (!$item.PSIsContainer -and
        !$index.ContainsKey([IO.Path]::GetRelativePath($bin,$item.FullName).Replace('\','/')))) {
        throw 'Hosted runtime artifact contains an unexpected entry.'
    }
}

$report = Join-Path $Output 'runtime-hour.ndjson'
$studio = 'managed-wpf-probe/Nexora.dll'
$hostExe = 'managed-wpf-probe/native-runtime/nexora-host.exe'
Copy-Item -LiteralPath $provenancePath -Destination (Join-Path $Output 'BUILD_PROVENANCE.json')
[ordered]@{
    schema = 'nexora.hosted-runtime-build-receipt.v15'; sourceCommit = $ExpectedHead
    testedCommit = $tested; tree = $tree; runId = $env:GITHUB_RUN_ID; runAttempt = $env:GITHUB_RUN_ATTEMPT
    provenanceSha256 = (Get-FileHash -LiteralPath $provenancePath -Algorithm SHA256).Hash.ToLowerInvariant()
    studioSha256 = $index[$studio]; hostSha256 = $index[$hostExe]; physicalAcceptance = $false
    windowsBuild = [Environment]::OSVersion.Version.Build; powershell = $PSVersionTable.PSVersion.ToString()
    dotnetSdk = (& dotnet --version | Out-String).Trim(); dotnetRuntimes = @(& dotnet --list-runtimes)
} | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $Output 'runtime-hour-build-receipt.json') -Encoding utf8
& (Join-Path $PSScriptRoot 'native-pilot-bench/Test-NexoraRuntimeV14Soak.ps1') `
    -DotNet (Get-Command dotnet).Source -Application (Join-Path $bin $studio) `
    -ExpectedStudioSha256 $index[$studio] -ExpectedHostSha256 $index[$hostExe] `
    -SourceCommit $ExpectedHead -SourceTree $tree -Output $report -ConfirmedLongRun
$verdict = & (Join-Path $PSScriptRoot 'native-pilot-bench/Read-NexoraRuntimeV14Transcript.ps1') `
    -InputPath $report -ExpectedSourceCommit $ExpectedHead -ExpectedSourceTree $tree
$verdict | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $Output 'runtime-hour-verdict.json') -Encoding utf8
if ($verdict.status -cne 'PASS' -or $verdict.hour_completed -ne $true) {
    throw 'The verified Runtime hour did not complete.'
}
