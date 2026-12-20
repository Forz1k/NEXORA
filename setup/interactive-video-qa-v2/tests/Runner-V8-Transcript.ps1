[CmdletBinding()]
param([string]$ScratchParent=[IO.Path]::GetTempPath())
$ErrorActionPreference='Stop'
$root=Join-Path $ScratchParent ('NEXORA-v8-contract-'+[guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $root) { throw 'Fixture directory already exists.' }
$null=[IO.Directory]::CreateDirectory($root)
$reader=Join-Path (Split-Path -LiteralPath (Split-Path -LiteralPath $PSScriptRoot)) 'native-pilot-bench/Read-NexoraRuntimeV14Transcript.ps1'
$source='aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa'
$tree='bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb'
$sha='cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc'
function Phase([string]$Name,[int]$Ordinal,[int]$HostNumber=777) {
    return [ordered]@{
        event='phase';phase=$Name;evidence=[ordered]@{
            process_exit_code=0;probe=[ordered]@{
                schema='nexora.named-v14-headless-phase.v1';phase=$Name;wpf_pid=$Ordinal;
                wpf_created_filetime=[string](100+$Ordinal);host_pid=$HostNumber;
                host_created_filetime='150';monotonic_100ns=[string](1000+$Ordinal);host_exit_verified=$Name -eq 'stop'
            }
        }
    }
}
function Sample([int]$Index,[int]$Elapsed) {
    return [ordered]@{event='sample';sample_index=$Index;elapsed_ms=$Elapsed;host_pid=777;host_created_filetime='150';
        working_set_bytes=800;private_bytes=400;handle_count=5;thread_count=2;cpu_time_100ns=$Index}
}
$meta=[ordered]@{
    event='metadata';schema='nexora.runtime-v14-headless-soak.v1';source_commit=$source;source_tree=$tree;
    package_manifest_sha256=$sha;contract_smoke=$true;planned_ms=2400;interval_ms=500
}
$outcome=[ordered]@{
    event='outcome';status='PASS';contract_smoke=$true;hour_completed=$false;sample_count=2;reconnect_count=1;
    owned_host_stopped=$true;sampled_duration_ms=2400;largest_sample_gap_ms=2400
}
function Read-Fixture([object[]]$Events,[bool]$Short=$true,[string]$Expect=$source) {
    $path=Join-Path $root ([guid]::NewGuid().ToString('N')+'.jsonl')
    $lines=$Events | ForEach-Object { ConvertTo-Json -InputObject $_ -Depth 10 -Compress }
    [IO.File]::WriteAllLines($path,[string[]]$lines,[Text.UTF8Encoding]::new($false))
    & $reader -InputPath $path -ExpectedSourceCommit $Expect -ExpectedSourceTree $tree -ExpectedManifestSha256 $sha -ExpectShortContract:$Short
}
function Require-Status($received,[string]$want) {
    if ($received.status -cne $want) { throw "Expected $want, got $($received.status)." }
}
$rows=@($meta,(Phase start 1),(Sample 1 11),(Phase observe 2),(Sample 2 2411),(Phase stop 3),$outcome)
Require-Status (Read-Fixture $rows) 'PASS'
Require-Status (Read-Fixture $rows[0..4]) 'INCOMPLETE'
$outcome.status='FAILED'
Require-Status (Read-Fixture $rows) 'FAILED'
$outcome.status='PASS'
$failed=$false
try { $null=Read-Fixture $rows $true $tree } catch { $failed=$_.Exception.Message -like '*identity*' }
if (!$failed) { throw 'A mismatched source transcript was accepted.' }
$replaced=$rows.Clone();$replaced[3]=Phase observe 2 778
$failed=$false
try { $null=Read-Fixture $replaced } catch { $failed=$_.Exception.Message -like '*generation*' }
if (!$failed) { throw 'A changed Host generation was accepted.' }
$meta.contract_smoke=$false; $meta.planned_ms=3600000; $meta.interval_ms=5000
$outcome.contract_smoke=$false; $outcome.hour_completed=$true
$failed=$false
try { $null=Read-Fixture $rows $false } catch { $failed=$_.Exception.Message -like '*coverage*' }
if (!$failed) { throw 'A short transcript was accepted as an hour.' }

Write-Host 'PASS: six synthetic V8 transcript gates (not a Windows, sensor or long-run result).'
Write-Host "Disposable contract fixtures retained in: $root"
