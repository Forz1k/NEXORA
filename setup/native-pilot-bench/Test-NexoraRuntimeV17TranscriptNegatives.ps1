[CmdletBinding()]
param([Parameter(Mandatory)][string]$InputPath,[Parameter(Mandatory)][int]$ExpectedStudioPid)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$v=Join-Path $PSScriptRoot 'Read-NexoraRuntimeV17Active.ps1'
if ((Get-Item -LiteralPath $InputPath).Length -gt 262144) { throw 'Expected a short trace.' }
$lines=[IO.File]::ReadAllLines((Get-Item -LiteralPath $InputPath).FullName)
# Refuse to count arbitrary/unaccepted input as a negative success.
$valid=& $v -InputPath $InputPath -ExpectedStudioPid $ExpectedStudioPid -ExitCode 0
if ($valid.status -cne 'PASS' -or $valid.case -cne 'short') { throw 'Expected validated short trace.' }
$tmp=[IO.Path]::GetTempFileName()
try {
    $passed=0
    foreach($case in @('truncated','otherPid','badExit','missingExit','invalidSystemRam','pretendHour','releaseWork','counterRollback','duplicate','wrongGeneration')) {
        $copy=[string[]]$lines.Clone(); $exit=0; $studio=$ExpectedStudioPid; $hour=$false
        switch ($case) {
            'truncated' { $copy=$copy[0..($copy.Length-2)] }
            'otherPid' { $studio++ }
            'badExit' { $exit=1 }
            'missingExit' { $exit=$null }
            'invalidSystemRam' {
                $idx=1
                while ((ConvertFrom-Json -InputObject $copy[$idx]).phase -ne 1) { $idx++ }
                $r=ConvertFrom-Json -InputObject $copy[$idx]; $r.systemRamAvailable=$r.systemRamTotal+1
                $copy[$idx]=ConvertTo-Json -InputObject $r -Compress
            }
            'pretendHour' { $hour=$true }
            'releaseWork' {
                $idx=$copy.Length-2
                $r=ConvertFrom-Json -InputObject $copy[$idx]; $r.reads++
                $copy[$idx]=ConvertTo-Json -InputObject $r -Compress
            }
            'counterRollback' {
                $r=ConvertFrom-Json -InputObject $copy[2]; $r.hostCpu=-1
                $copy[2]=ConvertTo-Json -InputObject $r -Compress
            }
            'duplicate' { $copy[3]=$copy[2] }
            'wrongGeneration' {
                $r=ConvertFrom-Json -InputObject $copy[-1]; $r.hostCreated='1'
                $copy[-1]=ConvertTo-Json -InputObject $r -Compress
            }
        }
        [IO.File]::WriteAllLines($tmp,[string[]]$copy)
        $rejected=$false
        try { $null=& $v -InputPath $tmp -ExpectedStudioPid $studio -ExitCode $exit -Hour:$hour } catch { $rejected=$true }
        if (!$rejected) { throw "Accepted invalid $case." }; $passed++
    }
    [ordered]@{validation='inert mutations of verified short evidence'; cases=$passed; status='PASS'}
} finally { [IO.File]::Delete($tmp) }
