$ErrorActionPreference = 'Stop'
if ($env:GITHUB_ACTIONS -cne 'true' -or $env:RUNNER_ENVIRONMENT -cne 'github-hosted' -or $env:RUNNER_OS -cne 'Windows' -or
    $env:GITHUB_REPOSITORY -cne 'Forz1k/NEXORA' -or $env:GITHUB_EVENT_NAME -cne 'push' -or $env:NEXORA_ISOLATED_CLIPBOARD_QA -cne '1' -or
    $env:GITHUB_SHA -cnotmatch '^[0-9a-fA-F]{40}$' -or $env:GITHUB_REF -cnotin @('refs/heads/feature/island-clipboard-foundation','refs/heads/feature/island-clipboard-ui-v1','refs/heads/feature/island-clipboard-copy-v1','refs/heads/integration/dynamic-island-2-p4-p5','refs/heads/integration/dynamic-island-2-p4-p5-toast-qa','refs/heads/design/island-3-1-2-clipboard-toast','refs/heads/design/island-3-1-2-living-glass','refs/heads/design/island-3-1-3-art-qa','refs/heads/design/island-3-1-4-premium-motion-living-glass','refs/heads/design/island-3-1-5-motion-composition-final-art','refs/heads/design/island-3-1-6-final-readiness','refs/heads/design/island-3-1-7-visual-perfection','refs/heads/design/island-3-1-8-visual-performance')){
    throw 'Synthetic clipboard fixture requires the exact owned hosted Windows push context'
}
$base = Join-Path $env:RUNNER_TEMP ('NexoraClipboardPackageQA-' + [Guid]::NewGuid().ToString('N'))
$root = Join-Path $base 'package'
New-Item -ItemType Directory -Path (Join-Path $root 'native-runtime') -Force | Out-Null
$fixture = Join-Path $base 'fixture.exe'
rustc --edition=2024 native/crates/nexora-host/src/clipboard_package_probe_qa.rs -o $fixture
if ($LASTEXITCODE -ne 0) { throw 'synthetic package fixture compilation failed' }
Copy-Item $fixture (Join-Path $root 'Nexora.exe')
Copy-Item $fixture (Join-Path $root 'native-runtime/nexora-host.exe')
$baseFiles = @('Nexora.exe','Nexora.dll','Nexora.Core.dll','Nexora.deps.json','Nexora.runtimeconfig.json')
$leaves = @('hostfxr.dll','hostpolicy.dll','coreclr.dll','PresentationFramework.dll','native-runtime/nexora-host.exe')
foreach ($name in ($baseFiles + $leaves)) {
    $file = Join-Path $root $name
    if (-not (Test-Path $file)) { [IO.File]::WriteAllBytes($file, [byte[]](20,21,22)) }
}
[Array]::Sort($leaves,[StringComparer]::Ordinal)
$rows = @('NEXORA-APP-LOCAL-V1')
foreach ($name in $leaves) {
    $hex = (Get-FileHash -Algorithm SHA256 (Join-Path $root $name)).Hash.ToLowerInvariant()
    $rows += "$hex  $name"
}
$manifest = Join-Path $root 'nexora-app-local.sha256'
[IO.File]::WriteAllText($manifest, (($rows -join "`n")+"`n"), [Text.UTF8Encoding]::new($false))
$identityBytes = [Collections.Generic.List[byte]]::new()
foreach ($name in ($baseFiles + @('nexora-app-local.sha256'))) {
    $hex = (Get-FileHash -Algorithm SHA256 (Join-Path $root $name)).Hash
    $identityBytes.AddRange([Convert]::FromHexString($hex))
}
$identity = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($identityBytes.ToArray())).ToLowerInvariant()
& (Join-Path $root 'Nexora.exe') --fixture-package-parent $identity positive
if ($LASTEXITCODE -ne 0) { throw "positive package path failure $LASTEXITCODE" }
& (Join-Path $root 'Nexora.exe') --fixture-package-parent ('0' * 64) negative
if ($LASTEXITCODE -ne 0) { throw "wrong package identity not rejected $LASTEXITCODE" }
[IO.File]::WriteAllText((Join-Path $root 'unexpected-fixture.txt'),'synthetic extra')
& (Join-Path $root 'Nexora.exe') --fixture-package-parent $identity negative
if ($LASTEXITCODE -ne 0) { throw "open package tree not rejected $LASTEXITCODE" }
# Compile the actual native nexora-host crate with one test-only launcher.
# The real fixed --owned-clipboard-worker-v1 endpoint is unchanged between
# this QA build and regular builds (test-only launcher is cfg excluded).
$env:CARGO_TARGET_DIR = Join-Path $base 'real-target'
$oldRustFlags = $env:RUSTFLAGS
$env:RUSTFLAGS = '--cfg nexora_clipboard_hosted_qa'
cargo build --offline --manifest-path native/Cargo.toml -p nexora-host
if ($LASTEXITCODE -ne 0) { throw 'actual native host build failed' }
$env:RUSTFLAGS = $oldRustFlags
$nativeReal = Join-Path $env:CARGO_TARGET_DIR 'debug/nexora-host.exe'
$actualRoot = Join-Path $base 'actual-native-package'
New-Item -ItemType Directory -Path (Join-Path $actualRoot 'native-runtime') -Force | Out-Null
Copy-Item $fixture (Join-Path $actualRoot 'Nexora.exe')
Copy-Item $nativeReal (Join-Path $actualRoot 'native-runtime/nexora-host.exe')
foreach ($name in ($baseFiles + $leaves)) {
    $file = Join-Path $actualRoot $name
    if (-not (Test-Path $file)) { [IO.File]::WriteAllBytes($file, [byte[]](20,21,22)) }
}
$rows = @('NEXORA-APP-LOCAL-V1')
foreach ($name in $leaves) {
    $hex = (Get-FileHash -Algorithm SHA256 (Join-Path $actualRoot $name)).Hash.ToLowerInvariant()
    $rows += "$hex  $name"
}
[IO.File]::WriteAllText((Join-Path $actualRoot 'nexora-app-local.sha256'), (($rows -join "`n")+"`n"), [Text.UTF8Encoding]::new($false))
$identityBytes = [Collections.Generic.List[byte]]::new()
foreach ($name in ($baseFiles + @('nexora-app-local.sha256'))) {
    $hex = (Get-FileHash -Algorithm SHA256 (Join-Path $actualRoot $name)).Hash
    $identityBytes.AddRange([Convert]::FromHexString($hex))
}
$realIdentity = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($identityBytes.ToArray())).ToLowerInvariant()
& (Join-Path $actualRoot 'Nexora.exe') --fixture-real-worker-parent $realIdentity
if ($LASTEXITCODE -ne 0) { throw "actual native product worker path failure $LASTEXITCODE" }
Remove-Item -LiteralPath $base -Recurse -Force
