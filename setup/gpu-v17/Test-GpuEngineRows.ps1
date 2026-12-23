$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'GpuEngineRows.ps1')
function Row($pidNumber,$value,$stamp=42,$type='3D',$eng=0) {
    [pscustomobject]@{Name="pid_${pidNumber}_luid_0x00000000_0x00000007_phys_0_eng_${eng}_engtype_${type}";
        UtilizationPercentage=$value;Timestamp_Sys100NS=$stamp}
}
function Must($b,$why) {if (!$b) { throw $why }}
$r=ConvertTo-NexoraEngineSample @((Row 1 12),(Row 2 30),(Row 4 0 42 'VideoDecode' 1))
Must ($r.status -ceq 'OBSERVED' -and $r.engines.Count -eq 2 -and $r.engines[0].observedUtilizationPercent -eq 42 -and
    $r.engines[1].observedUtilizationPercent -eq 0 -and $r.engines[1].engineType -ceq 'VideoDecode') 'per-engine/hardware zero'
Must ((ConvertTo-Json $r -Depth 5) -notmatch 'pid_|pidNumber') 'private instance leaked'
foreach($bad in @((Row 1 200),(Row 2 -1),(Row 5 $null),(Row 5 5 0),(Row 9 10 43),(Row 9 10 42 'Copy'),(Row 1 2),(Row 2 95))) {
    $r=ConvertTo-NexoraEngineSample @((Row 1 15),$bad)
    Must ($r.status -ceq 'NOT_AVAILABLE' -and $r.engines.Count -eq 0) 'invalid/duplicate/ambiguous group'
}
$r=ConvertTo-NexoraEngineSample @([pscustomobject]@{Name='private-unparsed-text'},(Row 3 21 42 'FutureType'))
Must ($r.status -ceq 'PARTIAL' -and $r.engines[0].engineType -ceq 'Other' -and (ConvertTo-Json $r -Depth 5) -notmatch 'private|FutureType') 'partial and minimisation'
Must ((ConvertTo-NexoraEngineSample @()).status -ceq 'NOT_AVAILABLE') 'empty does not mean idle'
Must ((ConvertTo-NexoraEngineSample (@((Row 1 1))*4097)).status -ceq 'BOUND_EXCEEDED') 'row bound'
$timestamps=@{}
Must ((ConvertTo-NexoraEngineSample @((Row 1 0)) $timestamps).status -ceq 'OBSERVED') 'first timestamp'
Must ((ConvertTo-NexoraEngineSample @((Row 1 0)) $timestamps).status -ceq 'NOT_AVAILABLE') 'stale cached provider read'
Must ((ConvertTo-NexoraEngineSample @((Row 1 0 43)) $timestamps).status -ceq 'OBSERVED') 'new timestamp'
'PASS: observed sums, zero versus absent, scope, timestamp mismatch, bounds, overflow, ambiguous and private samples.'
