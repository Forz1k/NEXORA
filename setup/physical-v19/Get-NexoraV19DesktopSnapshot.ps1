# Read only the exact disposable V19 Studio, Runtime and worker process generations.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Stage,
    [Parameter(Mandatory)][ValidateSet('Before','StudioOpen','DesktopActive','StudioClosed','TrayReopened','GamingHold','GamingReleased','Exited')][string]$Phase
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($env:OS -cne 'Windows_NT' -or ![Environment]::Is64BitProcess) { throw 'Use ordinary x64 Windows PowerShell.' }
$helper=Join-Path $PSScriptRoot 'NexoraPhysicalPackage.ps1'
if (!(Test-Path -LiteralPath $helper -PathType Leaf)) { $helper=Join-Path $PSScriptRoot '../physical-v15/NexoraPhysicalPackage.ps1' }
. $helper
$stage=[IO.Path]::GetFullPath($Stage).TrimEnd([char]92)
$tmp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd([char]92)
if (($stage -split '\\')[-1] -cnotmatch '^NEXORA-v19-desktop-[0-9a-f]{32}$' -or
    ![string]::Equals([IO.Path]::GetDirectoryName($stage),$tmp,[StringComparison]::OrdinalIgnoreCase)) {
    throw 'Only the disposable V19 stage under the current TEMP is allowed.'
}
$marker=Join-Path $stage 'profile/v19-desktop-qa.scope'
Assert-PhysicalRealPath $marker
$fh=[IO.File]::Open($marker,'Open','Read','Read')
try {
    if ($fh.Length -ne 23) { throw 'Missing isolated stage marker.' }
    $buffer=[byte[]]::new(23)
    if ($fh.Read($buffer,0,$buffer.Length) -ne $buffer.Length -or
        [Text.Encoding]::ASCII.GetString($buffer) -cne 'V19-SYNTHETIC-SECONDARY') {
        throw 'Missing isolated stage marker.'
    }
} finally { $fh.Dispose() }
function Get-IdentityStamp([string]$Name) {
    $file=Join-Path $stage $Name
    Assert-PhysicalRealPath $file
    if ((Get-Item -LiteralPath $file -Force).Length -gt 64) { throw 'Unexpected source stamp.' }
    $value=[IO.File]::ReadAllText($file).Trim()
    if ($value -cnotmatch '^[a-f0-9]{40}$') { throw 'Invalid source stamp.' }
    return $value
}
$source=Get-IdentityStamp 'BUILD_SOURCE.txt'
$tree=Get-IdentityStamp 'BUILD_TREE.txt'
$exe=Join-Path $stage 'app-local/Nexora.exe'
$native=Join-Path $stage 'app-local/native-runtime/nexora-host.exe'
foreach ($file in @($exe,$native)) {Assert-PhysicalRealPath $file}
$self=Get-Process -Id $PID
try {$session=$self.SessionId} finally {$self.Dispose()}
$unknown=0
$rows=@(foreach($p in @(Get-Process -Name 'Nexora','nexora-host' -ErrorAction SilentlyContinue)) {
    try {
        # Bind the original process object before looking up its role or counters.
        $null=$p.SafeHandle
        $path=$p.MainModule.FileName
        if ($p.SessionId -ne $session -or (!([string]::Equals($path,$exe,[StringComparison]::OrdinalIgnoreCase)) -and
            !([string]::Equals($path,$native,[StringComparison]::OrdinalIgnoreCase)))) {continue}
        $created=$p.StartTime.ToUniversalTime().ToFileTimeUtc().ToString()
        $role='unknown'
        $cmd=$null
        if ([string]::Equals($path,$native,[StringComparison]::OrdinalIgnoreCase)) { $role='native-host' }
        else {
            try {
                # Read only this already verified candidate PID, not commands from unrelated applications.
                $cmd=(Get-CimInstance -ClassName Win32_Process -Filter ('ProcessId = '+$p.Id) -OperationTimeoutSec 3 -ErrorAction Stop).CommandLine
                if ($cmd -match '\s--desktop-studio-v19-qa\s*$') { $role='studio' }
                elseif ($cmd -match '\s--desktop-worker-v19-qa\s*$') { $role='desktop-worker' }
            } catch { $role='unknown' }
        }
        $p.Refresh()
        if ($p.HasExited -or $p.StartTime.ToUniversalTime().ToFileTimeUtc().ToString() -cne $created) {continue}
        [pscustomobject]@{
            role=$role; pid=$p.Id; createdFileTime=$created
            cpu100ns=$p.TotalProcessorTime.Ticks; workingSetBytes=$p.WorkingSet64
            privateBytes=$p.PrivateMemorySize64; handles=$p.HandleCount; threads=$p.Threads.Count
        }
    } catch { $unknown++ } finally { $p.Dispose() }
})
[pscustomobject]@{
    schema='nexora.physical.v19.desktop-process-observation'
    phase=$Phase; sourceCommit=$source; sourceTree=$tree
    observedUtc=[DateTimeOffset]::UtcNow.ToString('O'); observed=$rows; inaccessibleCandidates=$unknown
    physicalAcceptance=$false
} | ConvertTo-Json -Depth 4 -Compress
