<#
.SYNOPSIS
  Sample an exact, owned NEXORA Runtime child using the optional read-only NX12 protocol.
.DESCRIPTION
  Windows: run in a disposable QA directory with an independently verified Host SHA-256
  and source identity. Linux smoke validates transport only; Windows readings remain null.
  No Studio profile, system settings, other process, service, network or graphics are queried.
  This is not a full-hour soak: the Host has a 3600 second absolute lifetime. The client
  stops earlier and deliberately caps configured collection and shutdown time.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$File,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{64}$')][string]$ExpectedSha256,
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-fA-F]{40}$')][string]$SourceCommit,
    [Parameter(Mandatory)][string]$Output,
    [ValidateRange(2, 1500)][int]$SampleCount = 6,
    [ValidateRange(2000, 10000)][int]$IntervalMilliseconds = 2000
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (![BitConverter]::IsLittleEndian) { throw 'NX12 requires a little-endian client.' }
# The child treats 15 seconds of inactivity as EOF. Keep every planned pull safely below that.
# Economy cache TTL is exactly 2000 ms. A nominal Start-Sleep can wake just before that
# boundary on Windows; wait from the prior reply on a monotonic clock with a small guard.
# This changes only the diagnostic client cadence, never the Broker or its cache policy.
$cadenceGuardMilliseconds = 75
$minimumPullMilliseconds = $IntervalMilliseconds + $cadenceGuardMilliseconds
if ([long]$SampleCount * $minimumPullMilliseconds -gt 3250000) {
    throw 'Requested sampling window leaves too little headroom before the 3600 s Host deadline.'
}

function Write-SeriesEvent {
    param([Collections.IDictionary]$Event)
    $log.WriteLine(($Event | ConvertTo-Json -Compress -Depth 6))
    $log.Flush()
}
function Read-SeriesExact {
    param([IO.Stream]$Stream, [int]$Count, [Diagnostics.Stopwatch]$Clock)
    [byte[]]$bytes = [byte[]]::new($Count)
    for ($offset=0; $offset -lt $Count;) {
        $left = [int](4500 - $Clock.ElapsedMilliseconds)
        if ($left -le 0) { throw [TimeoutException]::new('NX12 frame read deadline.') }
        $read = $Stream.ReadAsync($bytes,$offset,$Count-$offset)
        if (!$read.Wait($left)) { throw [TimeoutException]::new('NX12 frame read deadline.') }
        $n = $read.GetAwaiter().GetResult()
        if ($n -le 0) { throw [IO.EndOfStreamException]::new('Owned Host disconnected before a complete reply.') }
        $offset += $n
    }
    return ,$bytes
}
function Invoke-SeriesExchange {
    param([uint16]$Command,[uint32]$Id,[uint32]$Length,[uint32]$Economy = 0)
    $framing = [Diagnostics.Stopwatch]::StartNew()
    [byte[]]$send = [byte[]]::new($(if ($Economy -ne 0) {20} else {16}))
    [Text.Encoding]::ASCII.GetBytes('NX12').CopyTo($send,0)
    [BitConverter]::GetBytes([uint16]1).CopyTo($send,4)
    [BitConverter]::GetBytes($Command).CopyTo($send,6)
    [BitConverter]::GetBytes($Id).CopyTo($send,8)
    if ($Economy -ne 0) {
        [BitConverter]::GetBytes([uint32]4).CopyTo($send,12)
        [BitConverter]::GetBytes($Economy).CopyTo($send,16)
    }
    # StandardInput.BaseStream on the directly launched owned process bypasses text encoding.
    $task = $inputPipe.WriteAsync($send,0,$send.Length)
    if (!$task.Wait(2000)) { throw [TimeoutException]::new('NX12 request write deadline.') }
    [void]$task.GetAwaiter().GetResult()
    [byte[]]$header = Read-SeriesExact $outputPipe 16 $framing
    if ([Text.Encoding]::ASCII.GetString($header,0,4) -cne 'NX12' -or
        [BitConverter]::ToUInt16($header,4) -ne 1 -or
        [BitConverter]::ToUInt16($header,6) -ne ($Command -bor 0x8000) -or
        [BitConverter]::ToUInt32($header,8) -ne $Id -or
        [BitConverter]::ToUInt32($header,12) -ne $Length) {
        throw 'Owned Host returned a different protocol version, request identity, or fixed reply shape.'
    }
    return ,(Read-SeriesExact $outputPipe ([int]$Length) $framing)
}
function Get-SeriesField {
    param([byte[]]$Sample,[uint64]$Flags,[int]$Index)
    if (($Flags -band ([uint64]1 -shl $Index)) -ne 0) {
        return [BitConverter]::ToUInt64($Sample,(16 + 8*$Index))
    }
    return $null
}

