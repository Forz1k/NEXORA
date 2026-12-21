# Samples an already running, isolated integrated Desktop Runtime. Does not launch, stop, or modify it.
# Windows PowerShell 5.1; ordinary rights. A completed sample is not functional or physical acceptance.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$Commit,
    [Parameter(Mandatory)][ValidatePattern('^[a-f0-9]{40}$')][string]$Tree,
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$HostId,
    [Parameter(Mandatory)][ValidateRange(1,2147483647)][int]$WorkerId,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]{16,19}$')][string]$HostGeneration,
    [Parameter(Mandatory)][ValidatePattern('^[0-9]{16,19}$')][string]$WorkerGeneration,
    [ValidateRange(10,3600)][int]$Seconds=900,
    [ValidateRange(2,30)][int]$EverySeconds=5,
    [Parameter(Mandatory)][switch]$ConfirmObserve
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if (!$ConfirmObserve -or $env:OS -cne 'Windows_NT' -or ![Environment]::Is64BitProcess -or
    $HostId -eq $WorkerId -or $EverySeconds -ge $Seconds) { throw 'Expected an approved isolated Windows x64 observation.' }
$uid=[Security.Principal.WindowsIdentity]::GetCurrent()
try {
    if ([Security.Principal.WindowsPrincipal]::new($uid).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Use ordinary user rights.'
    }
} finally {$uid.Dispose()}
$root=[IO.Path]::GetFullPath($Stage).TrimEnd([char]92)
$temp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([char]92)
$candidate=[regex]::Match([IO.Path]::GetFileName($root),'^NEXORA-v(?:19|20)-desktop-([a-f0-9]{32})$')
if (!$candidate.Success -or
    ![string]::Equals([IO.Path]::GetDirectoryName($root),$temp,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Only the disposable desktop fixture under current TEMP is allowed.'
}
$runId=$candidate.Groups[1].Value
function Assert-Plain([string]$Path) {
    $q=Get-Item -LiteralPath $Path -Force
    while ($null -ne $q) {
        if ($q.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'A fixture path is a reparse point.'}
        $q=if($q -is [IO.FileInfo]){$q.Directory}else{$q.Parent}
    }
}
foreach($n in @('BUILD_SOURCE.txt','BUILD_TREE.txt','RUNNER_EDITION.txt','profile/v20-stage-id.txt','profile/v19-desktop-qa.scope','app-local/Nexora.exe','app-local/native-runtime/nexora-host.exe')) {
    Assert-Plain (Join-Path $root $n)
}
if ([IO.File]::ReadAllText((Join-Path $root 'BUILD_SOURCE.txt')).Trim() -cne $Commit -or
    [IO.File]::ReadAllText((Join-Path $root 'BUILD_TREE.txt')).Trim() -cne $Tree -or
    [IO.File]::ReadAllText((Join-Path $root 'RUNNER_EDITION.txt')).Trim() -cne '20' -or
    [IO.File]::ReadAllText((Join-Path $root 'profile/v20-stage-id.txt')).Trim() -cne $runId -or
    [IO.File]::ReadAllText((Join-Path $root 'profile/v19-desktop-qa.scope')) -cne 'V19-SYNTHETIC-SECONDARY') {
    throw 'Fixture provenance or scope marker differs.'
}
$current=Get-Process -Id $PID
try {$session=$current.SessionId}finally{$current.Dispose()}
$app=Join-Path $root 'app-local/Nexora.exe'
$native=Join-Path $root 'app-local/native-runtime/nexora-host.exe'
function Open-Generation([int]$Id,[string]$Stamp,[string]$Image) {
    $p=Get-Process -Id $Id
    try {
        $null=$p.SafeHandle
        if ($p.HasExited -or $p.SessionId -ne $session -or
            $p.StartTime.ToUniversalTime().ToFileTimeUtc().ToString() -cne $Stamp -or
            ![string]::Equals($p.MainModule.FileName,$Image,[StringComparison]::OrdinalIgnoreCase)) {
            throw 'The original process generation is unavailable.'
        }
        return $p
    } catch {$p.Dispose();throw}
}
function Observe($p,[string]$role,[string]$stamp) {
    $p.Refresh()
    if ($p.HasExited -or $p.StartTime.ToUniversalTime().ToFileTimeUtc().ToString() -cne $stamp) {
        throw 'The original process generation exited.'
    }
    return [ordered]@{
        role=$role; pid=$p.Id; creationFileTime=$stamp
        cpu100ns=$p.TotalProcessorTime.Ticks; workingSetBytes=$p.WorkingSet64
        privateBytes=$p.PrivateMemorySize64; handles=$p.HandleCount; threads=$p.Threads.Count
        gpuLoad=$null; vramBytes=$null; gpuStatus='NOT_MEASURED_BY_THIS_SAMPLER'
    }
}
# A Studio process is optional. Only query WMI once per new exact-stage candidate.
$studioRole=@{}
function Find-Studio {
    $result=@()
    foreach ($p in @(Get-Process -Name 'Nexora' -ErrorAction SilentlyContinue)) {
        try {
            if ($p.Id -eq $WorkerId -or $p.SessionId -ne $session -or
                ![string]::Equals($p.Path,$app,[StringComparison]::OrdinalIgnoreCase)) {continue}
            $null=$p.SafeHandle
            $stamp=$p.StartTime.ToUniversalTime().ToFileTimeUtc().ToString()
            $key=([string]$p.Id)+':'+$stamp
            if (!$studioRole.ContainsKey($key)) {
                if ($studioRole.Count -ge 32) {throw 'Too many optional Studio generations.'}
                try {
                    $candidate=Get-CimInstance -ClassName Win32_Process -Filter ('ProcessId = '+$p.Id) -OperationTimeoutSec 2
                    $studioRole[$key]=$candidate.CommandLine -cmatch '\s--desktop-studio-v(?:19|20)-qa\s*$'
                } catch {$studioRole[$key]=$false}
            }
            if ($studioRole[$key]) {$result += Observe $p 'studio' $stamp}
        } catch {continue} finally {$p.Dispose()}
    }
    return $result
}
$hostProcess=$null; $workerProcess=$null; $writer=$null
$sampleCount=0; $missed=0; $status='NOT_STARTED'
$path=Join-Path (Join-Path $root 'profile') ('v20-desktop-soak-'+[Guid]::NewGuid().ToString('N')+'.jsonl')
function Write-Row($record) {
    $writer.WriteLine(($record|ConvertTo-Json -Depth 7 -Compress))
    $writer.Flush()
}
try {
    $hostProcess=Open-Generation $HostId $HostGeneration $native
    $workerProcess=Open-Generation $WorkerId $WorkerGeneration $app
    $workerRole=Get-CimInstance -ClassName Win32_Process -Filter ('ProcessId = '+$WorkerId) -OperationTimeoutSec 3
    if ($workerRole.ParentProcessId -ne $HostId -or
        $workerRole.CommandLine -cnotmatch '\s--desktop-worker-v(?:19|20)-qa\s*$' -or
        $workerProcess.HasExited -or $hostProcess.HasExited) {throw 'Expected the isolated child of the exact native Host.'}
    $stream=[IO.File]::Open($path,'CreateNew','Write','Read')
    $writer=[IO.StreamWriter]::new($stream,[Text.UTF8Encoding]::new($false))
    $clock=[Diagnostics.Stopwatch]::StartNew()
    Write-Row ([ordered]@{schema='nexora.desktop.resource-observation.v20';kind='header';
        sourceCommit=$Commit;sourceTree=$Tree;runId=$runId;secondsRequested=$Seconds;stepSeconds=$EverySeconds;
        hostPid=$HostId;workerPid=$WorkerId;hostGeneration=$HostGeneration;workerGeneration=$WorkerGeneration;
        gpuStatus='NOT_MEASURED';decoderFramesStatus='SEPARATE_RENDER_TRACE_REQUIRED';physicalAcceptance=$false})
    $target=0L;$deadline=[long]$Seconds*1000;$step=[long]$EverySeconds*1000
    $status='INCOMPLETE'
    do {
        $wait=$target-$clock.ElapsedMilliseconds
        if($wait -gt 0){Start-Sleep -Milliseconds ([int]$wait)}
        $t=$clock.ElapsedMilliseconds
        $skipped=[int][Math]::Floor([Math]::Max(0L,$t-$target)/[double]$step)
        $missed += $skipped
        $seq=$sampleCount
        $hostRow=Observe $hostProcess 'native-host' $HostGeneration
        $workerRow=Observe $workerProcess 'desktop-worker' $WorkerGeneration
        $studioRows=@(Find-Studio)
        Write-Row ([ordered]@{kind='sample';seq=$seq;elapsedMs=$t;utc=[DateTimeOffset]::UtcNow.ToString('O');
            nativeHost=$hostRow;desktopWorker=$workerRow;studio=$studioRows;missed=$missed})
        $sampleCount++
        $target += ($skipped+1)*$step
    } while($t -lt $deadline)
    if($sampleCount -ge [int][Math]::Ceiling($Seconds/[double]$EverySeconds) -and $missed -eq 0){
        $status='COMPLETE_SAMPLING_ONLY'
    }
} catch {
    if ($null -eq $writer) {throw}
    $status='INCOMPLETE'
} finally {
    if($null -ne $writer){
        try {
            Write-Row ([ordered]@{kind='footer';status=$status;samples=$sampleCount;missed=$missed;
                elapsedMs=$clock.ElapsedMilliseconds;physicalAcceptance=$false})
        } finally {$writer.Dispose()}
    }
    if ($null -ne $workerProcess) {$workerProcess.Dispose()}
    if ($null -ne $hostProcess) {$hostProcess.Dispose()}
}
[pscustomobject]@{status=$status;sampleCount=$sampleCount;missed=$missed;physicalAcceptance=$false;localFile=$path}|ConvertTo-Json -Compress
if($status -cne 'COMPLETE_SAMPLING_ONLY'){exit 1}
