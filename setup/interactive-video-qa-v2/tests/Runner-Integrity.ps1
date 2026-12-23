[CmdletBinding()]
param([string]$ScratchParent = [IO.Path]::GetTempPath())
$ErrorActionPreference='Stop'
$runnerDir=Split-Path -LiteralPath $PSScriptRoot
$launcher=Join-Path $runnerDir 'Run-Video-QA.ps1'
$digestHelper=Join-Path (Split-Path -LiteralPath $runnerDir) 'native-pilot-bench/Invoke-NexoraQaChild.ps1'
$root=Join-Path $ScratchParent ('NEXORA-hash-contract-' + [guid]::NewGuid().ToString('N'))
if (Test-Path -LiteralPath $root) { throw 'Fixture directory already exists.' }
$null=[IO.Directory]::CreateDirectory($root)

function Read-FunctionSource([string]$path,[string]$name) {
    $tokens=$null; $errors=$null
    $ast=[System.Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
    if ($errors.Count) { throw ($errors | Out-String) }
    $ast.Find({
        param($item)
        $item -is [System.Management.Automation.Language.FunctionDefinitionAst] -and $item.Name -eq $name
    },$true).Extent.Text
}

# These two copies exist because the bootstrap cannot load an unverified helper.
if ((Read-FunctionSource $launcher 'Get-NexoraQaSha256') -cne (Read-FunctionSource $digestHelper 'Get-NexoraQaSha256')) {
    throw 'Bootstrap and checked digest routine diverged.'
}
. $digestHelper
function Get-FileHash { throw 'Cmdlet deliberately unavailable in this contract check.' }

$files=@('BUILD_SOURCE.txt','dotnet.exe','Nexora.VideoQa.V3.dll','Nexora.VideoQa.V3.deps.json','Nexora.VideoQa.V3.runtimeconfig.json',
    'Nexora.dll','Nexora.Core.dll','1920x1080-30.mp4','1920x1080-60.mp4','2560x1440-30.mp4','2560x1440-60.mp4',
    'host/fxr/fixture.dll','shared/Microsoft.NETCore.App/fixture.dll','shared/Microsoft.WindowsDesktop.App/fixture.dll','Run-Video-QA.ps1')
$package=Join-Path $root ("package with spaces "+[char]0x0442+[char]0x0435+[char]0x0441+[char]0x0442)
$null=[IO.Directory]::CreateDirectory($package)
foreach ($f in $files) {
    $full=Join-Path $package $f
    $null=[IO.Directory]::CreateDirectory((Split-Path -LiteralPath $full))
    [IO.File]::WriteAllBytes($full,[byte[]]@(97,98,99))
}
$fixtureLauncher=Join-Path $package 'Run-Video-QA.ps1'
Copy-Item -LiteralPath $launcher -Destination $fixtureLauncher -Force
$hash=(Get-NexoraQaSha256 -LiteralPath (Join-Path $package 'dotnet.exe'))
if ($hash -cne 'ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad') {
    throw 'The SHA-256 known-answer check did not match.'
}

function Write-Evidence([string[]]$names) {
    $lines=$names | ForEach-Object { (Get-NexoraQaSha256 -LiteralPath (Join-Path $package $_))+'  '+$_ }
    [IO.File]::WriteAllLines((Join-Path $package 'SHA256SUMS.txt'),[string[]]$lines,[Text.UTF8Encoding]::new($false))
}
function Assert-IntegrityExit([int]$expected,[string]$diagnostic) {
    $output=( & $fixtureLauncher -Scenario integrity 2>&1 | Out-String )
    if ($LASTEXITCODE -ne $expected -or ($diagnostic -and $output -notmatch [regex]::Escape($diagnostic))) {
        throw "Unexpected integrity result ($LASTEXITCODE): $output"
    }
}

Write-Evidence $files
Assert-IntegrityExit 0 ''
# Keep the fixture payload non-executable; integrity must not dispatch dotnet.exe.
[IO.File]::WriteAllBytes((Join-Path $package 'dotnet.exe'),[byte[]]@(97,98,100))
Assert-IntegrityExit 2 'Hash mismatch: dotnet.exe'
[IO.File]::WriteAllBytes((Join-Path $package 'dotnet.exe'),[byte[]]@(97,98,99))
$extra=Join-Path $package 'unexpected.txt'
[IO.File]::WriteAllText($extra,'owned fixture')
Assert-IntegrityExit 2 'Unlisted file: unexpected.txt'
[IO.File]::Delete($extra)
Write-Evidence ($files | Where-Object { $_ -cne 'Nexora.dll' })
Assert-IntegrityExit 2 'Missing package file: Nexora.dll'
Write-Evidence ($files + 'RUN-VIDEO-QA.PS1' | ForEach-Object { if ($_ -ceq 'RUN-VIDEO-QA.PS1') {'Run-Video-QA.ps1'} else {$_} })
Assert-IntegrityExit 2 'Duplicate manifest entry.'
Write-Host 'PASS: SHA-256 known answer, dual bootstrap parity, valid manifest without Get-FileHash, and changed/missing/unlisted/duplicate package checks.'
Write-Host "Disposable contract fixtures retained in: $root"
