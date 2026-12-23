function Write-NexoraQaSuiteResult {
    param([string]$Path, [object]$Value)
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Value | ConvertTo-Json -Depth 10))
    $stream = [IO.File]::Open($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { $stream.Write($bytes,0,$bytes.Length) } finally { $stream.Dispose() }
}

function Invoke-NexoraQaSuite {
    [CmdletBinding()]
    param(
        [ValidateSet('native-scanner','native-host','ipc-negative','native-runtime','native-telemetry','native-runtime-series','native-gpu','native-named-ipc','native-wpf-lifecycle','native-runtime-v14-smoke','native-runtime-soak','all-safe')][string]$Scenario,
        [Parameter(Mandatory)][string]$PackageDirectory,
        [Parameter(Mandatory)][Collections.Generic.HashSet[string]]$Files,
        [bool]$NativeValidatorReady,
        [switch]$ConfirmRuntimeSoak
    )
    $p = $PackageDirectory
    $source = (Get-Content -LiteralPath (Join-Path $p 'BUILD_SOURCE.txt') -Raw).Trim()
    $tree = (Get-Content -LiteralPath (Join-Path $p 'BUILD_TREE.txt') -Raw).Trim()
    $packageHash = Get-NexoraQaSha256 -LiteralPath (Join-Path $p 'SHA256SUMS.txt')
    if ($source -cnotmatch '^[a-f0-9]{40}$' -or $tree -cnotmatch '^[a-f0-9]{40}$') { throw 'Invalid build source identity.' }
    # Retain the report filename/schema for V5 tooling; package edition is a separate verified field.
    $edition = 5
    if ($Files.Contains('RUNNER_EDITION.txt')) {
        $declaredEdition = (Get-Content -LiteralPath (Join-Path $p 'RUNNER_EDITION.txt') -Raw).Trim()
        if ($declaredEdition -cnotin @('6','7','8')) { throw 'Unknown verified package edition.' }
        $edition = [int]$declaredEdition
    }
    $dotnet = Join-Path $p 'dotnet.exe'
    $runner = Join-Path $p 'Nexora.VideoQa.V3.dll'
    $dir = Join-Path (Split-Path -LiteralPath $p) ('NEXORA-QA-V5-' + [Guid]::NewGuid().ToString('N'))
    if ([IO.Directory]::Exists($dir) -or [IO.File]::Exists($dir)) { throw 'QA results directory already exists.' }
    $null = [IO.Directory]::CreateDirectory($dir)
    $registered = @('fixtures','native-pilot','native-scanner','native-host','ipc-negative')
    if ($edition -ge 6) { $registered += 'native-runtime' }
    if ($edition -ge 7) { $registered += @('native-telemetry','native-runtime-series','native-gpu','native-named-ipc','native-wpf-lifecycle') }
    if ($edition -eq 8) { $registered += 'native-runtime-v14-smoke' }
    $run = if ($Scenario -eq 'all-safe') { $registered } else { @($Scenario) }
    $stopOn = @('FAIL','TIMEOUT','OUTPUT_LIMIT')
    $results = [Collections.Generic.List[object]]::new()
    $reportPath = Join-Path $dir 'runner.v5.json'
    $started = [DateTimeOffset]::UtcNow
    foreach ($name in $run) {
        Write-Host "Running $name ..."
        $entry = [ordered]@{scenario=$name; status='FAIL'; reason=$null; evidence=$null}
        try {
            switch ($name) {
                'fixtures' {
                    # Selecting all-safe confirms only the existing isolated product library fixtures.
                    # Restrict the input to the legacy RUN token; do not prompt between tests.
                    $fixtureInput = [Text.Encoding]::ASCII.GetBytes("RUN" + [Environment]::NewLine)
                    $child = Invoke-NexoraQaChild -File $dotnet -Arguments @($runner,'fixtures') -BinaryInput $fixtureInput -TimeoutMilliseconds 180000
                    $entry.evidence = $child.stdout
                    if ($child.status -ne 'EXITED') { $entry.status = $child.status; break }
                    if ($child.exitCode -ne 0) { throw "Isolated fixtures failed (exit $($child.exitCode))." }
                    $entry.status = 'PASS'
                }
                'native-pilot' {
                    if (!$NativeValidatorReady) { $entry.status = 'NOT_RUN'; $entry.reason = 'Verified validator binaries missing.'; break }
                    $evidencePath = Join-Path $dir 'native-validator.v4.json'
                    $entry.evidence = 'native-validator.v4.json'
                    try {
                        $pilot = @{DotNet=$dotnet; Managed=(Join-Path $p 'Nexora.NativePilotBench.dll'); Rust=(Join-Path $p 'nexora-bench.exe')
                            Corpus=(Join-Path $p 'diagnostic-parity.tsv'); Commit=$source; ManifestSha=$packageHash; Output=$evidencePath}
                        & (Join-Path $p 'Run-Native-Pilot.ps1') @pilot
                    } catch { $entry.reason = $_.Exception.Message }
                    if ([IO.File]::Exists($evidencePath)) {
                        $result = Get-Content -LiteralPath $evidencePath -Raw | ConvertFrom-Json
                        if ($result.source_commit -cne $source -or $result.package_manifest_sha256 -cne $packageHash -or
                            $result.outcome -notin @('PASS','FAIL','TIMEOUT')) { throw 'Native result identity or status mismatch.' }
                        $entry.status = $result.outcome
                    } else { $entry.evidence = $null; throw 'Native validator produced no evidence.' }
                }
                'native-scanner' {
                    $needed = @('native-smoke/Nexora.dll','native-smoke/Nexora.Core.dll','native-smoke/Nexora.deps.json',
                        'native-smoke/Nexora.runtimeconfig.json','native-smoke/native-pilot/nexora_native_ffi.dll','NATIVE_SMOKE_PROOF.json')
                    if (@($needed | Where-Object { !$Files.Contains($_) }).Count) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Verified Windows WPF/Rust scanner QA binaries missing.'; break
                    }
                    $child = Invoke-NexoraQaChild -File $dotnet -Arguments @((Join-Path $p 'native-smoke/Nexora.dll'),'--qa-native-v11-portable') -TimeoutMilliseconds 45000
                    $entry.evidence = $child.stdout
                    if ($child.status -ne 'EXITED') { $entry.status = $child.status; break }
                    if ($child.exitCode -eq 2) { $entry.status = 'NOT_RUN'; $entry.reason = 'Windows/NTFS fixture prerequisites not met. ' + $child.stderr; break }
                    if ($child.exitCode -ne 0 -or $child.stdout -notmatch 'NEXORA streaming scanner proof: recursive small batches, managed cancellation, and repeat after close\.') {
                        throw "Portable NTFS scanner proof missing or failed (exit $($child.exitCode)): $($child.stderr)"
                    }
                    if ($edition -ge 7 -and $child.stdout -cnotmatch 'NEXORA Care V13 Unicode and parity contract proof') {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Read-only scanner V11 smoke ran, but the V13 parity proof was not emitted.'; break
                    }
                    if ($edition -eq 8 -and $child.stdout -cnotmatch 'NEXORA Care V14 normalized preview plan proof') {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Previous scanner fixture ran, but the V14 normalized plan proof was not emitted.'; break
                    }
                    $entry.status = 'PASS'
                }
                'native-runtime' {
                    if ($edition -lt 6 -or !$Files.Contains('Test-NexoraRuntimeV12.ps1') -or !$Files.Contains('nexora-host.exe') -or
                        !$Files.Contains('NATIVE_SMOKE_PROOF.json') -or !(Get-Command Invoke-NexoraRuntimeV12 -CommandType Function -ErrorAction SilentlyContinue)) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Verified portable Native Runtime V12 probe missing.'; break
                    }
                    $entry.evidence = Invoke-NexoraRuntimeV12 -File (Join-Path $p 'nexora-host.exe')
                    $entry.status = 'PASS'
                }
                { $_ -in @('native-telemetry','native-runtime-series','native-gpu') } {
                    if ($edition -lt 7 -or !$Files.Contains('Test-NexoraV7Fixtures.ps1')) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Verified V7 fixture helper missing.'; break
                    }
                    if ($name -eq 'native-telemetry') {
                        if (!$Files.Contains('snapshot_series.exe')) {
                            $entry.status = 'NOT_RUN'; $entry.reason = 'Verified telemetry sampler missing.'; break
                        }
                        $fixture = Invoke-NexoraV7TelemetrySmoke -File (Join-Path $p 'snapshot_series.exe') -Source $source -ResultDirectory $dir
                    } elseif ($name -eq 'native-gpu') {
                        if (!$Files.Contains('gpu_snapshot.exe')) {
                            $entry.status = 'NOT_RUN'; $entry.reason = 'Verified GPU adapter probe missing.'; break
                        }
                        $fixture = Invoke-NexoraV7GpuSmoke -File (Join-Path $p 'gpu_snapshot.exe') -Source $source -ResultDirectory $dir
                    } else {
                        if (!$Files.Contains('Test-NexoraRuntimeV12Series.ps1') -or !$Files.Contains('nexora-host.exe') -or
                            !$Files.Contains('NATIVE_SMOKE_PROOF.json')) {
                            $entry.status = 'NOT_RUN'; $entry.reason = 'Verified owned-runtime series binaries missing.'; break
                        }
                        $receipt = Get-Content -LiteralPath (Join-Path $p 'NATIVE_SMOKE_PROOF.json') -Raw | ConvertFrom-Json
                        $hostFile = Join-Path $p 'nexora-host.exe'
                        if ($receipt.compiledCommit -cne $source -or $receipt.hostSha256 -cnotmatch '^[a-f0-9]{64}$' -or
                            (Get-NexoraQaSha256 -LiteralPath $hostFile) -cne $receipt.hostSha256) { throw 'Owned Runtime build proof mismatch.' }
                        $fixture = Invoke-NexoraV7OwnedSeries -Script (Join-Path $p 'Test-NexoraRuntimeV12Series.ps1') -File $hostFile -Source $source -HostSha $receipt.hostSha256 -ResultDirectory $dir
                    }
                    $entry.status = $fixture.status; $entry.reason = $fixture.reason; $entry.evidence = $fixture.evidence
                }
                { $_ -in @('native-runtime-v14-smoke','native-runtime-soak') } {
                    $needed = @('native-smoke/Nexora.dll','native-smoke/Nexora.Core.dll','native-smoke/Nexora.deps.json',
                        'native-smoke/Nexora.runtimeconfig.json','native-smoke/native-runtime/nexora-host.exe',
                        'Test-NexoraRuntimeV14Soak.ps1','Read-NexoraRuntimeV14Transcript.ps1','NATIVE_SMOKE_PROOF.json')
                    if ($edition -ne 8 -or @($needed | Where-Object { !$Files.Contains($_) }).Count) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Verified V14 headless Runtime fixture not packaged.'; break
                    }
                    $short = $name -ceq 'native-runtime-v14-smoke'
                    if (!$short -and !$ConfirmRuntimeSoak) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Over-hour run requires explicit -ConfirmRuntimeSoak.'; break
                    }
                    $receipt = Get-Content -LiteralPath (Join-Path $p 'NATIVE_SMOKE_PROOF.json') -Raw | ConvertFrom-Json
                    if ($receipt.namedRuntimeHeadlessV14 -isnot [bool] -or !$receipt.namedRuntimeHeadlessV14) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Exact hosted V14 headless contract proof missing.'; break
                    }
                    if ($receipt.compiledCommit -cne $source) { throw 'V14 headless fixture source mismatch.' }
                    $resultName = if ($short) { 'native-runtime-v14-short.jsonl' } else { 'native-runtime-v14-soak.jsonl' }
                    $evidencePath = Join-Path $dir $resultName
                    $entry.evidence = $resultName
                    $soakArgs = @{
                        DotNet=$dotnet; Application=(Join-Path $p 'native-smoke/Nexora.dll')
                        ExpectedStudioSha256=$receipt.studioSha256; ExpectedHostSha256=$receipt.hostSha256
                        SourceCommit=$source; SourceTree=$tree; PackageManifestSha256=$packageHash; Output=$evidencePath
                        ContractSmoke=$short; ConfirmedLongRun=(!$short -and $ConfirmRuntimeSoak)
                    }
                    Write-Host "Live evidence: $evidencePath"
                    & (Join-Path $p 'Test-NexoraRuntimeV14Soak.ps1') @soakArgs
                    $head = Get-Content -LiteralPath $evidencePath -TotalCount 1 | ConvertFrom-Json
                    $tail = Get-Content -LiteralPath $evidencePath -Tail 1 | ConvertFrom-Json
                    if ($head.schema -cne 'nexora.runtime-v14-headless-soak.v1' -or $head.source_commit -cne $source -or
                        $head.source_tree -cne $tree -or $head.package_manifest_sha256 -cne $packageHash -or
                        $tail.event -cne 'outcome' -or $tail.status -cne 'PASS' -or $tail.contract_smoke -ne $short -or
                        $tail.hour_completed -eq $short -or !$tail.owned_host_stopped) {
                        throw 'V14 headless fixture outcome/provenance mismatch.'
                    }
                    $recheck = @{InputPath=$evidencePath; ExpectedSourceCommit=$source; ExpectedSourceTree=$tree
                        ExpectedManifestSha256=$packageHash; ExpectShortContract=$short}
                    $independent = & (Join-Path $p 'Read-NexoraRuntimeV14Transcript.ps1') @recheck
                    if ($independent.status -cne 'PASS') { throw 'Independent V14 headless transcript verification failed.' }
                    $entry.evidence = [ordered]@{raw=$resultName; independent_verification=$independent}
                    $entry.status = 'PASS'
                }
                'native-wpf-lifecycle' {
                    $needed = @('native-smoke/Nexora.dll','native-smoke/Nexora.Core.dll','native-smoke/Nexora.deps.json',
                        'native-smoke/Nexora.runtimeconfig.json','native-smoke/native-runtime/nexora-host.exe',
                        'Test-NexoraNamedRuntimeLifecycle.ps1','NATIVE_SMOKE_PROOF.json')
                    if ($edition -lt 7 -or @($needed | Where-Object { !$Files.Contains($_) }).Count) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Verified two-process WPF lifecycle fixture not packaged.'; break
                    }
                    $receipt = Get-Content -LiteralPath (Join-Path $p 'NATIVE_SMOKE_PROOF.json') -Raw | ConvertFrom-Json
                    if ($receipt.namedRuntimeLifecycleV13 -isnot [bool] -or !$receipt.namedRuntimeLifecycleV13) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Exact hosted two-process proof missing.'; break
                    }
                    if ($receipt.compiledCommit -cne $source) { throw 'Two-process WPF fixture source mismatch.' }
                    $evidencePath = Join-Path $dir 'native-wpf-lifecycle.json'
                    $entry.evidence = 'native-wpf-lifecycle.json'
                    $lifecycleArgs = @{
                        DotNet=$dotnet; Application=(Join-Path $p 'native-smoke/Nexora.dll')
                        ExpectedStudioSha256=$receipt.studioSha256; ExpectedHostSha256=$receipt.hostSha256
                        SourceCommit=$source; Output=$evidencePath
                    }
                    & (Join-Path $p 'Test-NexoraNamedRuntimeLifecycle.ps1') @lifecycleArgs
                    $evidence = Get-Content -LiteralPath $evidencePath -Raw | ConvertFrom-Json
                    if ($evidence.schema -cne 'nexora.named-wpf-lifecycle.v13' -or
                        $evidence.outcome -cne 'PASS' -or $evidence.source_commit -cne $source) {
                        throw 'Two-process lifecycle result did not match trusted source or outcome.'
                    }
                    $entry.status = 'PASS'
                }
                'native-named-ipc' {
                    $needed = @('native-smoke/Nexora.dll','native-smoke/Nexora.Core.dll','native-smoke/Nexora.deps.json',
                        'native-smoke/Nexora.runtimeconfig.json','native-smoke/native-runtime/nexora-host.exe','NATIVE_SMOKE_PROOF.json')
                    if ($edition -lt 7 -or @($needed | Where-Object { !$Files.Contains($_) }).Count) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Verified V7 named Runtime fixture missing.'; break
                    }
                    $receipt = Get-Content -LiteralPath (Join-Path $p 'NATIVE_SMOKE_PROOF.json') -Raw | ConvertFrom-Json
                    if ($receipt.namedRuntimeV13 -isnot [bool] -or !$receipt.namedRuntimeV13) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Exact hosted named Runtime fixture proof was not packaged.'; break
                    }
                    $studio = Join-Path $p 'native-smoke/Nexora.dll'
                    $runtime = Join-Path $p 'native-smoke/native-runtime/nexora-host.exe'
                    if ($receipt.compiledCommit -cne $source -or (Get-NexoraQaSha256 -LiteralPath $studio) -cne $receipt.studioSha256 -or
                        (Get-NexoraQaSha256 -LiteralPath $runtime) -cne $receipt.hostSha256) {
                        throw 'Named Runtime fixture Studio or Host proof mismatch.'
                    }
                    $child = Invoke-NexoraQaChild -File $dotnet -Arguments @($studio,'--qa-native-v13-runtime') -TimeoutMilliseconds 45000
                    $entry.evidence = $child.stdout
                    if ($child.status -ne 'EXITED') { $entry.status = $child.status; break }
                    if ($child.exitCode -eq 2) { $entry.status = 'NOT_RUN'; $entry.reason = [string]$child.stderr; break }
                    if ($child.exitCode -ne 0 -or $child.stdout -cnotmatch 'NEXORA named Runtime V13 proof: authenticated local reconnect to same Host and bounded shutdown\.') {
                        throw "Named Runtime fixture failed or omitted the proof (exit $($child.exitCode)): $($child.stderr)"
                    }
                    $entry.status = 'PASS'
                }
                { $_ -in @('native-host','ipc-negative') } {
                    if (!$Files.Contains('nexora-host.exe') -or !$Files.Contains('NATIVE_SMOKE_PROOF.json')) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Verified portable Host binary missing.'; break
                    }
                    $entry.evidence = Invoke-NexoraQaHost -File (Join-Path $p 'nexora-host.exe') -Negative:($name -eq 'ipc-negative')
                    $entry.status = 'PASS'
                }
            }
        } catch { $entry.status = 'FAIL'; $entry.reason = $_.Exception.Message }
        $results.Add($entry)
        Write-Host "$($entry.status): $name"
    }
    $outcome = if (@($results | Where-Object { $_.status -in $stopOn }).Count) { 'FAIL' }
               elseif (@($results | Where-Object { $_.status -ne 'PASS' }).Count) { 'INCOMPLETE' } else { 'PASS' }
    $excluded = @(
        @{scenario='large-dataset'; status='NOT_RUN'; reason='Requires a separate explicitly sized disposable test volume.'},
        @{scenario='runtime-idle'; status='NOT_RUN'; reason='Requires isolated matched production workloads, not the Host smoke.'},
        @{scenario='whole-system-game-vram'; status='NOT_RUN'; reason='An optional adapter reading is not whole-system or game GPU usage.'},
        @{scenario='native-executor'; status='NOT_RUN'; reason='No verified disposable executor fixture is shipped; no deletion permitted.'},
        @{scenario='native-processlease'; status='NOT_RUN'; reason='Ordinary suite does not mutate process priorities or OS settings.'},
        @{scenario='whole-app-resource-leaks'; status='NOT_RUN'; reason='Even a completed owned headless soak cannot establish whole-app leak behavior.'},
        @{scenario='browser-profile-fixtures'; status='NOT_RUN'; reason='Requires installed browsers, separate disposable profiles and isolated lab scripts.'},
        @{scenario='desktop-visual'; status='NOT_RUN'; reason='Visual/physical placement cannot be inferred from isolated library fixtures.'},
        @{scenario='video-presentmon-network'; status='NOT_RUN'; reason='Retained as separate V3 interactive scenarios.'},
        @{scenario='performance-regression-gate'; status='NOT_RUN'; reason='Validator timings are evidence, not a threshold across hardware.'}
    )
    $report = [ordered]@{
        schema='nexora.portable.suite.v5'; runner_edition=$edition; scenario=$Scenario; source_commit=$source; source_tree=$tree
        package_manifest_sha256=$packageHash; outcome=$outcome; started_at=$started.ToString('O'); ended_at=[DateTimeOffset]::UtcNow.ToString('O')
        results=$results; not_run_by_design=$excluded; scope='owned temporary fixtures, local read-only native probes and owned processes; no installation'
    }
    Write-NexoraQaSuiteResult -Path $reportPath -Value $report
    Write-Host "$outcome : $reportPath"
    if ($outcome -eq 'PASS') { return 0 }
    if ($outcome -eq 'INCOMPLETE') { return 3 }
    return 1
}
