# The name sets below refer to the unchanged V16 fixture executable only.
function Get-NexoraV16OwnedTestNames {
    param([ValidateSet('Historical','Added')][Parameter(Mandatory)][string]$Group)
    $prefix='windows::fixture_executor::'
    if ($Group -ceq 'Historical') {
        @('only_approved_owned_entry_removed_and_others_byte_exact',
          'changed_owned_payload_is_preserved_and_other_selection_proceeds',
          'cancelled_mismatched_and_disallowed_plans_refuse_without_mutation',
          'snapshot_policy_rejects_nonordinary_linked_and_unbounded_metadata') | ForEach-Object { $prefix+'tests::'+$_ }
    } else {
        @('exclusive_fixture_guards_retain_paths_during_ordinary_rename_attempts',
          'competing_approvals_do_not_count_the_same_file_twice',
          'size_growth_is_excluded_without_blocking_a_separate_owned_item') | ForEach-Object { $prefix+'v16_tests::'+$_ }
    }
}

function Read-NexoraV16OwnedTestEvidence {
    param([ValidateSet('Historical','Added')][Parameter(Mandatory)][string]$Group,[Parameter(Mandatory)]$Capture)
    if ($Capture.status -cne 'EXITED' -or $Capture.exitCode -isnot [int] -or $Capture.exitCode -ne 0 -or
        $null -eq $Capture.stdout -or $null -eq $Capture.stderr -or $Capture.stderr.Length -ne 0 -or
        $Capture.stdout.Length -gt 16384 -or $Capture.processId -le 0 -or
        ([string]$Capture.processCreatedFileTime) -cnotmatch '^[1-9][0-9]{0,18}$') { throw 'Child identity, completion or output invalid.' }
    $expected=@(Get-NexoraV16OwnedTestNames $Group)
    $count=$expected.Count
    $lines=@($Capture.stdout -split '\r?\n' | Where-Object { $_ -cne '' })
    if ($lines.Count -ne ($count+2) -or $lines[0] -cne "running $count tests" -or
        $lines[-1] -cnotmatch "^test result: ok\. $count passed; 0 failed; 0 ignored; 0 measured; [0-9]+ filtered out; finished in [0-9]+(\.[0-9]+)?s$") {
        throw 'Missing or inconsistent exact libtest summary.'
    }
    $seen=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    for ($i=1;$i -le $count;$i++) {
        if ($lines[$i] -cnotmatch '^test ([a-z0-9_:]+) \.\.\. ok$' -or $Matches[1] -cnotin $expected -or !$seen.Add($Matches[1])) {
            throw 'Unexpected, duplicated or non-passing test name.'
        }
    }
    [pscustomobject]@{group=$Group; passed=$count; tests=$expected; childPid=$Capture.processId; childCreated=$Capture.processCreatedFileTime}
}
