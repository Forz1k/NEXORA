[CmdletBinding()]
param([ValidateSet('Verify','Stage')][string]$Mode='Verify',[switch]$ConfirmStage)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($ConfirmStage.IsPresent -ne ($Mode -ceq 'Stage')) {throw 'For staging only, specify both -Mode Stage and -ConfirmStage.'}
$base='NEXORA_Physical_QA_V16_Complete_Bundle.zip'
$pilot='NEXORA_V17_Programs.zip'
$names=@('BUILD_IDENTITY.json','README.md','NexoraPhysicalPackage.ps1','Start-NexoraV17PhysicalQA.ps1',$base,$pilot)
$old='1e0ef3aeac8d74046d4f8cc6ad9602cb4a25567158f10102b57509656fb3cca9'
function Assert-RealV17([string]$p) {
    $f=Get-Item -LiteralPath $p -Force
    while($null -ne $f) {
        if ($f.Attributes -band [IO.FileAttributes]::ReparsePoint) {throw 'Unexpected link in bundle path.'}
        $f=if($f -is [IO.DirectoryInfo]){$f.Parent}else{$f.Directory}
    }
}
Assert-RealV17 $PSScriptRoot
$all=@(Get-ChildItem -LiteralPath $PSScriptRoot -Force)
if ($all.Count -ne $names.Count+1) {throw 'Unexpected extraction count. Use a fresh directory.'}
foreach ($f in $all) {
    if ($f.PSIsContainer -or ($f.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        ($f.Name -cne 'SHA256SUMS.txt' -and $f.Name -cnotin $names)) {throw 'Unexpected outer member.'}
}
$locks=[Collections.Generic.List[IO.FileStream]]::new()
try {
    # Deny writes/removal until verification or staging is finished, including the script and helper.
    foreach($f in $all){$locks.Add([IO.File]::Open($f.FullName,'Open','Read','Read'))}
    $list=Get-Item -LiteralPath (Join-Path $PSScriptRoot 'SHA256SUMS.txt')
    if ($list.Length -le 0 -or $list.Length -gt 4096) {throw 'Invalid manifest size.'}
    $hash=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach($line in Get-Content -LiteralPath $list.FullName -Encoding ASCII) {
        if ($line -cnotmatch '^([0-9a-f]{64})  (.+)$' -or $Matches[2] -cnotin $names -or $hash.ContainsKey($Matches[2])) {throw 'Invalid outer manifest entry.'}
        $hash.Add($Matches[2],$Matches[1])
    }
    if ($hash.Count -ne $names.Count -or $hash[$base] -cne $old) {throw 'Incomplete manifest or changed baseline.'}
    foreach($l in $locks){
        if ([IO.Path]::GetFileName($l.Name) -ceq 'SHA256SUMS.txt'){continue}
        $alg=[Security.Cryptography.SHA256]::Create()
        try { $actual=[BitConverter]::ToString($alg.ComputeHash($l)).Replace('-','').ToLowerInvariant() }
        finally {$alg.Dispose()}
        if ($actual -cne $hash[[IO.Path]::GetFileName($l.Name)]) {throw 'Outer payload SHA mismatch.'}
    }
    $pin=Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'BUILD_IDENTITY.json') | ConvertFrom-Json
    if ($pin.schema -cne 'nexora.physical.qa.v17' -or $pin.runnerEdition -ne 17 -or
        $pin.sourceCommit -cnotmatch '^[0-9a-f]{40}$' -or $pin.sourceCommit -ceq 'eb995e8ba4c5a246ee0603e1430aa9b289e2b837' -or
        $pin.sourceTree -cnotmatch '^[0-9a-f]{40}$' -or $pin.sourceTree -ceq '666156d0f09f82ddebae976c403fe2640bf92011' -or $pin.v16Sha256 -cne $old -or
        $pin.v15Sha256 -cne '94117a6be47e94d339a41249a2af757c74202850ccd29a29e41783cae27838ac' -or
        $pin.baselineRunnerV8Sha256 -cne '013c7bec60ac2dafb45a45aa657a69dca27ec6caaafd8f9c3f53723774f0dc09' -or
        $pin.runnerZipSha256 -cne $hash[$pilot] -or $pin.runnerManifestSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $pin.physicalStatus -cne 'NOT_RUN' -or $pin.artifactSha256 -cnotmatch '^[0-9a-f]{64}$' -or $pin.run -le 0) {throw 'Wrong candidate identity.'}
    . (Join-Path $PSScriptRoot 'NexoraPhysicalPackage.ps1')
    $required=@('BUILD_PROVENANCE.json','native-pilot-proof.json','gui/MANIFEST.json','candidate/Nexora.exe','candidate/Nexora.Core.dll',
        'candidate/Nexora.dll','candidate/Nexora.deps.json','candidate/Nexora.runtimeconfig.json','candidate/native-runtime/nexora-host.exe','candidate/native-pilot/nexora_native_ffi.dll',
        'runtime/dotnet.exe','runtime/shared/Microsoft.NETCore.App/10.0.15/coreclr.dll','runtime/shared/Microsoft.WindowsDesktop.App/10.0.15/PresentationFramework.dll',
        'runtime/pm261.exe','runtime/PresentMon-LICENSE.txt','runtime/ThirdPartyNotices.txt','runtime/LICENSE.txt','gui/wpf/GuiResearchWpf.exe','gui/tauri/nexora-tauri-v14-research.exe','gui/egui/nexora-egui-v14-research.exe',
        'setup/physical-v17/Invoke-NexoraV16OwnedLab.ps1','setup/physical-v17/OwnedLabEvidence.ps1','setup/native-pilot-bench/Invoke-NexoraQaChild.ps1','setup/native-pilot-bench/Read-NexoraRuntimeV17Active.ps1','setup/Test-NexoraOwnedWebviewPreviewV17.ps1')
    $args17=@{Zip=(Join-Path $PSScriptRoot $pilot);Pin=$pin;Required=$required}
    $stage=$null
    if ($Mode -ceq 'Stage') {
        if ($env:OS -cne 'Windows_NT' -or ![Environment]::Is64BitProcess) {throw 'Staging requires x64 Windows.'}
        $self=[Security.Principal.WindowsIdentity]::GetCurrent()
        try { if (([Security.Principal.WindowsPrincipal]::new($self)).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {throw 'Use ordinary user rights.'} } finally {$self.Dispose()}
        $tmp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath());Assert-RealV17 $tmp
        $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($tmp))
        if ($drive.DriveType -ne 'Fixed' -or $drive.DriveFormat -cne 'NTFS' -or $drive.AvailableFreeSpace -lt 3GB) {throw 'Need local fixed NTFS with 3 GiB free.'}
        $stage=Join-Path $tmp ('NEXORA-V17-'+[guid]::NewGuid().ToString('N'))
        $args17['Stage']=$stage
    }
    $r=Test-NexoraPhysicalRunnerArchive @args17
    [pscustomobject]@{scope=$Mode;candidate='V17';commit=$pin.sourceCommit;tree=$pin.sourceTree;checkedPayloadFiles=$r.files;baselineV16Sha256=$old;
        programsSha256=$r.inner_sha256;binaryStarted=$false;physicalAcceptance=$false;stagedTo=$stage} | ConvertTo-Json
} finally {foreach($l in $locks){$l.Dispose()}}
