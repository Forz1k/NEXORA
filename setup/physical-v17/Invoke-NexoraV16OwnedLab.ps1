[CmdletBinding()]
param([Parameter(Mandatory)][string]$V16Bundle,[switch]$ConfirmOwnedLab)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$outer='1e0ef3aeac8d74046d4f8cc6ad9602cb4a25567158f10102b57509656fb3cca9'
$lab='e728ea9cab57f86f32994b6695973d408e0fd42e63ec49422218d6aad23466f5'
$build='eb995e8ba4c5a246ee0603e1430aa9b289e2b837'
$tree='666156d0f09f82ddebae976c403fe2640bf92011'
function Assert-OrdinaryPath([string]$Path) {
    $i=Get-Item -LiteralPath $Path -Force
    while($null -ne $i) {
        if ($i.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'No reparse path permitted.'}
        $i=if ($i -is [IO.DirectoryInfo]){$i.Parent}else{$i.Directory}
    }
}
function StreamSha([IO.Stream]$s) {
    $h=[Security.Cryptography.SHA256]::Create()
    try { [BitConverter]::ToString($h.ComputeHash($s)).Replace('-','').ToLowerInvariant() } finally { $h.Dispose() }
}
function Write-Record([string]$Path,$Object) {
    $utf8=[Text.UTF8Encoding]::new($false)
    $bytes=$utf8.GetBytes(($Object | ConvertTo-Json -Depth 8))
    $f=[IO.File]::Open($Path,'CreateNew','Write','None')
    try {$f.Write($bytes,0,$bytes.Length);$f.Flush($true)} finally {$f.Dispose()}
}
# Reading only is the default. This extra launcher never rewrites or calls the original V16 dispatcher.
Assert-OrdinaryPath $V16Bundle
$item=Get-Item -LiteralPath $V16Bundle
if ($item.PSIsContainer -or $item.Length -ne 167275167) {throw 'Wrong immutable V16 delivery size.'}
$zStream=[IO.File]::Open($item.FullName,'Open','Read','Read')
try {
    if ((StreamSha $zStream) -cne $outer) {throw 'Wrong immutable V16 delivery digest.'}
    if (!$ConfirmOwnedLab) {
        [pscustomobject]@{scope='INTEGRITY_ONLY';sha256=$outer;commit=$build;tree=$tree;binaryStarted=$false;physicalAcceptance=$false}
        return
    }
    if ($env:OS -cne 'Windows_NT' -or ![Environment]::Is64BitProcess) {throw 'Execution requires Windows x64.'}
    $uid=[Security.Principal.WindowsIdentity]::GetCurrent()
    try { if (([Security.Principal.WindowsPrincipal]::new($uid)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'Use an ordinary, non-elevated session.'} } finally {$uid.Dispose()}
    $tmp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    Assert-OrdinaryPath $tmp
    $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($tmp))
    if ($drive.DriveType -ne 'Fixed' -or $drive.DriveFormat -cne 'NTFS' -or $drive.AvailableFreeSpace -lt 64MB) {throw 'Use fixed local NTFS TEMP with at least 64 MiB free.'}
    . (Join-Path $PSScriptRoot 'OwnedLabEvidence.ps1')
    . (Join-Path (Split-Path $PSScriptRoot -Parent) 'native-pilot-bench/Invoke-NexoraQaChild.ps1')
    $scratch=Join-Path $tmp ('NEXORA-V17-owned-proof-'+[guid]::NewGuid().ToString('N'))
    if (Test-Path -LiteralPath $scratch) {throw 'Fresh result directory required.'}
    $null=New-Item -ItemType Directory -Path $scratch -ErrorAction Stop
    Assert-OrdinaryPath $scratch
    Write-Host "Fresh V16 evidence directory: $scratch"
    $header=[ordered]@{schema='nexora.qa.v17.owned-v16';runId=[IO.Path]::GetFileName($scratch);testedBuild='V16';commit=$build;tree=$tree;v16BundleSha256=$outer;labSha256=$lab;physicalAcceptance=$false}
    Write-Record (Join-Path $scratch 'started.json') $header
    Add-Type -AssemblyName System.IO.Compression
    $zStream.Position=0
    $z=[IO.Compression.ZipArchive]::new($zStream,[IO.Compression.ZipArchiveMode]::Read,$true)
    $exe=Join-Path $scratch 'nexora-cleanup-owned-qa.exe'
    try {
        $entry=$z.GetEntry('lab/nexora-cleanup-owned-qa.exe')
        if (!$entry -or $entry.Length -ne 1042944) {throw 'Missing exact lab executable.'}
        $r=$entry.Open()
        try {
            $w=[IO.File]::Open($exe,'CreateNew','Write','None')
            try {$r.CopyTo($w)} finally {$w.Dispose()}
        } finally {$r.Dispose()}
    } finally {$z.Dispose()}
    $pin=[IO.File]::Open($exe,'Open','Read','Read')
    try {
        if ((StreamSha $pin) -cne $lab) {throw 'Staged lab image does not match the reviewed V16 candidate.'}
        $rows=@()
        foreach ($g in @('Historical','Added')) {
            $fixture=Join-Path $scratch ('fixture-'+$g)
            $null=New-Item -ItemType Directory -Path $fixture -ErrorAction Stop
            $filter=if ($g -ceq 'Historical') {'windows::fixture_executor::tests::'} else {'windows::fixture_executor::v16_tests::'}
            $result=Invoke-NexoraQaChild -File $exe -Arguments @($filter,'--test-threads=1','--color','never') -TimeoutMilliseconds 60000 -MaximumCharacters 16384 -CaptureProcessIdentity -OwnedFixtureDirectory $fixture
            Write-Record (Join-Path $scratch ($g+'-raw.json')) $result
            $rows+=Read-NexoraV16OwnedTestEvidence $g $result
            if (@(Get-ChildItem -LiteralPath $fixture -Force).Count) {throw 'A synthetic fixture remained. Preserve evidence; do not retry in this stage.'}
        }
        if ($rows[0].childPid -eq $rows[1].childPid -and $rows[0].childCreated -ceq $rows[1].childCreated) {throw 'Two independent child captures required.'}
        $header['status']='SCENARIO_PASSED';$header['tests']=$rows;$header['count']=7
        Write-Record (Join-Path $scratch 'completed.json') $header
        Write-Host 'Seven named owned-fixture tests passed. This is not full physical acceptance or a production cleanup test.'
    } finally {$pin.Dispose()}
} finally {$zStream.Dispose()}
