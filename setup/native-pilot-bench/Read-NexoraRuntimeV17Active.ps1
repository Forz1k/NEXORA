[CmdletBinding()]
param([Parameter(Mandatory)][string]$InputPath,[Parameter(Mandatory)][int]$ExpectedStudioPid,
      [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string]$ExitCode,[switch]$Hour)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Verify bytes produced by one externally observed, already-exited WPF process.
# Digest/provenance of the shipped candidate is checked by its caller before execution.
if ($ExitCode -cne '0' -or $ExpectedStudioPid -le 0) { throw 'No clean exit for the expected Studio process.' }
$item=Get-Item -LiteralPath $InputPath
if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Expected a regular transcript.' }
$first=@(-1L,-1L,-1L,-1L,-1L)
$last=@(-1L,-1L,-1L,-1L,-1L)
$initialReads=@(0,0,0,0,0)
$finalReads=@(0,0,0,0,0)
$rates=@(0,0,0,0,0)
$distinct=@(0,0,0,0,0)
$prevTick=-1L; $priorReads=0L; $prevPhase=-1; $at=-1L; $samples=0
$priorHostCpu=-1L; $priorStudioCpu=-1L; $head=$null; $tail=$null
function Integer($x) { return ($x -is [int] -or $x -is [long]) }
# File.ReadLines leaves the iterator's reader open when PowerShell throws
# inside foreach. Keep and release both handles explicitly on every rejection.
$stream=[IO.File]::Open($item.FullName,'Open','Read','Read')
try {
    if ($stream.Length -le 0 -or $stream.Length -gt 4194304) { throw 'Invalid transcript size.' }
    $reader=[IO.StreamReader]::new($stream,[Text.Encoding]::UTF8,$true,4096,$true)
    try {
        while ($null -ne ($line=$reader.ReadLine())) {
            if ($line.Length -gt 4096 -or !$line.Length -or $null -ne $tail) { throw 'Invalid or trailing V17 record.' }
            $r=ConvertFrom-Json -InputObject $line
            if ($null -eq $head) {
                if ($r.kind -cne 'start' -or $r.schema -cne 'nexora.active-runtime.v17' -or
                    $r.hour -isnot [bool] -or $r.hour -ne $Hour.IsPresent -or !(Integer $r.studioPid) -or
                    $r.studioPid -ne $ExpectedStudioPid -or !(Integer $r.hostPid) -or
                    $r.hostPid -le 0 -or $r.hostPid -eq $ExpectedStudioPid -or $r.hostCreated -isnot [string] -or
                    $r.hostCreated -cnotmatch '^[1-9][0-9]{1,18}$' -or $null -ne $r.gpuPercent -or $null -ne $r.vramBytes) { throw 'Runtime scope mismatch.' }
                $head=$r; continue
            }
            if ($r.kind -ceq 'end') { $tail=$r; continue }
            $samples++
            if ($r.kind -cne 'sample' -or $samples -gt 5100 -or !(Integer $r.seq) -or $r.seq -ne $samples -or
                !(Integer $r.phase) -or $r.phase -notin 0,1,2,3,4 -or !(Integer $r.ms) -or $r.ms -le $at -or
                ($at -ge 0 -and $r.ms-$at -gt 5500) -or !(Integer $r.reads) -or $r.reads -lt $priorReads -or $r.reads-$priorReads -gt 1) {
                throw 'Missing, unordered or discontinuous Runtime samples.'
            }
            $p=[int]$r.phase
            if ($p -ne $prevPhase) {
                if ($p -ne ($prevPhase+1)) { throw 'Unexpected phase transition.' }
                $first[$p]=$r.ms; $initialReads[$p]=$priorReads; $prevPhase=$p
            }
            foreach($prop in @('hostWs','hostPrivate','hostHandles','hostThreads','studioWs','studioPrivate','studioHandles','studioThreads')) {
                if (!(Integer $r.$prop) -or $r.$prop -le 0) { throw "Unavailable required process counter: $prop" }
            }
            if (!(Integer $r.hostCpu) -or !(Integer $r.studioCpu) -or $r.hostCpu -lt 0 -or $r.studioCpu -lt 0 -or
                $r.hostCpu -lt $priorHostCpu -or $r.studioCpu -lt $priorStudioCpu) { throw 'Process CPU rolled back.' }
            if ($p -in 0,4) {
                if ($null -ne $r.tick -or $null -ne $r.cpu -or $null -ne $r.systemRamTotal -or $null -ne $r.systemRamAvailable -or $r.reads -ne $priorReads) { throw 'Idle source work or cached data exposed after detach.' }
            } else {
                if (!(Integer $r.tick) -or $r.tick -lt 0 -or $r.tick -lt $prevTick -or $r.reads -lt 1) { throw 'Native source did not advance monotonically.' }
                if (!(Integer $r.systemRamTotal) -or !(Integer $r.systemRamAvailable) -or $r.systemRamTotal -le 0 -or
                    $r.systemRamAvailable -lt 0 -or $r.systemRamAvailable -gt $r.systemRamTotal) { throw 'Invalid measured system RAM.' }
                if ($null -ne $r.cpu) {
                    if ((! (Integer $r.cpu)) -and $r.cpu -isnot [double] -and $r.cpu -isnot [decimal]) { throw 'Invalid CPU reading type.' }
                    if ([double]::IsNaN([double]$r.cpu) -or [double]::IsInfinity([double]$r.cpu) -or $r.cpu -lt 0 -or $r.cpu -gt 100) { throw 'Invalid CPU reading.' }
                    if ($r.tick -gt $prevTick) { $rates[$p]++ }
                }
                if ($r.tick -gt $prevTick) { $distinct[$p]++ }
                if (($r.tick -gt $prevTick) -ne ($r.reads -gt $priorReads)) { throw 'Raw timestamp disagrees with source acquisition count.' }
                $prevTick=$r.tick
            }
            $at=$r.ms; $last[$p]=$at; $finalReads[$p]=$r.reads; $priorReads=$r.reads
            $priorHostCpu=$r.hostCpu; $priorStudioCpu=$r.studioCpu
        }
    } finally { $reader.Dispose() }
} finally { $stream.Dispose() }
if ($null -eq $tail -or !(Integer $tail.samples) -or $tail.samples -ne $samples -or $prevPhase -ne 4 -or
    !(Integer $tail.reads) -or $tail.reads -ne $priorReads -or !(Integer $tail.missing) -or $tail.missing -ne 0 -or
    !(Integer $tail.hostPid) -or $tail.hostPid -ne $head.hostPid -or $tail.hostCreated -cne $head.hostCreated -or
    $tail.hostExitVerified -isnot [bool] -or !$tail.hostExitVerified -or !(Integer $tail.elapsedMs) -or
    $tail.elapsedMs -lt $at -or $tail.elapsedMs-$at -gt 10000) { throw 'Final owned Host shutdown proof missing.' }
