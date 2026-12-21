# Independent of the child process exit: grade only the requested 100k case.
function Get-NexoraLargeScannerEvidence($Proof) {
    if ($Proof.schema -cne 'nexora.scanner-product-path.v16' -or $Proof.outcome -cne 'PASS' -or
        $Proof.physicalAcceptance -isnot [bool] -or $Proof.physicalAcceptance) {throw 'Invalid large benchmark proof.'}
    $skipped=@($Proof.notRun | Where-Object { $_.count -eq 100000 })
    $rows=@($Proof.evidence | Where-Object { $_.count -eq 100000 })
    if ($skipped.Count -eq 1 -and $rows.Count -eq 0 -and $skipped[0].reason -is [string] -and
        ![string]::IsNullOrWhiteSpace($skipped[0].reason) -and $skipped[0].reason.Length -le 200) {
        return [ordered]@{status='NOT_RUN';reason=$skipped[0].reason}
    }
    if ($skipped.Count -ne 0 -or $rows.Count -ne 2) {throw 'Missing, duplicate or mixed 100k disposition.'}
    for ($i=0;$i -lt 2;$i++) {
        $r=$rows[$i]
        $order=if($i -eq 0){'csharp,rust'}else{'rust,csharp'}
        if ($r.trial -ne $i -or $r.order -cne $order -or $r.outcome -cne 'Match' -or
            $r.expectedFiles -ne 75000 -or $r.logicalBytes -ne 4800000) {throw 'Unmatched 100k plans.'}
        foreach ($engine in @($r.csharp,$r.rust)) {
            if ($engine.Selected -ne 75000 -or $engine.Ns -le 0 -or $engine.PrivateBytes -le 0 -or
                $engine.WorkingSet -le 0 -or $engine.Pages -le 0 -or $engine.MaxPage -le 0 -or
                $engine.MaxPage -gt 64 -or [long]$engine.Pages*$engine.MaxPage -lt 75000) {
                throw 'Missing measured or streaming evidence for 100k.'
            }
        }
    }
    return [ordered]@{status='AUTOMATED_QA_PASSED';scope='100000 owned fixture entries, two matched timed pairs';matchedPairs=2}
}
