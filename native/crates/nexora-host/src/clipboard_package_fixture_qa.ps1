$ErrorActionPreference = 'Stop'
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
Remove-Item -LiteralPath $base -Recurse -Force