$activeMs=if($Hour){1200000L}else{12000L}
foreach ($p in 0..4) {
    $expected=if($p -in 0,4){5000L}else{$activeMs}
    $next=if($p -lt 4){$first[$p+1]}else{$tail.elapsedMs}
    if ($first[$p] -lt 0 -or $last[$p]-$first[$p] -lt ($expected-1800) -or
        $next-$first[$p] -lt ($expected-900)) { throw 'Truncated phase duration.' }
    if ($p -in 1,2,3 -and ($distinct[$p] -lt 2 -or $rates[$p] -lt 1)) { throw 'No sustained actual CPU/RAM source measurements.' }
}
$normal=$finalReads[1]-$initialReads[1]; $gaming=$finalReads[2]-$initialReads[2]; $restored=$finalReads[3]-$initialReads[3]
if ($gaming -ge $normal -or $gaming -ge $restored -or ($Hour -and $first[4]-$first[1] -lt 3600000L)) {
    throw 'No measured cadence/required duration.'
}
[ordered]@{status='PASS'; schema='nexora.active-runtime-verdict.v17'; case=if($Hour){'active-hour'}else{'short'};
    hostPid=$head.hostPid; hostCreated=$head.hostCreated; studioPid=$ExpectedStudioPid; osSamples=$samples;
    durationMs=$tail.elapsedMs; sourceReads=@(0,$normal,$gaming,$restored,0); gpu='NOT_MEASURED';
    fullDesktopOrGameAcceptance=$false; leakVerdict='NOT_EVALUATED'}
