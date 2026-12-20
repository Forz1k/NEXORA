# The caller separately verifies the outer delivery SHA before trusting this script.
# Compatible with Windows PowerShell 5.1; no installation or third-party module required.
function Get-PhysicalStreamSha([IO.Stream]$Stream) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash($Stream)).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Assert-PhysicalRealPath([string]$Path) {
    $item = Get-Item -LiteralPath $Path -Force
    while ($null -ne $item) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse paths are not accepted.' }
        $item = if ($item -is [IO.DirectoryInfo]) { $item.Parent } else { $item.Directory }
    }
}

function Assert-PhysicalZipName([string]$Name) {
    if ($Name.Length -gt 220 -or $Name -cnotmatch '^[A-Za-z0-9._ -]+(?:/[A-Za-z0-9._ -]+)*$') { throw 'Unsafe ZIP path.' }
    foreach ($part in $Name.Split('/')) {
        if ($part.Length -gt 100 -or $part.EndsWith('.') -or $part.EndsWith(' ') -or
            $part -match '^(CON|PRN|AUX|NUL|COM[0-9]|LPT[0-9]) *(?:[.]|$)') { throw 'Unsafe ZIP path segment.' }
    }
}

function Read-PhysicalSmallZipEntry($Entry,[int]$Limit) {
    if ($null -eq $Entry -or $Entry.Length -le 0 -or $Entry.Length -gt $Limit) { throw 'Missing or oversized ZIP metadata.' }
    $stream = $Entry.Open()
    try {
        $raw = [byte[]]::new([int]$Entry.Length)
        $offset = 0
        while ($offset -lt $raw.Length) {
            $count = $stream.Read($raw,$offset,$raw.Length-$offset)
            if (!$count) { throw 'Truncated ZIP metadata.' }
            $offset += $count
        }
        if ($stream.ReadByte() -ne -1) { throw 'ZIP metadata size mismatch.' }
        return $raw
    } finally { $stream.Dispose() }
}

function Read-PhysicalRunnerPin([string]$Path) {
    Assert-PhysicalRealPath $Path
    $info = Get-Item -LiteralPath $Path -Force
    if ($info.PSIsContainer -or $info.Length -gt 4096) { throw 'Invalid package receipt file.' }
    $pin = [IO.File]::ReadAllText($info.FullName) | ConvertFrom-Json
    if ($pin.schema -cne 'nexora.physical.qa.v15' -or
        $pin.sourceCommit -cnotmatch '^[a-f0-9]{40}$' -or $pin.sourceTree -cnotmatch '^[a-f0-9]{40}$' -or
        $pin.runnerZipSha256 -cnotmatch '^[a-f0-9]{64}$' -or $pin.runnerManifestSha256 -cnotmatch '^[a-f0-9]{64}$' -or
        $pin.runnerEdition -ne 8 -or ($pin.runnerBytes -isnot [int] -and $pin.runnerBytes -isnot [long]) -or
        $pin.runnerBytes -le 0 -or $pin.runnerBytes -gt 768MB) { throw 'Invalid exact Runner build receipt.' }
    return $pin
}

