[CmdletBinding()]
param([ValidateSet('Verify','BaselineVerify','BaselineSafe','BaselineHour','ActiveRuntime','Scanner')][string]$Mode='Verify',
    [switch]$RunSafe,[switch]$ConfirmRuntimeSoak,[switch]$ConfirmActiveRuntime,[switch]$ConfirmScanner)
$ErrorActionPreference='Stop'
if ($RunSafe.IsPresent -ne ($Mode -in @('BaselineSafe','BaselineHour')) -or
    $ConfirmRuntimeSoak.IsPresent -ne ($Mode -eq 'BaselineHour') -or
    $ConfirmActiveRuntime.IsPresent -ne ($Mode -eq 'ActiveRuntime') -or
    $ConfirmScanner.IsPresent -ne ($Mode -eq 'Scanner')) { throw 'Selected scope and explicit consent switches do not match.' }
if ($Mode -ne 'Verify' -and ($env:OS -cne 'Windows_NT' -or ![Environment]::Is64BitProcess)) { throw 'Staging and runs require x64 Windows.' }

$baseline='NEXORA_Physical_QA_V15_Complete_Bundle.zip'
$outer='94117a6be47e94d339a41249a2af757c74202850ccd29a29e41783cae27838ac'
$inner='013c7bec60ac2dafb45a45aa657a69dca27ec6caaafd8f9c3f53723774f0dc09'
$candidate=@('Nexora.dll','Nexora.Core.dll','Nexora.deps.json','Nexora.runtimeconfig.json','native-pilot/nexora_native_ffi.dll','native-runtime/nexora-host.exe')
$allowed=@('BUILD_IDENTITY.json','BUILD_PROVENANCE.json','README.md','SCENARIOS.json','lab/nexora-cleanup-owned-qa.exe','Read-NexoraRuntimeV16Active.ps1','Start-NexoraV16PhysicalQA.ps1',$baseline) + @($candidate | ForEach-Object { 'candidate/'+$_ })
function HashStream($s) { $h=[Security.Cryptography.SHA256]::Create();try { [BitConverter]::ToString($h.ComputeHash($s)).Replace('-','').ToLowerInvariant() } finally { $h.Dispose() } }
function Real([string]$p) {
    $item=Get-Item -LiteralPath $p -Force
    while($item) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing reparse path.' }
        $item=if($item -is [IO.DirectoryInfo]){$item.Parent}else{$item.Directory}
    }
}
function LocalFiles([string]$dir) {
    Real $dir
    foreach($item in Get-ChildItem -LiteralPath $dir -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Refusing reparse member.' }
        if ($item.PSIsContainer) {
            $rel=$item.FullName.Substring($PSScriptRoot.Length+1).Replace([char]92,[char]47)
            if ($rel -cnotin @('candidate','candidate/native-runtime','candidate/native-pilot','lab')) { throw 'Unknown directory in extracted bundle.' }
            LocalFiles $item.FullName
        } else { $item }
    }
}
$hashes=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
$manifest=Join-Path $PSScriptRoot 'SHA256SUMS.txt'
Real $manifest
if ((Get-Item -LiteralPath $manifest).Length -gt 8192) { throw 'Manifest exceeds limit.' }
foreach ($line in Get-Content -LiteralPath $manifest -Encoding ascii) {
    if ($line -cnotmatch '^([a-f0-9]{64})  (.+)$' -or $Matches[2] -cnotin $allowed -or $hashes.ContainsKey($Matches[2])) { throw 'Unexpected manifest entry.' }
    $hashes.Add($Matches[2],$Matches[1])
}
if ($hashes.Count -ne $allowed.Count -or $hashes[$baseline] -cne $outer) { throw 'Incomplete candidate or changed fixed baseline.' }
$files=@(LocalFiles $PSScriptRoot)
if ($files.Count -ne $allowed.Count+1) { throw 'Unexpected extraction file count.' }
$pins=[Collections.Generic.List[IO.FileStream]]::new()
try {
    foreach ($f in $files) {
        $rel=$f.FullName.Substring($PSScriptRoot.Length+1).Replace([char]92,[char]47)
        if ($rel -ceq 'SHA256SUMS.txt') { continue }
        if (!$hashes.ContainsKey($rel)) { throw 'Unlisted extracted file.' }
        $s=[IO.File]::Open($f.FullName,'Open','Read','Read'); $pins.Add($s)
        if ((HashStream $s) -cne $hashes[$rel]) { throw "Content mismatch: $rel" }
        if ($rel -ceq $baseline) {$baseStream=$s}
    }
    $identity=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'BUILD_IDENTITY.json') -Raw | ConvertFrom-Json
    $pr=Get-Content -LiteralPath (Join-Path $PSScriptRoot 'BUILD_PROVENANCE.json') -Raw | ConvertFrom-Json
    if ($identity.schema -cne 'nexora.physical.v16' -or $identity.commit -cnotmatch '^[a-f0-9]{40}$' -or
        $identity.tree -cnotmatch '^[a-f0-9]{40}$' -or $identity.commit -cne $pr.source.sourceCommit -or
        $identity.tree -cne $pr.source.sourceTree -or $pr.source.treesEquivalent -ne $true -or
        $pr.source.sourceTreeVerifiedByCheckout -ne $true -or $identity.baselineInner -cne $inner -or
        $identity.baselineOuter -cne $outer -or $identity.physicalStatus -cne 'NOT_RUN') { throw 'Candidate provenance does not match.' }
    foreach($rel in $candidate) {
        $rows=@($pr.files | Where-Object { $_.path -ceq ('managed-wpf-probe/'+$rel) })
        if ($rows.Count -ne 1 -or $rows[0].sha256 -cne $hashes['candidate/'+$rel]) { throw 'Candidate not in exact hosted build.' }
    }
    $lab=@($pr.files | Where-Object { $_.path -ceq 'nexora-cleanup-owned-qa.exe' })
    if ($lab.Count -ne 1 -or $lab[0].sha256 -cne $hashes['lab/nexora-cleanup-owned-qa.exe']) {throw 'Exact isolated lab executable missing.'}
    Add-Type -AssemblyName System.IO.Compression
    $baseStream.Position=0
    $archive=[IO.Compression.ZipArchive]::new($baseStream,[IO.Compression.ZipArchiveMode]::Read,$true)
    try {
        $entry=$archive.GetEntry('NEXORA_Interactive_QA_Runner_V8.zip')
        if (!$entry) {throw 'Nested Runner missing.'}
        $s=$entry.Open()
        try { if ((HashStream $s) -cne $inner) { throw 'Nested Runner SHA mismatch.' } } finally {$s.Dispose()}
        if ($Mode -eq 'Verify') {
            [ordered]@{scope='INTEGRITY_ONLY';source=$identity.commit;tree=$identity.tree;baseline=$outer;inner=$inner;binaryStarted=$false;physicalAcceptance=$false} | ConvertTo-Json
            return
        }
        $tmp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath());Real $tmp
        $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($tmp))
        if ($drive.DriveType -ne 'Fixed' -or $drive.DriveFormat -cne 'NTFS' -or $drive.AvailableFreeSpace -lt 3GB) { throw 'Need fixed local NTFS with 3 GiB free.' }
        $scratch=Join-Path $tmp ('NEXORA-V16-qa-'+[guid]::NewGuid().ToString('N'))
        $original=Join-Path $scratch 'accepted-v15'
        if (Test-Path -LiteralPath $scratch) { throw 'Refusing existing stage.' }
        $null=[IO.Directory]::CreateDirectory($original)
        Real $original
        foreach($e in $archive.Entries) {
            if ($e.FullName -cnotmatch '^[A-Za-z0-9_.-]+$' -or $e.FullName -in @('.','..')) {throw 'Unexpected baseline layout.'}
            $s=$e.Open()
            try { $out=[IO.File]::Open((Join-Path $original $e.FullName),'CreateNew','Write','None'); try {$s.CopyTo($out)}finally{$out.Dispose()} } finally {$s.Dispose()}
        }
    } finally { $archive.Dispose() }
    Write-Host "New isolated stage: $scratch"
    $v15=Join-Path $original 'Start-NexoraV15PhysicalQA.ps1'
    if ($Mode -notin @('ActiveRuntime','Scanner')) {
        # The original accepted dispatcher and all its files remain byte-for-byte unchanged.
        & $v15 -RunSafe:$RunSafe -ConfirmRuntimeSoak:$ConfirmRuntimeSoak
        return
    }
    . (Join-Path $original 'NexoraPhysicalPackage.ps1')
    $pin=Read-PhysicalRunnerPin (Join-Path $original 'EXPECTED_BUILD.json')
    Test-NexoraPhysicalOuterFiles -Root $original -Pin $pin
    $runtime=Join-Path $scratch 'v15-redistributables'
    $req=@(Get-Content -LiteralPath (Join-Path $original 'RUNNER_REQUIRED.txt') -Encoding ascii)
    $null=Test-NexoraPhysicalRunnerArchive -Zip (Join-Path $original 'NEXORA_Interactive_QA_Runner_V8.zip') -Pin $pin -Required $req -Stage $runtime
    . (Join-Path $runtime 'Invoke-NexoraQaChild.ps1')
    $envOld=@{}
    foreach ($item in Get-ChildItem Env:) {
        if ($item.Name -match '^(DOTNET_|CORECLR_|COR_|COMPLUS_)' -or $item.Name -in @('NEXORA_V15_SCAN_BENCH','NEXORA_V16_LARGE_FIXTURE')) {
            $envOld[$item.Name]=$item.Value
            [Environment]::SetEnvironmentVariable($item.Name,$null)
        }
    }
    try {
        $env:DOTNET_ROOT=$runtime;$env:DOTNET_ROOT_X64=$runtime;$env:DOTNET_MULTILEVEL_LOOKUP='0';$env:DOTNET_CLI_TELEMETRY_OPTOUT='1'
        $dotnet=Join-Path $runtime 'dotnet.exe'
        $pre=Invoke-NexoraQaChild -File $dotnet -Arguments @('--list-runtimes') -TimeoutMilliseconds 15000
        if ($pre.status -cne 'EXITED' -or $pre.exitCode -ne 0) {throw 'Portable runtime preflight failed.'}
        foreach ($fx in @('Microsoft.NETCore.App','Microsoft.WindowsDesktop.App')) {
            if (($pre.stdout -split '\r?\n') -cnotcontains "$fx 10.0.15 [$(Join-Path (Join-Path $runtime 'shared') $fx)]") { throw 'Runtime did not resolve from package.' }
        }
        $app=Join-Path $PSScriptRoot 'candidate/Nexora.dll'
        $scenarioArg=if($Mode -eq 'Scanner'){'--qa-native-v11-portable'}else{'--qa-native-v16-active-runtime'}
        $result=Invoke-NexoraQaChild -File $dotnet -Arguments @($app,$scenarioArg) -TimeoutMilliseconds 120000 -CaptureProcessIdentity
    } finally {
        foreach ($k in @('DOTNET_ROOT','DOTNET_ROOT_X64','DOTNET_MULTILEVEL_LOOKUP','DOTNET_CLI_TELEMETRY_OPTOUT')) { [Environment]::SetEnvironmentVariable($k,$null) }
        foreach ($k in $envOld.Keys) { [Environment]::SetEnvironmentVariable($k,$envOld[$k]) }
    }
    $label=if($Mode -eq 'Scanner'){'scanner'}else{'active-runtime'}
    $outcome=Join-Path $scratch ($label+'-raw.json'); $result | ConvertTo-Json -Depth 15 | Set-Content -LiteralPath $outcome -Encoding UTF8
    if ($result.status -cne 'EXITED' -or $result.exitCode -ne 0 -or $result.stderr.Trim()) { throw "Incomplete run; see $outcome" }
    if ($Mode -eq 'Scanner') {
        $lines=@($result.stdout -split '\r?\n')
        foreach ($marker in @('NEXORA streaming scanner proof: recursive small batches, managed cancellation, and repeat after close.',
            'NEXORA Care V16: full normalized MSI and application dump plans agree; malformed, fresh, unrelated leaves preserved.')) {
            if (@($lines | Where-Object { $_ -ceq $marker }).Count -ne 1) {throw 'Exact V16 isolated scanner evidence missing.'}
        }
        [ordered]@{scope='OWNED_SCANNER_ONLY';source=$identity.commit;tree=$identity.tree;studioPid=$result.processId;largeBenchmark='NOT_RUN';physicalAcceptance=$false} |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $scratch 'scanner-verdict.json') -Encoding UTF8
        Write-Host "V16 isolated scanner scenario passed; raw evidence: $outcome. No real user files tested."
        return
    }
    $transcript=Join-Path $scratch 'active-runtime-transcript.json'
    [IO.File]::WriteAllText($transcript,$result.stdout.Trim(),[Text.UTF8Encoding]::new($false))
    $verdict=& (Join-Path $PSScriptRoot 'Read-NexoraRuntimeV16Active.ps1') -InputPath $transcript -ExpectedStudioPid $result.processId
    $verdict['buildCommit']=$identity.commit; $verdict['buildTree']=$identity.tree; $verdict['v15BaselineSha256']=$outer
    $verdict | ConvertTo-Json -Depth 10 | Set-Content -LiteralPath (Join-Path $scratch 'active-runtime-verdict.json') -Encoding UTF8
    Write-Host "V16 selected active Runtime scenario passed; raw evidence: $outcome. This is not full physical acceptance."
} finally { foreach ($s in $pins) {$s.Dispose()} }
