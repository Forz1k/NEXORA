$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Test-NexoraLargeScannerEvidence.ps1')
function New-Proof {
    $rows=@(foreach($i in 0..1) {
        $e1=@{Selected=75000;Ns=800;PrivateBytes=60000;WorkingSet=90000;Pages=1500;MaxPage=64}
        @{count=100000;trial=$i;order=@('csharp,rust','rust,csharp')[$i];outcome='Match';expectedFiles=75000;logicalBytes=4800000;csharp=$e1;rust=$e1.Clone()}
    })
    @{schema='nexora.scanner-product-path.v16';outcome='PASS';physicalAcceptance=$false;evidence=$rows;notRun=@()}
}
function Reject($p) {
    try { $null=Get-NexoraLargeScannerEvidence $p } catch {return}
    throw 'Invalid fixture was accepted'
}
$p=New-Proof
if ((Get-NexoraLargeScannerEvidence $p).status -cne 'AUTOMATED_QA_PASSED') { throw 'Good 100k was not accepted' }
$p.evidence=@();Reject $p
$p.notRun=@(@{count=100000;reason='Fixture free space floor'});if((Get-NexoraLargeScannerEvidence $p).status -cne 'NOT_RUN') {throw 'Missing skip'}
$p=New-Proof;$p.notRun=@(@{count=100000;reason='skip'});Reject $p
$p=New-Proof;$p.evidence[1].order='csharp,rust';Reject $p
$p=New-Proof;$p.evidence[1].rust.Pages=1;Reject $p
$p=New-Proof;$p.evidence[0].csharp.MaxPage=65;Reject $p
$p=New-Proof;$p.evidence[0].csharp.PrivateBytes=0;Reject $p
'8 disposition checks passed (inert evidence fixtures; not a benchmark).'