function Test-NexoraPhysicalRunnerArchive {
    param([Parameter(Mandatory)][string]$Zip,[Parameter(Mandatory)]$Pin,
          [Parameter(Mandatory)][string[]]$Required,[string]$Stage)
    Add-Type -AssemblyName System.IO.Compression
    Assert-PhysicalRealPath $Zip
    $zipInfo = Get-Item -LiteralPath $Zip -Force
    if ($zipInfo.PSIsContainer) { throw 'Runner ZIP must be a regular file.' }
    # Keep one read-only handle denying write/delete until verification and staging
    # are done. Rewind it instead of reopening a potentially replaced ZIP path.
    $source = [IO.File]::Open($zipInfo.FullName,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
    try {
        if ($source.Length -ne $Pin.runnerBytes -or (Get-PhysicalStreamSha $source) -cne $Pin.runnerZipSha256) {
            throw 'Untouched Runner ZIP failed its size/SHA-256 pin; nothing extracted or launched.'
        }
        $source.Position = 0
        $archive = [IO.Compression.ZipArchive]::new($source,[IO.Compression.ZipArchiveMode]::Read,$true)
        try {
            if ($archive.Entries.Count -lt 2 -or $archive.Entries.Count -gt 4096) { throw 'Unexpected Runner ZIP entry count.' }
            $entries = [Collections.Generic.Dictionary[string,object]]::new([StringComparer]::OrdinalIgnoreCase)
            $directories = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
            $total = 0L
            foreach ($entry in $archive.Entries) {
                $name = $entry.FullName
                Assert-PhysicalZipName $name
                # Never ask either ZIP library or Explorer to materialize attributes or paths.
                # On older runtimes without ExternalAttributes, CreateNew below still produces only regular files.
                $attributes = $entry.PSObject.Properties['ExternalAttributes']
                if ($null -ne $attributes) {
                    $mode = ($attributes.Value -shr 16) -band 0xf000
                    if (($mode -ne 0 -and $mode -ne 0x8000) -or ($attributes.Value -band 0x410)) { throw 'Non-regular ZIP entry.' }
                }
                if ($entries.ContainsKey($name)) { throw 'Duplicate or case-conflicting ZIP entry.' }
                $total += $entry.Length
                if ($entry.Length -le 0 -or $entry.Length -gt 256MB -or $total -gt 1GB) { throw 'Runner ZIP exceeds the allowed unpacked sizes.' }
                $entries.Add($name,$entry)
                for ($i=$name.IndexOf('/'); $i -ge 0; $i=$name.IndexOf('/',$i+1)) {
                    $prefix = $name.Substring(0,$i)
                    if ($directories.ContainsKey($prefix) -and $directories[$prefix] -cne $prefix) { throw 'Conflicting ZIP directory casing.' }
                    $directories[$prefix] = $prefix
                }
            }
            foreach ($directory in $directories.Keys) {
                if ($entries.ContainsKey($directory)) { throw 'ZIP file/directory collision.' }
            }
            if (!$entries.ContainsKey('SHA256SUMS.txt') -or $entries['SHA256SUMS.txt'].FullName -cne 'SHA256SUMS.txt') { throw 'Exact Runner manifest missing.' }
            [byte[]]$manifestBytes = Read-PhysicalSmallZipEntry $entries['SHA256SUMS.txt'] 524288
            $manifestStream = [IO.MemoryStream]::new($manifestBytes)
            try {
                if ((Get-PhysicalStreamSha $manifestStream) -cne $Pin.runnerManifestSha256) { throw 'Runner manifest does not match the delivery pin.' }
            } finally { $manifestStream.Dispose() }
            $manifest = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::OrdinalIgnoreCase)
            $decoder = [Text.UTF8Encoding]::new($false,$true)
            foreach ($line in $decoder.GetString($manifestBytes).TrimEnd([char]10).Split([char]10)) {
                if ($line -cnotmatch '^([a-f0-9]{64})  (.+)$') { throw 'Malformed Runner manifest entry.' }
                $hash=$Matches[1]; $name=$Matches[2]
                Assert-PhysicalZipName $name
                if ($name -ieq 'SHA256SUMS.txt' -or $manifest.ContainsKey($name) -or !$entries.ContainsKey($name) -or
                    $entries[$name].FullName -cne $name) { throw 'Runner ZIP and manifest must contain exactly the same files.' }
                $manifest.Add($name,$hash)
            }
            if ($manifest.Count+1 -ne $entries.Count) { throw 'Runner ZIP has an unlisted entry.' }
            foreach ($name in $Required) {
                if (!$manifest.ContainsKey($name) -or $entries[$name].FullName -cne $name) { throw "Required portable dependency is missing: $name" }
            }
            foreach ($name in $manifest.Keys) {
                $stream = $entries[$name].Open()
                try { if ((Get-PhysicalStreamSha $stream) -cne $manifest[$name]) { throw "Runner entry hash mismatch: $name" } }
                finally { $stream.Dispose() }
            }
            foreach ($stamp in @(@('BUILD_SOURCE.txt',$Pin.sourceCommit),@('BUILD_TREE.txt',$Pin.sourceTree),@('RUNNER_EDITION.txt',[string]$Pin.runnerEdition))) {
                [byte[]]$raw = Read-PhysicalSmallZipEntry $entries[$stamp[0]] 64
                if ($decoder.GetString($raw).Trim() -cne $stamp[1]) { throw 'Exact Runner source, tree or edition mismatch.' }
            }
            if ($Stage) {
                if (Test-Path -LiteralPath $Stage) { throw 'Use a fresh staging directory, not an existing extraction.' }
                $parent = Split-Path -LiteralPath $Stage
                Assert-PhysicalRealPath $parent
                $null = [IO.Directory]::CreateDirectory($Stage)
                foreach ($name in $entries.Keys) {
                    $target = Join-Path $Stage $name
                    $dir = Split-Path -LiteralPath $target
                    $null = [IO.Directory]::CreateDirectory($dir)
                    Assert-PhysicalRealPath $dir
                    $input = $entries[$name].Open()
                    try {
                        $file = [IO.File]::Open($target,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
                        try { $input.CopyTo($file); $file.Flush($true) }
                        finally { $file.Dispose() }
                    } finally { $input.Dispose() }
                }
                $found = 0
                foreach ($file in Get-ChildItem -LiteralPath $Stage -File -Recurse -Force) {
                    Assert-PhysicalRealPath $file.FullName
                    $name = $file.FullName.Substring($Stage.Length+1).Replace([char]92,[char]47)
                    $expected = if ($name -ceq 'SHA256SUMS.txt') { $Pin.runnerManifestSha256 }
                                elseif ($manifest.ContainsKey($name) -and $entries[$name].FullName -ceq $name) { $manifest[$name] }
                                else { throw 'Unlisted staged file.' }
                    $stream = [IO.File]::OpenRead($file.FullName)
                    try { if ((Get-PhysicalStreamSha $stream) -cne $expected) { throw "Staged file hash mismatch: $name" } }
                    finally { $stream.Dispose() }
                    $found++
                }
                if ($found -ne $entries.Count) { throw 'Staged copy is incomplete.' }
            }
            return [pscustomobject]@{ files=$manifest.Count; bytes=$total; source=$Pin.sourceCommit
                tree=$Pin.sourceTree; inner_sha256=$Pin.runnerZipSha256; manifest_sha256=$Pin.runnerManifestSha256 }
        } finally { $archive.Dispose() }
    } finally { $source.Dispose() }
}

function Get-NexoraPhysicalScenarioResult {
    param([string]$Report,[string]$Scenario,$Pin,[int]$ExitCode,[DateTimeOffset]$NotBefore,[DateTimeOffset]$NotAfter)
    if (!(Test-Path -LiteralPath $Report -PathType Leaf)) {
        return [pscustomobject]@{status='INCOMPLETE'; reason='No final Runner report.'}
    }
    try {
        Assert-PhysicalRealPath $Report
        $file = Get-Item -LiteralPath $Report -Force
        if ($file.Length -le 0 -or $file.Length -gt 2MB) { throw 'Invalid Runner report length.' }
        $r = [IO.File]::ReadAllText($file.FullName) | ConvertFrom-Json
        $rows = @($r.results)
        if ($r.schema -cne 'nexora.portable.suite.v5' -or $r.runner_edition -ne $Pin.runnerEdition -or
            $r.scenario -cne $Scenario -or $r.source_commit -cne $Pin.sourceCommit -or $r.source_tree -cne $Pin.sourceTree -or
            $r.package_manifest_sha256 -cne $Pin.runnerManifestSha256 -or $rows.Count -ne 1 -or $rows[0].scenario -cne $Scenario) {
            throw 'Runner report schema, source identity or selected scenario mismatch.'
        }
        # PS 7.5 ConvertFrom-Json may already return a DateTime; accept the actual
        # instant consistently on inbox PowerShell and on PowerShell Core.
        $started = [DateTimeOffset]$r.started_at
        $ended = [DateTimeOffset]$r.ended_at
        if ($started -lt $NotBefore -or $ended -lt $started -or $ended -gt $NotAfter) { throw 'Stale or inconsistent Runner report times.' }

        if ($ExitCode -eq 0 -and $r.outcome -ceq 'PASS' -and $rows[0].status -ceq 'PASS' -and $null -ne $rows[0].evidence) {
            if ($Scenario -ceq 'native-runtime-soak') {
                $soak = $rows[0].evidence
                $verified = $soak.independent_verification
                if ($soak.raw -cne 'native-runtime-v14-soak.jsonl' -or
                    $verified.status -cne 'PASS' -or $verified.hour_completed -isnot [bool] -or !$verified.hour_completed -or
                    $verified.host_exit_verified -isnot [bool] -or !$verified.host_exit_verified -or
                    $verified.coverage_ms -lt 3600000 -or $verified.reconnects -lt 30 -or $verified.samples -lt 288) {
                    throw 'No completed independently validated one-hour runtime coverage.'
                }
            }
            return [pscustomobject]@{status='PASS'; reason=$null}
        }
        if ($ExitCode -eq 3 -and $r.outcome -ceq 'INCOMPLETE' -and $rows[0].status -ceq 'NOT_RUN') {
            return [pscustomobject]@{status='NOT_RUN'; reason=$rows[0].reason}
        }
        if ($ExitCode -eq 1 -and $r.outcome -ceq 'FAIL' -and $rows[0].status -cin @('FAIL','TIMEOUT','OUTPUT_LIMIT')) {
            return [pscustomobject]@{status='FAILED'; reason=$rows[0].reason}
        }
        throw 'Runner exit code and report status disagree.'
    } catch { return [pscustomobject]@{status='INVALID_EVIDENCE'; reason=$_.Exception.Message} }
}

function Test-NexoraPhysicalOuterFiles([string]$Root,$Pin) {
    $manifestPath=Join-Path $Root 'SHA256SUMS.txt'
    Assert-PhysicalRealPath $manifestPath
    $info=Get-Item -LiteralPath $manifestPath -Force
    if ($info.PSIsContainer -or $info.Length -le 0 -or $info.Length -gt 4096) { throw 'Invalid outer file manifest.' }
    $required=@('Start-NexoraV15PhysicalQA.ps1','NexoraPhysicalPackage.ps1','RUNNER_REQUIRED.txt','README.md','EXPECTED_BUILD.json',
        'NEXORA_Interactive_QA_Runner_V8.zip')
    $optional=$Pin.PSObject.Properties['cleanupFixtureSha256']
    if ($null -ne $optional) {
        if ($optional.Value -cnotmatch '^[a-f0-9]{64}$') { throw 'Malformed optional cleanup fixture SHA.' }
        $required += @('nexora-cleanup-owned-qa.exe','BUILD_PROVENANCE.json')
    }
    $hashes=[Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    foreach ($line in Get-Content -LiteralPath $manifestPath -Encoding ascii) {
        if ($line -cnotmatch '^([a-f0-9]{64})  ([A-Za-z0-9_.-]+)$' -or
            $Matches[2] -cnotin $required -or $hashes.ContainsKey($Matches[2])) { throw 'Unexpected outer manifest entry.' }
        $hashes.Add($Matches[2],$Matches[1])
    }
    if ($hashes.Count -ne $required.Count) { throw 'Outer package is missing files.' }
    foreach ($entry in Get-ChildItem -LiteralPath $Root -Force) {
        if ($entry.PSIsContainer -or ($entry.Name -cne 'SHA256SUMS.txt' -and !$hashes.ContainsKey($entry.Name))) {
            throw 'Unexpected content in prepared kit. Use a fresh extraction of only the outer ZIP.'
        }
    }
    foreach ($name in $required) {
        $path=Join-Path $Root $name
        Assert-PhysicalRealPath $path
        if ($name -ceq 'NEXORA_Interactive_QA_Runner_V8.zip') {
            # Verified through the original held handle by Test-NexoraPhysicalRunnerArchive.
            if ($hashes[$name] -cne $Pin.runnerZipSha256) { throw 'Outer and inner ZIP pins disagree.' }
            continue
        }
        if ($name -ceq 'nexora-cleanup-owned-qa.exe' -and $hashes[$name] -cne $optional.Value) { throw 'Native fixture pin disagrees.' }
        $stream=[IO.File]::OpenRead($path)
        try { if ((Get-PhysicalStreamSha $stream) -cne $hashes[$name]) { throw "Outer file hash mismatch: $name" } }
        finally { $stream.Dispose() }
    }
}

# Export bounded evidence produced by this run, not the staged programs or the
# user's files. Do not recurse into unknown names (nor cross a linked directory).
function Export-NexoraPhysicalEvidence([string]$Root) {
    Add-Type -AssemblyName System.IO.Compression
    Assert-PhysicalRealPath $Root
    $final=Join-Path $Root 'NEXORA_Physical_QA_V15_Results.zip'
    $temp=Join-Path $Root ('evidence-' + [Guid]::NewGuid().ToString('N') + '.tmp')
    $output=[IO.File]::Open($temp,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
    [long]$bytes=0
    [int]$count=0
    try {
        $archive=[IO.Compression.ZipArchive]::new($output,[IO.Compression.ZipArchiveMode]::Create,$true)
        try {
            $stack=[Collections.Generic.Stack[object]]::new()
            $stack.Push(@{path=$Root; name=''; depth=0})
            while($stack.Count) {
                $base=$stack.Pop()
                foreach($item in Get-ChildItem -LiteralPath $base.path -Force) {
                    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { continue }
                    $label=$base.name + $item.Name
                    if ($item.PSIsContainer) {
                        if (($base.depth -eq 0 -and $item.Name -cmatch '^NEXORA-QA-V5-[0-9a-f]{32}$') -or
                            ($base.depth -eq 1 -and $item.Name -cmatch '^NEXORA-V14-runtime-[0-9a-f]{32}$')) {
                            Assert-PhysicalRealPath $item.FullName
                            $stack.Push(@{path=$item.FullName;name=$label+'/';depth=$base.depth+1})
                        }
                        continue
                    }
                    if ($item.Name -cnotmatch '^[A-Za-z0-9._-]{1,160}\.(?:txt|json|jsonl|ndjson|tsv|csv)$') { continue }
                    Assert-PhysicalRealPath $item.FullName
                    $input=[IO.File]::Open($item.FullName,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::Read)
                    try {
                        $count++
                        $bytes+=$input.Length
                        if ($count -gt 1024 -or $bytes -gt 128MB) { throw 'Evidence archive limit exceeded; uncompressed logs retained.' }
                        $entry=$archive.CreateEntry($label,[IO.Compression.CompressionLevel]::Optimal)
                        $destination=$entry.Open()
                        try { $input.CopyTo($destination) } finally { $destination.Dispose() }
                    } finally { $input.Dispose() }
                }
            }
        } finally { $archive.Dispose() }
    } catch {
        $output.Dispose()
        [IO.File]::Delete($temp)
        throw
    } finally { $output.Dispose() }
    [IO.File]::Move($temp,$final)
    return $final
}
