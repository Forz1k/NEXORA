[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$DotNet,
    [Parameter(Mandatory)][string]$Application,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedStudioSha256,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{64}$')][string]$ExpectedHostSha256,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$SourceCommit,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$SourceTree,
    [Parameter(Mandatory)][string]$Output,
    [ValidatePattern('^[a-f0-9]{64}$')][string]$PackageManifestSha256,
    [ValidateRange(3600,3900)][int]$DurationSeconds=3600,
    [ValidateRange(1000,10000)][int]$SampleIntervalMilliseconds=5000,
    [switch]$ContractSmoke,
    [switch]$ConfirmedLongRun,
    [switch]$QaRejectOwnedStartReceipt
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($env:OS -cne 'Windows_NT') { throw 'Named Runtime soak requires Windows.' }
if ((!$ContractSmoke -and !$ConfirmedLongRun) -or ($ContractSmoke -and $ConfirmedLongRun)) {
    throw 'Set only -ConfirmedLongRun for the explicitly authorized over-hour run, or -ContractSmoke for short CI.'
}
. (Join-Path $PSScriptRoot 'Invoke-NexoraQaChild.ps1')
if ($QaRejectOwnedStartReceipt -and (!$ContractSmoke -or $env:GITHUB_ACTIONS -cne 'true' -or
    $env:RUNNER_ENVIRONMENT -cne 'github-hosted')) { throw 'Failure injection is restricted to the hosted smoke fixture.' }
function Get-SoakDigest([string]$Path) {
    $stream=[IO.File]::OpenRead($Path)
    try {
        $sha=[Security.Cryptography.SHA256]::Create()
        try { ([BitConverter]::ToString($sha.ComputeHash($stream))).Replace('-','').ToLowerInvariant() }
        finally { $sha.Dispose() }
    } finally { $stream.Dispose() }
}
if (![IO.Path]::IsPathRooted($DotNet) -or ![IO.File]::Exists($DotNet) -or
    ![IO.Path]::IsPathRooted($Application) -or ![IO.Path]::IsPathRooted($Output) -or
    [IO.Path]::GetFileName($Application) -cne 'Nexora.dll') { throw 'Exact absolute launch paths required.' }
$hostExe = [IO.Path]::GetFullPath((Join-Path (Split-Path -LiteralPath $Application) 'native-runtime/nexora-host.exe'))
if ((Get-SoakDigest $Application) -cne $ExpectedStudioSha256 -or (Get-SoakDigest $hostExe) -cne $ExpectedHostSha256) {
    throw 'Studio or embedded named Host did not match trusted fixture SHA.'
}
$ticket=[guid]::NewGuid().ToString('N')
$scratch=Join-Path (Split-Path -LiteralPath $Output) ('NEXORA-V14-runtime-'+[guid]::NewGuid().ToString('N'))
if ((Test-Path -LiteralPath $scratch) -or (Test-Path -LiteralPath $Output)) { throw 'Fixture output already exists.' }
$null=[IO.Directory]::CreateDirectory($scratch)
$log=[IO.File]::Open($Output,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
$encoding=[Text.UTF8Encoding]::new($false)
$clock=[Diagnostics.Stopwatch]::new()
$planMilliseconds=if ($ContractSmoke) { 2400 } else { $DurationSeconds * 1000 }
$observeMilliseconds=if ($ContractSmoke) { 1200 } else { 45000 }
$interval=if ($ContractSmoke) { 500 } else { $SampleIntervalMilliseconds }
$gapBudget=[Math]::Max(25000,$interval*3)
$round=0
$sampleCount=0
$reconnectCount=0
$maxGap=0
$lastSample=$null
$firstSample=$null
$sampledDuration=0
$first=$null
$lastObserve=$null
$owned=$null
$stopped=$false
$completed=$false
$failure=$null
# Starting receipt only; it is never sufficient for test success.
$pendingStart=[Collections.Generic.List[object]]::new()

function Write-SoakEvent([Collections.IDictionary]$Record) {
    $Record.Add('utc',[DateTime]::UtcNow.ToString('O'))
    $line=$encoding.GetBytes((ConvertTo-Json -InputObject $Record -Depth 10 -Compress)+[Environment]::NewLine)
    $log.Write($line,0,$line.Length)
    # This file can be read on a later wake even if the orchestrator disappears.
    $log.Flush($true)
}
function Invoke-OwnedWpfPhase([string]$Phase,[string]$Suffix,[int]$RunNumber) {
    $out=Join-Path $scratch ("{0:D4}-{1}.stdout.txt" -f $RunNumber,$Phase)
    $err=Join-Path $scratch ("{0:D4}-{1}.stderr.txt" -f $RunNumber,$Phase)
    $argv=@($Application,'--qa-native-v14-runtime-phase',$Phase,$ticket)
    if ($Suffix) { $argv+=@($Suffix.Trim().Split(' ')) }
    # The retained System.Diagnostics.Process has its native launch handle; unlike
    # Start-Process -PassThru under Windows PowerShell, its exit code is observable.
    $child=Invoke-NexoraQaChild -File $DotNet -Arguments $argv -CaptureProcessIdentity -TimeoutMilliseconds 30000 -MaximumCharacters 16384
    $ended=[DateTime]::UtcNow.ToString('O')
    [IO.File]::WriteAllText($out,$child.stdout,$encoding)
    [IO.File]::WriteAllText($err,$child.stderr,$encoding)
    $j=$child.stdout | ConvertFrom-Json
    if ($null -eq $j -or $j.schema -cne 'nexora.named-v14-headless-phase.v1' -or $j.phase -cne $Phase -or
        $j.wpf_pid -ne $child.processId -or $j.wpf_created_filetime -cne $child.processCreatedFileTime -or
        $j.host_pid -le 0 -or $j.host_pid -eq $child.processId -or
        $j.host_created_filetime -cnotmatch '^[1-9][0-9]{1,18}$' -or
        [long]$j.host_created_filetime -lt 1 -or
        $j.monotonic_100ns -cnotmatch '^[1-9][0-9]{0,19}$' -or
        $j.host_working_set_bytes -le 0 -or $j.host_exit_verified -isnot [bool] -or
        $j.host_exit_verified -ne ($Phase -ceq 'stop')) {
        throw "Owned V14 WPF phase $Phase did not prove its process identity/counters."
    }
    # Keep a strictly scoped cleanup seed before evaluating the external exit.
    # An invalid exit still fails the test even if a real Host was created.
    if ($Phase -ceq 'start' -and !$pendingStart.Count -and [long]$j.host_created_filetime -ge [long]$j.wpf_created_filetime) {
        $pendingStart.Add($j)
        if ($QaRejectOwnedStartReceipt) { throw 'Hosted fixture deliberately rejected owned start receipt.' }
    }
    if ($child.status -cne 'EXITED' -or $child.exitCode -isnot [int] -or $child.exitCode -ne 0) {
        throw "Owned V14 WPF phase $Phase failed: status=$($child.status), exit=[$($child.exitCode)]."
    }
    if ($child.stderr.Trim()) { throw "Owned V14 WPF phase $Phase emitted stderr." }
    return [ordered]@{probe=$j; process_exit_code=$child.exitCode; process_exit_observed_utc=$ended}
}
function Require-SameHost($Evidence,$First,$Previous) {
    $a=$First.probe; $b=$Evidence.probe
    if ($b.host_pid -ne $a.host_pid -or $b.host_created_filetime -cne $a.host_created_filetime -or
        [long]$b.wpf_created_filetime -le [long]$a.wpf_created_filetime -or
        ($null -ne $Previous -and [long]$b.wpf_created_filetime -le [long]$Previous.probe.wpf_created_filetime)) {
        throw 'V14 WPF phase did not connect to the first process-owned Host generation.'
    }
}
try {
    Write-SoakEvent ([ordered]@{
        event='metadata'; schema='nexora.runtime-v14-headless-soak.v1'; source_commit=$SourceCommit; source_tree=$SourceTree;
        studio_sha256=$ExpectedStudioSha256; host_sha256=$ExpectedHostSha256;
        package_manifest_sha256=$PackageManifestSha256; scope='owned headless named Runtime and real WPF QA lifecycles; no standard UI, profiles, tray, widgets, graphics, network or game';
        contract_smoke=$ContractSmoke.IsPresent; planned_ms=$planMilliseconds; interval_ms=$interval; reconnect_interval_ms=$observeMilliseconds;
        phase_logs=Split-Path -Leaf $scratch; status='RUNNING'
    })
    $first=Invoke-OwnedWpfPhase 'start' '' $round
    $seed=$first.probe
    Write-SoakEvent ([ordered]@{event='phase';phase='start';evidence=$first})
    # Hold the exact verified process handle across sampling: no observation of a
    # replacement PID after exit. All accesses below are read-only.
    $owned=[Diagnostics.Process]::GetProcessById([int]$seed.host_pid)
    if ($owned.StartTime.ToUniversalTime().ToFileTimeUtc().ToString([Globalization.CultureInfo]::InvariantCulture) -cne $seed.host_created_filetime -or
        [long]$seed.host_created_filetime -lt [long]$seed.wpf_created_filetime) {
        throw 'Headless Host generation differs after the first WPF exited.'
    }
    $pin=$owned.SafeHandle
    $owned.Refresh()
    if ($pin.IsInvalid -or $owned.HasExited -or
        $owned.StartTime.ToUniversalTime().ToFileTimeUtc().ToString([Globalization.CultureInfo]::InvariantCulture) -cne $seed.host_created_filetime -or
        ![string]::Equals($owned.MainModule.FileName,$hostExe,[StringComparison]::OrdinalIgnoreCase)) {
        throw 'The verified headless Host is not alive between WPF clients.'
    }
    $clock.Start()
    $previousCpu=[long]0
    $lastObserve=$first
    $suffix=' '+[string]$seed.host_pid+' '+$seed.host_created_filetime
    $nextObserve=$observeMilliseconds
    while ($true) {
        $elapsed=$clock.ElapsedMilliseconds
        if ($elapsed -ge $nextObserve -and $elapsed -lt $planMilliseconds) {
            $round++
            $probe=Invoke-OwnedWpfPhase 'observe' $suffix $round
            Require-SameHost $probe $first $lastObserve
            if ([uint64]$probe.probe.monotonic_100ns -le [uint64]$lastObserve.probe.monotonic_100ns) { throw 'Reconnected Runtime sample did not advance.' }
            $lastObserve=$probe
            $reconnectCount++
            Write-SoakEvent ([ordered]@{event='phase'; phase='observe'; elapsed_ms=$clock.ElapsedMilliseconds; evidence=$probe})
            $nextObserve=$clock.ElapsedMilliseconds+$observeMilliseconds
        }
        $owned.Refresh()
        if ($owned.HasExited) { throw 'Headless Host exited before planned shutdown.' }
        $elapsed=$clock.ElapsedMilliseconds
        if ($null -ne $lastSample) {
            $maxGap=[Math]::Max($maxGap,$elapsed-$lastSample)
            if ($maxGap -gt $gapBudget) { throw 'Observed sampling gap exceeds the safe acceptance bound.' }
        }
        if ($null -eq $firstSample) { $firstSample=$elapsed }
        $lastSample=$elapsed
        $cpu=$owned.TotalProcessorTime.Ticks
        $working=$owned.WorkingSet64
        $private=$owned.PrivateMemorySize64
        $handles=$owned.HandleCount
        $threads=$owned.Threads.Count
        if ($cpu -lt $previousCpu -or $working -le 0 -or $private -le 0 -or $handles -le 0 -or $threads -le 0) {
            throw 'Owned OS counters unavailable or inconsistent.'
        }
        $previousCpu=$cpu
        $sampleCount++
        Write-SoakEvent ([ordered]@{
            event='sample'; sample_index=$sampleCount; elapsed_ms=$elapsed; host_pid=$seed.host_pid
            host_created_filetime=$seed.host_created_filetime; working_set_bytes=$working
            private_bytes=$private; handle_count=$handles; thread_count=$threads; cpu_time_100ns=$cpu
        })
        if (($elapsed-$firstSample) -ge $planMilliseconds) {
            $sampledDuration=$elapsed-$firstSample
            break
        }
        $delay=[Math]::Max(50,[Math]::Min($interval,$planMilliseconds-($clock.ElapsedMilliseconds-$firstSample)))
        Start-Sleep -Milliseconds ([int]$delay)
    }
    $minimumSamples=if ($ContractSmoke) { 2 } else { [int][Math]::Ceiling($planMilliseconds/($interval+2500.0)) }
    $minimumObserves=if ($ContractSmoke) { 1 } else { 30 }
    if ($sampleCount -lt $minimumSamples -or $reconnectCount -lt $minimumObserves) {
        throw 'Too few independent headless observations or WPF reconnects.'
    }
    $round++
    $end=Invoke-OwnedWpfPhase 'stop' $suffix $round
    Require-SameHost $end $first $lastObserve
    $owned.Refresh()
    if (!$owned.HasExited) { throw 'The independent observer did not see the original pinned Host exit.' }
    $stopped=$true
    Write-SoakEvent ([ordered]@{event='phase'; phase='stop'; evidence=$end})
    $completed=$true
} catch {
    $failure=$_.Exception.GetType().Name
    # Do not trust a PID or a missing exit code. Even when start failed after
    # emitting its receipt, bind to the exact generation, held handle and path.
    if (!$stopped -and $pendingStart.Count -eq 1) {
        try {
            $seed=$pendingStart[0]
            if ($null -eq $owned) { $owned=[Diagnostics.Process]::GetProcessById([int]$seed.host_pid) }
            $anchor=$owned.SafeHandle
            if ($anchor.IsInvalid -or $owned.HasExited -or
                $owned.StartTime.ToUniversalTime().ToFileTimeUtc().ToString([Globalization.CultureInfo]::InvariantCulture) -cne $seed.host_created_filetime -or
                ![string]::Equals($owned.MainModule.FileName,$hostExe,[StringComparison]::OrdinalIgnoreCase) -or
                (Get-SoakDigest $hostExe) -cne $ExpectedHostSha256) { throw 'Cleanup could not bind to test-owned Host.' }
            $round++
            $cleanup=Invoke-OwnedWpfPhase 'stop' (' '+[string]$seed.host_pid+' '+$seed.host_created_filetime) $round
            Require-SameHost $cleanup ([ordered]@{probe=$seed}) $lastObserve
            $stopped=$owned.WaitForExit(2000)
            Write-SoakEvent ([ordered]@{event='failure_cleanup'; owned_host_stopped=$stopped; evidence=$cleanup})
        } catch { Write-SoakEvent ([ordered]@{event='failure_cleanup'; owned_host_stopped=$false; reason='No verified graceful cleanup; no unrelated process was targeted.'}) }
    }
    throw
} finally {
    try {
        Write-SoakEvent ([ordered]@{
            event='outcome'; status=$(if ($completed) {'PASS'} else {'FAILED'}); contract_smoke=$ContractSmoke.IsPresent
            hour_completed=($completed -and !$ContractSmoke -and $sampledDuration -ge 3600000);
            elapsed_ms=$clock.ElapsedMilliseconds; sampled_duration_ms=$sampledDuration; sample_count=$sampleCount;
            reconnect_count=$reconnectCount; largest_sample_gap_ms=$maxGap; owned_host_stopped=$stopped; failure_type=$failure
        })
    } finally {
        if ($null -ne $owned) { $owned.Dispose() }
        $log.Dispose()
    }
}
Write-Host $(if ($ContractSmoke) {'PASS: short V14 headless contract; no one-hour acceptance.'} else {'PASS: over one hour of the scoped headless Runtime; inspect raw resource trend, not a general leak verdict.'})
