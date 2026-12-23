param([string]$V16Bundle)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
. (Join-Path (Split-Path $PSScriptRoot -Parent) 'OwnedLabEvidence.ps1')
$labEntry=Join-Path (Split-Path $PSScriptRoot -Parent) 'Invoke-NexoraV16OwnedLab.ps1'
$n=0
function Check([string]$case,[scriptblock]$body) { & $body; Write-Host "OK $case"; $script:n++ }
function Reject([string]$case,[scriptblock]$body) {
    $rejected=$false
    try { $null=& $body } catch { $rejected=$true }
    if (!$rejected) {throw "Accepted invalid fixture: $case"}
    Write-Host "OK rejected $case"; $script:n++
}
function Simulate([string]$g) {
    $names=@(Get-NexoraV16OwnedTestNames $g | Sort-Object)
    $k=$names.Count
    [pscustomobject]@{
        status='EXITED';exitCode=0;processId=141;processCreatedFileTime='123456789';
        stdout=(@('',"running $k tests")+@($names|ForEach-Object {"test $_ ... ok"})+@('',"test result: ok. $k passed; 0 failed; 0 ignored; 0 measured; 49 filtered out; finished in 0.02s",'')) -join "`r`n"
        stderr=''
    }
}
foreach($g in @('Historical','Added')){
    Check "inert format fixture $g" {
        $r=Read-NexoraV16OwnedTestEvidence $g (Simulate $g)
        if ($r.passed -ne $(if($g -ceq 'Historical'){4}else{3}) -or @($r.tests).Count -ne $r.passed) {throw 'Coverage mismatch.'}
    }
}
Reject 'successful exit with zero tests' {$c=Simulate 'Added';$c.stdout="running 0 tests`ntest result: ok. 0 passed; 0 failed; 0 ignored; 0 measured; 53 filtered out; finished in 0.00s"; Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'old group counted twice' {Read-NexoraV16OwnedTestEvidence 'Added' (Simulate 'Historical')}
Reject 'absent result line' {$c=Simulate 'Historical';$c.stdout=$c.stdout -replace 'test windows[^\r\n]+?ok','';Read-NexoraV16OwnedTestEvidence 'Historical' $c}
Reject 'duplicated name' {$c=Simulate 'Historical';$a=@(Get-NexoraV16OwnedTestNames 'Historical');$c.stdout=$c.stdout.Replace($a[0],$a[1]); Read-NexoraV16OwnedTestEvidence 'Historical' $c}
Reject 'unexpected name' {$c=Simulate 'Added';$c.stdout=$c.stdout.Replace('competing_approvals_do_not_count_the_same_file_twice','unknown');Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'case mismatch' {$c=Simulate 'Added';$c.stdout=$c.stdout.Replace('windows::','WINDOWS::');Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'ignored footer' {$c=Simulate 'Added';$c.stdout=$c.stdout.Replace('0 ignored','1 ignored');Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'truncated footer' {$c=Simulate 'Added';$c.stdout=$c.stdout.Substring(0,$c.stdout.Length-9);Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'untrusted extra output' {$c=Simulate 'Added';$c.stdout+="extra`n";Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'nonzero exit' {$c=Simulate 'Added';$c.exitCode=1;Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'null exit coerced to zero' {$c=Simulate 'Added';$c.exitCode=$null;Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'timeout' {$c=Simulate 'Added';$c.status='TIMEOUT';Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'stderr' {$c=Simulate 'Added';$c.stderr='error';Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'unknown process creation' {$c=Simulate 'Added';$c.processCreatedFileTime='';Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'oversized output' {$c=Simulate 'Added';$c.stdout='x'*17000;Read-NexoraV16OwnedTestEvidence 'Added' $c}
Reject 'wrong delivery' { & $labEntry -V16Bundle $PSCommandPath }
if ($V16Bundle) {
    Check 'exact original, verify only, no binary' {
        $r=& $labEntry -V16Bundle $V16Bundle
        if ($r.scope -cne 'INTEGRITY_ONLY' -or $r.binaryStarted -ne $false -or $r.physicalAcceptance -ne $false) {throw 'Wrong default scope.'}
    }
}
[pscustomobject]@{schema='nexora.qa.v17.inert-evidence-tests';passed=$n;physical=$false;windowsLabRan=$false} | ConvertTo-Json
