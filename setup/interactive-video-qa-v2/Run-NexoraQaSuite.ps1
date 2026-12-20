function Write-NexoraQaSuiteResult {
    param([string]$Path, [object]$Value)
    $bytes = [Text.Encoding]::UTF8.GetBytes(($Value | ConvertTo-Json -Depth 10))
    $stream = [IO.File]::Open($Path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try { $stream.Write($bytes,0,$bytes.Length) } finally { $stream.Dispose() }
}

function Invoke-NexoraQaSuite {
    [CmdletBinding()]
    param(
        [ValidateSet('native-scanner','native-host','ipc-negative','native-runtime','all-safe')][string]$Scenario,
        [Parameter(Mandatory)][string]$PackageDirectory,
        [Parameter(Mandatory)][Collections.Generic.HashSet[string]]$Files,
        [bool]$NativeValidatorReady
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
        if ($declaredEdition -cne '6') { throw 'Unknown verified package edition.' }
        $edition = 6
    }
    $dotnet = Join-Path $p 'dotnet.exe'
    $runner = Join-Path $p 'Nexora.VideoQa.V3.dll'
    $dir = Join-Path (Split-Path -LiteralPath $p) ('NEXORA-QA-V5-' + [Guid]::NewGuid().ToString('N'))
    if ([IO.Directory]::Exists($dir) -or [IO.File]::Exists($dir)) { throw 'QA results directory already exists.' }
    $null = [IO.Directory]::CreateDirectory($dir)
    $registered = @('fixtures','native-pilot','native-scanner','native-host','ipc-negative')
    if ($edition -eq 6) { $registered += 'native-runtime' }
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
                    $entry.status = 'PASS'
                }
                'native-runtime' {
                    if ($edition -ne 6 -or !$Files.Contains('Test-NexoraRuntimeV12.ps1') -or !$Files.Contains('nexora-host.exe') -or
                        !$Files.Contains('NATIVE_SMOKE_PROOF.json') -or !(Get-Command Invoke-NexoraRuntimeV12 -CommandType Function -ErrorAction SilentlyContinue)) {
                        $entry.status = 'NOT_RUN'; $entry.reason = 'Verified portable Native Runtime V12 probe missing.'; break
                    }
                    $entry.evidence = Invoke-NexoraRuntimeV12 -File (Join-Path $p 'nexora-host.exe')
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
        @{scenario='gpu-vram'; status='NOT_RUN'; reason='No GPU data asserted by this suite.'},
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
