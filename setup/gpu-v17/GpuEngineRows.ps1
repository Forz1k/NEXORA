# Pure reduction, no hardware or process access. Never return PID, instance name or command line.
function ConvertTo-NexoraEngineSample {
    param([Parameter(Mandatory)][AllowEmptyCollection()][object[]]$Rows,[hashtable]$LastProviderTime=@{})
    if ($Rows.Count -gt 4096) { return [pscustomobject]@{status='BOUND_EXCEEDED'; rejected=$null; engines=@()} }
    $groups=@{}; $seen=@{}; $bad=0
    foreach($row in $Rows) {
        $name=[string]$row.Name
        if ($name -eq '_Total') {continue}
        if ($name.Length -gt 192 -or $name -cnotmatch '^pid_([0-9]{1,10})_luid_0x([A-Fa-f0-9]{1,8})_0x([A-Fa-f0-9]{1,8})_phys_([0-9]{1,4})_eng_([0-9]{1,4})_engtype_([A-Za-z0-9 _-]{1,48})$') {$bad++;continue}
        # Canonicalize ordinals so alternate textual casing/leading zeroes do not create extra groups.
        $pidNumber=[uint64]$Matches[1]
        $luid=('{0:X8}-{1:X8}' -f [Convert]::ToUInt32($Matches[2],16),[Convert]::ToUInt32($Matches[3],16))
        $phys=[int]$Matches[4];$eng=[int]$Matches[5];$type=$Matches[6]
        $key="$luid/$phys/$eng"
        if (!$groups.ContainsKey($key)) {
            $groups[$key]=@{adapterLuid=$luid;physicalIndex=$phys;engineIndex=$eng;type=$type;sum=[double]0;stamp=[uint64]0;invalid=$false}
        }
        $g=$groups[$key]; $instanceKey="$key/$pidNumber"
        [uint64]$stamp=0; [double]$value=0
        if ($pidNumber -gt [uint32]::MaxValue -or $seen.ContainsKey($instanceKey) -or $g.type -cne $type -or
            ![uint64]::TryParse([string]$row.Timestamp_Sys100NS,[ref]$stamp) -or $stamp -eq 0 -or
            ($g.stamp -gt 0 -and $stamp -ne $g.stamp) -or $null -eq $row.UtilizationPercentage -or
            ![double]::TryParse([string]$row.UtilizationPercentage,[Globalization.NumberStyles]::Integer,
                [Globalization.CultureInfo]::InvariantCulture,[ref]$value) -or $value -lt 0 -or $value -gt 100) {
            $g.invalid=$true; $bad++;continue
        }
        $seen[$instanceKey]=$true; $g.stamp=$stamp; $g.sum += $value
    }
    $engines=@(foreach($key in @($groups.Keys | Sort-Object)) {
        $g=$groups[$key]
        # Percentages are the provider's formatted per-instance integers. Rounding
        # can produce totals above 100. Do not clamp an ambiguous total to a measured 100.
        if ($g.invalid -or $g.sum -gt 100) {if (!$g.invalid) {$bad++};continue}
        $stampNow=[uint64]$g.stamp
        if ($LastProviderTime.ContainsKey($key) -and $stampNow -le [uint64]$LastProviderTime[$key]) {$bad++;continue}
        $LastProviderTime[$key]=$stampNow
        $safeType = switch -Regex ($g.type) {
            '^(3D|Copy|VideoDecode|VideoEncode|VideoProcessing|Compute)$' {$g.type;break}
            '^Compute[ _-][0-9]+$' {'Compute';break}
            default {'Other'}
        }
        [pscustomobject]@{adapterLuid=$g.adapterLuid;physicalIndex=$g.physicalIndex;engineIndex=$g.engineIndex;
            engineType=$safeType;observedUtilizationPercent=$g.sum;providerTimestamp100ns=$g.stamp.ToString()}
    })
    $state=if ($engines.Count -eq 0) {'NOT_AVAILABLE'} elseif($bad -gt 0) {'PARTIAL'} else {'OBSERVED'}
    [pscustomobject]@{status=$state;rejected=$bad;engines=$engines}
}
