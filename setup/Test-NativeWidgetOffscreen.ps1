[CmdletBinding()]
param([string]$LogDirectory)
$ErrorActionPreference='Stop'
if (!$IsWindows -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or $env:RUNNER_OS -ne 'Windows') {
    throw 'Offscreen widget verification is an owned hosted Windows test.'
}
$root=Split-Path -Parent $PSScriptRoot
$manifest=Join-Path $root 'prototypes/native-widget/Cargo.toml'
$output=Join-Path (Split-Path -Parent $LogDirectory) 'native-widget-v13'
New-Item -ItemType Directory -Path $output | Out-Null
$scope=@{
    NEXORA_SOURCE_COMMIT=$env:NEXORA_SOURCE_COMMIT
    CARGO_TARGET_DIR=$env:CARGO_TARGET_DIR
    CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS=$env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS
}
function Require-WidgetTool([string]$Tool,[string[]]$Arguments) {
    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Tool failed with code $LASTEXITCODE." }
}
try {
    $env:NEXORA_SOURCE_COMMIT=(git -C $root rev-parse HEAD | Out-String).Trim()
    if ($LASTEXITCODE -or $env:NEXORA_SOURCE_COMMIT -cnotmatch '^[a-f0-9]{40}$') { throw 'Cannot identify widget source.' }
    $env:CARGO_TARGET_DIR=$output
    $env:CARGO_TARGET_X86_64_PC_WINDOWS_MSVC_RUSTFLAGS='-C target-feature=+crt-static'
    Require-WidgetTool rustup @('toolchain','install','1.100.1','--profile','minimal','--target','x86_64-pc-windows-msvc')
    Require-WidgetTool cargo @('+1.100.1','test','--manifest-path',$manifest,'--release','--locked','--offline','--target','x86_64-pc-windows-msvc')
    Require-WidgetTool cargo @('+1.100.1','build','--manifest-path',$manifest,'--release','--locked','--offline','--target','x86_64-pc-windows-msvc')
    $exe=Join-Path $output 'x86_64-pc-windows-msvc/release/nexora-native-widget-preview.exe'
    $raw=& $exe --self-test
    $status=$LASTEXITCODE
    $raw | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-widget-v13-offscreen.json') -Encoding utf8
    $proof=$raw | ConvertFrom-Json
    if ($status -ne 0 -or $proof.schema -cne 'nexora.widget-preview.v13' -or $proof.outcome -cne 'PASS' -or
        $proof.source -cne $env:NEXORA_SOURCE_COMMIT -or $proof.desktopAcceptance -ne $false -or
        $proof.scenario -cne 'gdi-offscreen-96-144' -or $proof.ram -cne 'MEASURED') {
        throw 'Offscreen widget proof is incomplete.'
    }
    $tree=(git -C $root rev-parse 'HEAD^{tree}' | Out-String).Trim()
    if ($LASTEXITCODE -or $tree -cnotmatch '^[a-f0-9]{40}$') { throw 'Cannot identify widget build tree.' }
    [ordered]@{
        testedCommit=$env:NEXORA_SOURCE_COMMIT; testedTree=$tree
        executableSha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash.ToLowerInvariant()
        offscreenOnly=$true; physicalAcceptance=$false
    } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LogDirectory 'native-widget-v13-provenance.json') -Encoding utf8
} finally {
    foreach ($k in $scope.Keys) { [Environment]::SetEnvironmentVariable($k,$scope[$k],'Process') }
}