$windowsHost = $env:OS -eq 'Windows_NT'
$binary = [IO.Path]::GetFullPath($File)
$expectedName = if ($windowsHost) { 'nexora-host.exe' } else { 'nexora-host' }
if ([IO.Path]::GetFileName($binary) -cne $expectedName) {
    throw "Select the exact published QA filename $expectedName."
}
if ($windowsHost) {
    $root = [IO.Path]::GetPathRoot($binary)
    if ($root.Length -ne 3 -or $root[1] -ne ':') { throw 'Host must use a local fixed drive path.' }
    $volume = [IO.DriveInfo]::new($root)
    if ($volume.DriveType -ne [IO.DriveType]::Fixed -or $volume.DriveFormat -ine 'NTFS') {
        throw 'On Windows, verify and run the archived Host on fixed local NTFS only.'
    }
}
for ($path = $binary; $null -ne $path -and $path.Length -gt 0; $path = [IO.Path]::GetDirectoryName($path)) {
    if (([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'Host executable location contains a symbolic link or reparse point.'
    }
}
# Pin the verified file through execution (deny write/delete sharing on Windows).
# Directory path provenance comes from the independently verified exact QA package in the caller's owned directory.
$pin = [IO.File]::Open($binary,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
$log = $null
$child = $null
$outHandle = $null
$started = $false
$completed = 0
$termination = 'NOT_STARTED'
$state = 'FAILED'
$exit = $null
$failure = $null
$phase = 'verification'
$source = $SourceCommit.ToLowerInvariant()
try {
    $actual = (Get-FileHash -InputStream $pin -Algorithm SHA256).Hash.ToLowerInvariant()
    if ($actual -cne $ExpectedSha256.ToLowerInvariant()) { throw 'Host digest does not match the caller-pinned QA manifest.' }
    $path = [IO.Path]::GetFullPath($Output)
    $outHandle = [IO.File]::Open($path,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    $log = [IO.StreamWriter]::new($outHandle,[Text.UTF8Encoding]::new($false))
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $binary
    $start.Arguments = '--owned-runtime-v12'
    $start.WorkingDirectory = [IO.Path]::GetDirectoryName($binary)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $child = [Diagnostics.Process]::new()
    $child.StartInfo = $start
    Write-SeriesEvent ([ordered]@{
        event='metadata'; schemaVersion=1; protocol='NX12/1'; hostSha256=$actual
        declaredSourceCommit=$source; target=$(if ($windowsHost) {'windows'} else {'transport-smoke'})
        scope='Owned child alone; not WPF/Studio/application consumption; not a full-hour soak'
        ownedTelemetry='NX12'; threadObservation='Windows Process.Threads.Count for this exact child'
        intervalMs=$IntervalMilliseconds; actualMinPullGapMs=$minimumPullMilliseconds; cadenceGuardMs=$cadenceGuardMilliseconds; plannedSamples=$SampleCount; hostDeadlineSeconds=3600
        clientDeadlineSeconds=3300; startedUtc=[DateTime]::UtcNow.ToString('O')
    })
    $phase = 'start'
    $started = $child.Start()
    if (!$started) { throw 'The verified owned Host did not start.' }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $inputPipe = $child.StandardInput.BaseStream
    $outputPipe = $child.StandardOutput.BaseStream
    $id = [uint32]1
    $phase = 'handshake'
    [byte[]]$hello = Invoke-SeriesExchange 1 $id 8
    if ([BitConverter]::ToUInt32($hello,0) -ne 7 -or [BitConverter]::ToUInt32($hello,4) -ne 184) {
        throw 'Owned Host advertised an incompatible telemetry profile.'
    }
    $id++
    [void](Invoke-SeriesExchange 2 $id 0 2)
    $previous = [uint64]0
    $previousReplyTicks = [long]0
    $phase = 'sampling'
    for ($i=0; $i -lt $SampleCount; $i++) {
        if ($clock.ElapsedMilliseconds + $minimumPullMilliseconds + 5000 -ge 3300000) {
            throw [TimeoutException]::new('Client series deadline; collected samples are retained.')
        }
        if ($i -gt 0) {
            $earliest = $previousReplyTicks + [long][Math]::Ceiling($minimumPullMilliseconds * [Diagnostics.Stopwatch]::Frequency / 1000.0)
            while ($clock.ElapsedTicks -lt $earliest) {
                $remainingMilliseconds = ($earliest - $clock.ElapsedTicks) * 1000.0 / [Diagnostics.Stopwatch]::Frequency
                Start-Sleep -Milliseconds ([int][Math]::Max(1,[Math]::Ceiling($remainingMilliseconds)))
            }
        }
        if ($clock.ElapsedMilliseconds + 5000 -ge 3300000) {
            throw [TimeoutException]::new('Client series deadline; collected samples are retained.')
        }
        $id++
        $requestElapsedTicks = $clock.ElapsedTicks
        $replyGapMs = if ($i -gt 0) { [Math]::Round(($requestElapsedTicks - $previousReplyTicks)*1000.0/[Diagnostics.Stopwatch]::Frequency,3) } else { $null }
        [byte[]]$sample = Invoke-SeriesExchange 3 $id 184
        $previousReplyTicks = $clock.ElapsedTicks
        $seq = [BitConverter]::ToUInt64($sample,0)
        $valid = [BitConverter]::ToUInt64($sample,8)
        if ($seq -le $previous -or ($valid -shr 21) -ne 0) {
            Write-SeriesEvent ([ordered]@{
                event='rejected-sample'; sampleIndex=$i + 1; previousHostSequence=$previous; hostSequence=$seq
                validityMask=$valid; elapsedMs=$clock.ElapsedMilliseconds; sincePreviousReplyMs=$replyGapMs
            })
            throw 'Runtime did not advance sequence after the sampling interval or returned unknown fields.'
        }
        $previous = $seq
        $threads = $null
        if ($windowsHost) {
            # No global process enumeration, lookups or sampling of another process.
            # The Process object and handle identify only the Host started above.
            try {
                $child.Refresh()
                if (!$child.HasExited) { $threads = $child.Threads.Count }
            } catch [InvalidOperationException] { $threads = $null }
            catch [ComponentModel.Win32Exception] { $threads = $null }
        }
        Write-SeriesEvent ([ordered]@{
            event='sample'; sampleIndex=$i + 1; hostSequence=$seq; elapsedMs=$clock.ElapsedMilliseconds; sincePreviousReplyMs=$replyGapMs
            utc=[DateTime]::UtcNow.ToString('O'); validityMask=$valid
            hostTimestamp100ns=(Get-SeriesField $sample $valid 0)
            logicalProcessors=(Get-SeriesField $sample $valid 1)
            hostCpuTime100ns=(Get-SeriesField $sample $valid 7)
            hostCpuBasisPointsOfVisibleGroup=(Get-SeriesField $sample $valid 20)
            hostWorkingSetBytes=(Get-SeriesField $sample $valid 8)
            hostPrivateBytes=(Get-SeriesField $sample $valid 9)
            hostPeakWorkingSetBytes=(Get-SeriesField $sample $valid 18)
            hostHandleCount=(Get-SeriesField $sample $valid 17)
            hostThreadCount=$threads
        })
        $completed++
    }
    $phase = 'shutdown'
    $id++
    [void](Invoke-SeriesExchange 4 $id 0)
    $id++
    [void](Invoke-SeriesExchange 5 $id 0)
    $child.StandardInput.Close()
    if (!$child.WaitForExit(2000)) { throw [TimeoutException]::new('Owned Host did not exit after Shutdown.') }
    $exit = $child.ExitCode
    $termination = 'GRACEFUL'
    if ($exit -ne 0) { throw "Owned Host exited with code $exit." }
    $state = 'COMPLETED'
} catch {
    $failure = $_
} finally {
    if ($started -and $null -ne $child) {
        try {
            if (!$child.HasExited) {
                try { $child.StandardInput.Close() } catch { }
                if ($child.WaitForExit(1200)) { $termination = 'EOF' }
                else {
                    $child.Kill() # Terminate only the child started by this script, never any other process or a process tree.
                    if ($child.WaitForExit(2000)) { $termination = 'OWNED_CHILD_TERMINATED' }
                    else { $termination = 'OWNED_CHILD_EXIT_UNCONFIRMED' }
                }
            } elseif ($termination -eq 'NOT_STARTED') { $termination = 'EARLY_EXIT' }
            if ($child.HasExited) { $exit = $child.ExitCode }
        } catch { $termination = 'OWNED_CHILD_DISPOSITION_UNCONFIRMED' }
    }
    if ($null -ne $log) {
        try {
            Write-SeriesEvent ([ordered]@{
                event='outcome'; status=$state; phase=$phase; completedSamples=$completed
                plannedSamples=$SampleCount; ownedChild=$termination; hostExitCode=$exit
                failureType=$(if ($null -ne $failure) { $failure.Exception.GetType().Name } else { $null })
                note='Completing a series is not a performance threshold or a full runtime/Windows acceptance result.'
                endedUtc=[DateTime]::UtcNow.ToString('O')
            })
        } finally { $log.Dispose() }
    }
    if ($null -ne $outHandle) { $outHandle.Dispose() }
    if ($null -ne $child) { $child.Dispose() }
    $pin.Dispose()
}
if ($null -ne $failure) { throw $failure }
