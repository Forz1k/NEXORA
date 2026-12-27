[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# A distinct direct-push, disposable, no-distribution product-binding gate.
# It must not be used as the private RC installer, app-local producer or migration test.
if (!$IsWindows -or ![Environment]::Is64BitProcess -or
    $env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or
    $env:RUNNER_OS -cne 'Windows' -or $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or
    $env:GITHUB_EVENT_NAME -cne 'push' -or
    $env:GITHUB_REF -cnotin @('refs/heads/feature/nexora-native-product-hosted','refs/heads/integration/intelligent-desktop-v43')) {
    throw 'Only the exact approved hosted Windows direct-push product-check branches are eligible.'
}
$event=Get-Content -LiteralPath $env:GITHUB_EVENT_PATH -Raw | ConvertFrom-Json
if ($event.repository.full_name -cne $env:GITHUB_REPOSITORY -or $event.ref -cne $env:GITHUB_REF -or
    $event.after -cne $env:GITHUB_SHA -or $event.deleted -ne $false) {throw 'Hosted push event identity differs.'}
foreach ($name in @('RUSTFLAGS','CARGO_ENCODED_RUSTFLAGS','CARGO_BUILD_RUSTFLAGS','CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS',
    'RUSTC','RUSTC_WRAPPER','RUSTC_WORKSPACE_WRAPPER','NEXORA_V15_SCAN_BENCH','NEXORA_V16_LARGE_FIXTURE','NEXORA_V18_APP_LOCAL_ARTIFACT')) {
    if ([Environment]::GetEnvironmentVariable($name)) {throw "Unexpected overriding build or research flag: $name"}
}
$root=Split-Path -Parent $PSScriptRoot
$identity=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $root
if ($identity.sourceCommit -cne $env:GITHUB_SHA -or $identity.testedCommit -cne $env:GITHUB_SHA -or
    $identity.sourceRelationship -cne 'direct-checkout' -or $identity.treesEquivalent -ne $true -or
    $identity.sourceTree -cne $identity.testedTree -or $identity.sourceTreeVerifiedByCheckout -ne $true) {
    throw 'Direct exact clean Git checkout required.'
}
$source=$identity.sourceCommit
$tree=$identity.sourceTree
. (Join-Path $PSScriptRoot 'native-pilot-bench/Invoke-NexoraQaChild.ps1')

function Invoke-VerifiedTool([string]$Tool,[string[]]$Argv) {
    & $Tool @Argv | Out-Host
    if ($LASTEXITCODE -ne 0) {throw "$Tool failed: $LASTEXITCODE"}
}
function Digest([string]$Path) {Get-NexoraQaSha256 $Path}
function RequirePlainDirectory([string]$Path) {
    if (![IO.Path]::IsPathFullyQualified($Path) -or $Path.StartsWith('\\')) {throw 'Fixed local directory required.'}
    $drive=[IO.DriveInfo]::new([IO.Path]::GetPathRoot($Path))
    if ($drive.DriveType -ne [IO.DriveType]::Fixed -or $drive.DriveFormat -cne 'NTFS') {throw 'Fixed NTFS required.'}
    for($part=[IO.DirectoryInfo]::new($Path);$null -ne $part;$part=$part.Parent) {
        if (!$part.Exists -or ($part.Attributes -band [IO.FileAttributes]::ReparsePoint)) {throw 'Plain existing directory required.'}
    }
}
function RequireVirginHostedState {
    # Query only fixed NEXORA registrations/path existence in this disposable job.
    # No list of other apps, profile contents, registry modifications, installer or startup changes.
    $local=[Environment]::GetFolderPath([Environment+SpecialFolder]::LocalApplicationData)
    $programs=[Environment]::GetFolderPath([Environment+SpecialFolder]::Programs)
    if (![IO.Path]::IsPathFullyQualified($local) -or ![IO.Path]::IsPathFullyQualified($programs)) {throw 'Unknown hosted account base.'}
    foreach ($path in @((Join-Path $local 'NEXORA'),(Join-Path $local 'Programs/NEXORA'),(Join-Path $programs 'NEXORA.lnk'),
        'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\NEXORA-Desktop-PerUser_is1')) {
        if (Test-Path -LiteralPath $path) {throw 'Existing or unexpected NEXORA installation/profile state.'}
    }
    $key=[Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Microsoft\Windows\CurrentVersion\Run')
    try {if ($null -ne $key -and $key.GetValueNames() -icontains 'NEXORA') {throw 'Unexpected NEXORA startup value.'}}
    finally {if ($null -ne $key) {$key.Dispose()}}
    if (@(Get-Process -Name Nexora,nexora-host -ErrorAction SilentlyContinue).Count) {throw 'Existing or remaining NEXORA process; no broad termination is allowed.'}
}
$temp=[IO.Path]::GetFullPath($env:RUNNER_TEMP)
RequirePlainDirectory $temp
$qaTemp=[IO.Path]::GetFullPath([IO.Path]::GetTempPath())
RequirePlainDirectory $qaTemp
function Assert-NoScannerFixtures {
    if (@(Get-ChildItem -LiteralPath $qaTemp -Force -Directory -Filter 'NEXORA-native-fixture-*').Count) {throw 'Existing or remaining owned read-only scanner scratch.'}
}
RequireVirginHostedState
Assert-NoScannerFixtures
$scratch=Join-Path $temp ('nexora-prod-v43-'+[Guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $scratch) {throw 'Expected unused hosted scratch.'}
[void](New-Item -ItemType Directory -Path $scratch)
$completed=$false
$cleaned=$false
$phase='source'
$results=[Collections.Generic.List[object]]::new()

function Get-PlainFileMap([string]$Directory) {
    RequirePlainDirectory $Directory
    $stack=[Collections.Generic.Stack[string]]::new();$stack.Push($Directory)
    $map=[ordered]@{};$entries=0
    while($stack.Count) {
        $current=$stack.Pop()
        foreach($item in Get-ChildItem -LiteralPath $current -Force) {
            $entries++
            if ($entries -gt 100000 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {throw 'Unexpected redirected or oversized scratch tree.'}
            if ($item.PSIsContainer) {$stack.Push($item.FullName)}
            else {
                $rel=[IO.Path]::GetRelativePath($Directory,$item.FullName).Replace('\','/')
                $map[$rel]=Digest $item.FullName
            }
        }
    }
    return $map
}
function RequireSameMap($expected,$actual) {
    if ($expected.Count -ne $actual.Count) {throw 'Framework-dependent Studio file set changed.'}
    foreach($key in $expected.Keys){if (!$actual.Contains($key) -or $actual[$key] -cne $expected[$key]){throw 'Framework-dependent Studio byte inventory changed.'}}
}
function AssertOwnedProcessesGone {
    # A fresh disposable account has no existing NEXORA children. Do not kill by
    # name. Invoke-NexoraQaChild owns its exact Process handle; NamedRuntime.Qa
    # owns its separately pinned Host and stops only that generation.
    if (@(Get-Process -Name Nexora,nexora-host -ErrorAction SilentlyContinue).Count){throw 'An owned QA process did not finish. Do not terminate an unrelated PID.'}
}
function RunOwned([string]$Name,[string]$Exe,[string[]]$Argv,[int]$Exit,[int]$TimeoutMs,
    [string[]]$RequiredLines=@(),[string]$ExpectedStderr='') {
    RequirePlainDirectory (Split-Path -Parent $Exe)
    if (!$Exe.StartsWith(($scratch+'\'),[StringComparison]::OrdinalIgnoreCase)) {throw 'Only the owned Studio copy may run.'}
    $r=Invoke-NexoraQaChild -File $Exe -Arguments $Argv -TimeoutMilliseconds $TimeoutMs -MaximumCharacters 65536 -CaptureProcessIdentity
    $stderr=([string]$r.stderr).Trim();$stdout=([string]$r.stdout).Trim()
    $lines=@($stdout -split '\r?\n')
    if ($r.status -cne 'EXITED' -or $r.exitCode -ne $Exit -or $r.processId -le 0 -or
        $r.processCreatedFileTime -cnotmatch '^[1-9][0-9]{1,18}$' -or $stderr -cne $ExpectedStderr) {
        Write-Host "Owned fixture $Name output: $stdout"
        Write-Host "Owned fixture $Name errors: $stderr"
        throw "Unexpected owned fixture $Name exit, stderr or process identity."
    }
    foreach($line in $RequiredLines){if ($lines -cnotcontains $line){throw "Missing exact product fixture receipt for $Name."}}
    if ($Exit -ne 0 -and $stdout.Length -ne 0) {throw 'Negative product fixture unexpectedly returned proof bytes.'}
    AssertOwnedProcessesGone
    Assert-NoScannerFixtures
    $results.Add([ordered]@{name=$Name;exit=$r.exitCode;elapsedMs=$r.elapsedMilliseconds;pid=$r.processId;
        creationFileTime=$r.processCreatedFileTime;stdout=$stdout;stderr=$stderr})
    Write-Output ("PRODUCT_FIXTURE="+($results[$results.Count-1]|ConvertTo-Json -Compress))
}
function Append-Owned([string]$Path) {
    if (!$Path.StartsWith(($negative+'\'),[StringComparison]::OrdinalIgnoreCase)) {throw 'Not a negative fixture path.'}
    $stream=[IO.File]::Open($Path,[IO.FileMode]::Append,[IO.FileAccess]::Write,[IO.FileShare]::None)
    try {$stream.WriteByte(0);$stream.Flush($true)} finally {$stream.Dispose()}
}
try {
    $phase='native-product'
    $ver='1.100.1';$targetTriple='x86_64-pc-windows-msvc'
    Invoke-VerifiedTool rustup @('toolchain','install',$ver,'--profile','minimal')
    Invoke-VerifiedTool rustup @('component','add','--toolchain',$ver,'rust-src')
    $compiler=(& rustc "+$ver" -Vv|Out-String)
    if ($LASTEXITCODE -ne 0 -or $compiler -notmatch '(?m)^release: 1\.100\.1\s*$' -or
        $compiler -notmatch '(?m)^host: x86_64-pc-windows-msvc\s*$') {throw 'Unexpected product Rust compiler.'}
    $sysroot=(& rustc "+$ver" --print sysroot|Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or ![IO.Path]::IsPathFullyQualified($sysroot)) {throw 'Unexpected compiler sysroot.'}
    $target=Join-Path $scratch 'cargo'
    $common=@('--manifest-path',(Join-Path $root 'native/Cargo.toml'),'--target-dir',$target,'--target',$targetTriple,
        '--release','--offline','--locked','--no-default-features','-p','nexora-host','-p','nexora-native-ffi')
    $priorFlags=$env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS
    try {
        $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS='-C target-feature=+crt-static'
        Invoke-VerifiedTool cargo (@("+$ver",'test')+$common)
        Invoke-VerifiedTool cargo (@("+$ver",'build')+$common)
    } finally {$env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS=$priorFlags}
    $hostExe=Join-Path $target "$targetTriple/release/nexora-host.exe"
    $ffi=Join-Path $target "$targetTriple/release/nexora_native_ffi.dll"
    $exportProof=(& python -B (Join-Path $PSScriptRoot 'verify_product_ffi.py') $ffi|Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $exportProof -cne 'PASS: x64 production DLL, 14 exact named direct exports, no owned-lab') {throw 'Production exports not verified.'}
    Write-Host $exportProof
    $notices=Join-Path $scratch 'notices'
    Invoke-VerifiedTool python @('-B',(Join-Path $PSScriptRoot 'stage_rust_notices.py'),$sysroot,$notices)
    $legal=Get-PlainFileMap $notices
    if ($legal.Count -ne 15){throw 'Pinned Rust legal inventory changed.'}
    $hostSha=Digest $hostExe;$ffiSha=Digest $ffi

    $phase='framework-dependent-product-binding'
    $sdk=(& dotnet --version|Out-String).Trim()
    if ($LASTEXITCODE -ne 0 -or $sdk -notmatch '^10\.\d+\.\d+$'){throw 'Stable .NET 10 SDK required.'}
    $studio=Join-Path $scratch 'studio'
    $app=Join-Path $root 'src/Nexora.App/Nexora.App.csproj'
    Invoke-VerifiedTool dotnet @('publish',$app,'-c','Release','-r','win-x64','--self-contained','false','--disable-build-servers','-m:1','-warnaserror',
        '-p:NexoraOwnedLabBuild=false','-p:PublishSingleFile=false','-p:DebugType=none','-p:DebugSymbols=false',
        "-p:SourceRevisionId=$source","-p:NexoraNativePilotFile=$ffi","-p:NexoraNativePilotSha256=$ffiSha",
        "-p:NexoraRuntimeHostFile=$hostExe","-p:NexoraRuntimeHostSha256=$hostSha",'-o',$studio)
    $exe=Join-Path $studio 'Nexora.exe'
    $studioFfi=Join-Path $studio 'native-pilot/nexora_native_ffi.dll'
    $studioHost=Join-Path $studio 'native-runtime/nexora-host.exe'
    if ((Digest $studioFfi) -cne $ffiSha -or (Digest $studioHost) -cne $hostSha){throw 'Managed build did not embed exact product files.'}
    foreach($leaf in @('nexora-app-local.sha256','coreclr.dll','hostfxr.dll')) {
        if (Test-Path -LiteralPath (Join-Path $studio $leaf)){throw 'Unexpected private app-local or self-contained payload.'}
    }
    $runtime=Get-Content -Raw -LiteralPath (Join-Path $studio 'Nexora.runtimeconfig.json') | ConvertFrom-Json
    if (($runtime.runtimeOptions.PSObject.Properties.Name -contains 'includedFrameworks') -or
        !(($runtime.runtimeOptions.PSObject.Properties.Name -contains 'framework') -or ($runtime.runtimeOptions.PSObject.Properties.Name -contains 'frameworks'))) {
        throw 'Expected framework-dependent diagnostic publish only.'
    }
    $original=Get-PlainFileMap $studio
    $scannerProof=@('NEXORA streaming scanner proof: recursive small batches, managed cancellation, and repeat after close.',
        'NEXORA V10 native Windows proof: ABI, diagnostics parity, read-only scan, memory, process and monotonic counters.',
        'NEXORA Care V16: full normalized MSI and application dump plans agree; malformed, fresh, unrelated leaves preserved.')
    $hostProof=@('NEXORA named Runtime V13 proof: authenticated local reconnect to same Host and bounded shutdown.')
    RunOwned 'product-read-only-ffi' $exe @('--qa-native-v10') 0 120000 $scannerProof
    RunOwned 'product-pinned-host' $exe @('--qa-native-v13-runtime') 0 30000 $hostProof
    RunOwned 'production-denies-owned-lab' $exe @('--qa-v19-owned-diagnostics','--confirm-two-generated-files') 2 10000

    $phase='tamper-missing-and-exact-restore'
    $negative=Join-Path $scratch 'negative'
    Copy-Item -LiteralPath $studio -Destination $negative -Recurse
    RequireSameMap $original (Get-PlainFileMap $negative)
    $badExe=Join-Path $negative 'Nexora.exe'
    $badDll=Join-Path $negative 'native-pilot/nexora_native_ffi.dll'
    $badHost=Join-Path $negative 'native-runtime/nexora-host.exe'
    Append-Owned $badDll
    if ((Digest $badDll) -ceq $ffiSha){throw 'Tamper fixture did not change bytes.'}
    RunOwned 'changed-dll-rejected' $badExe @('--qa-native-v10') 1 20000 @() 'InvalidDataException: Native DLL does not match the digest embedded at build.'
    [IO.File]::Copy($studioFfi,$badDll,$true)
    $held=$badDll+'.absent'
    [IO.File]::Move($badDll,$held)
    RunOwned 'missing-dll-rejected' $badExe @('--qa-native-v10') 1 20000 @() 'InvalidDataException: Native module path could not be pinned.'
    [IO.File]::Move($held,$badDll)
    Append-Owned $badHost
    if ((Digest $badHost) -ceq $hostSha){throw 'Host tamper fixture did not change bytes.'}
    RunOwned 'changed-host-rejected' $badExe @('--qa-native-v13-runtime') 1 20000 @() 'Named Rust Runtime fixture: InvalidDataException'
    [IO.File]::Copy($studioHost,$badHost,$true)
    $held=$badHost+'.absent'
    [IO.File]::Move($badHost,$held)
    RunOwned 'missing-host-rejected' $badExe @('--qa-native-v13-runtime') 1 20000 @() 'Named Rust Runtime fixture: InvalidDataException'
    [IO.File]::Move($held,$badHost)
    RequireSameMap $original (Get-PlainFileMap $negative)
    RunOwned 'restored-read-only-ffi' $badExe @('--qa-native-v10') 0 120000 $scannerProof
    RunOwned 'restored-pinned-host' $badExe @('--qa-native-v13-runtime') 0 30000 $hostProof
    RequireSameMap $original (Get-PlainFileMap $studio)
    RequireSameMap $original (Get-PlainFileMap $negative)
    RequireVirginHostedState
    Assert-NoScannerFixtures
    $exact=& (Join-Path $PSScriptRoot 'Get-NexoraSourceIdentity.ps1') -RepositoryRoot $root
    if($exact.testedTree -cne $tree -or $exact.testedCommit -cne $source){throw 'Source changed during verification.'}

    $receipt=[ordered]@{schema='nexora.native-product-disposable.v43';sourceCommit=$source;sourceTree=$tree;
        testedCommit=$identity.testedCommit;testedTree=$identity.testedTree;repositoryPrivate=$event.repository.private;
        compiler=$compiler.Trim();target=$targetTriple;crtStatic=$true;nativeFeatures=@();exports=14;
        rustNoticeCount=$legal.Count;rustNoticeDigests=$legal;dotnetSdk=$sdk;hostSha256=$hostSha;ffiSha256=$ffiSha;
        studioExeSha256=$original['Nexora.exe'];studioAssemblySha256=$original['Nexora.dll'];
        studioFileCount=$original.Count;frameworkDependent=$true;ownedLabEnabled=$false;
        productBindingRestored=$true;originalBytesUnchanged=$true;installerRegistrationAbsent=$true;
        startupAbsent=$true;profileAbsent=$true;ownedProcessesGone=$true;ownedReadOnlyFixturesGone=$true;
        privateRuntimeInstaller='NOT_RUN_PRIVATE_GUARD';installedSlotMigration='NOT_RUN_PRIVATE_GUARD';
        windowsClient='NOT_RUN';physicalAcceptance=$false;releaseApproved=$false;cases=$results}
    $completed=$true
}
catch {Write-Host "Native product phase $phase failed: $($_.Exception.Message)";throw}
finally {
    try {
        AssertOwnedProcessesGone
        Assert-NoScannerFixtures
        if(Test-Path -LiteralPath $scratch) {
            # Scan attributes only; don't hash multi-GB Cargo intermediates here.
            RequirePlainDirectory $scratch
            $pending=[Collections.Generic.Stack[string]]::new();$pending.Push($scratch);$count=0
            while($pending.Count){foreach($item in Get-ChildItem -LiteralPath ($pending.Pop()) -Force){
                $count++;if($count -gt 100000 -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Scratch cleanup refused unexpected redirect or count.'}
                if($item.PSIsContainer){$pending.Push($item.FullName)}
            }}
            [IO.Directory]::Delete($scratch,$true)
        }
        if(Test-Path -LiteralPath $scratch){throw 'Scratch remains.'}
        $cleaned=$true
    } catch {Write-Host "Owned scratch cleanup not confirmed: $($_.Exception.Message)";if($completed){throw}}
}
if(!$completed -or !$cleaned){throw 'Incomplete product verification.'}
$receipt['scratchDeleted']=$true
$receipt['result']='HOSTED_NATIVE_PRODUCT_BINDING_PASSED'
Write-Output ("NEXORA_NATIVE_PRODUCT_RESULT="+($receipt|ConvertTo-Json -Depth 7 -Compress))
