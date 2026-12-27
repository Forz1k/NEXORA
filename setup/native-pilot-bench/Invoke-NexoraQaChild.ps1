# Also used by the standalone validator script called by CI. Same routine as the Launcher bootstrap.
function Get-NexoraQaSha256 {
    param([Parameter(Mandatory)][string]$LiteralPath)
    $stream = [IO.File]::OpenRead($LiteralPath)
    try {
        $sha = [Security.Cryptography.SHA256]::Create()
        try {
            return [BitConverter]::ToString($sha.ComputeHash($stream)).Replace('-', '').ToLowerInvariant()
        } finally { $sha.Dispose() }
    } finally { $stream.Dispose() }
}

# Uses only Windows PowerShell 5.1 / .NET Framework APIs and starts no shell.
# Callers supply source-checked files in the portable package, not arbitrary terminal commands.
function ConvertTo-NexoraQaArgument {
    param([AllowEmptyString()][string]$Value)
    # The Windows command-line convention doubles backslashes before a literal quote
    # or the closing delimiter. No joining through cmd.exe or PowerShell is used.
    '"' + [regex]::Replace($Value, '(\\*)("|$)', {
        param($m)
        if ($m.Groups[2].Value -eq '"') {
            return ('\' * (2 * $m.Groups[1].Length + 1)) + '"'
        }
        return ('\' * (2 * $m.Groups[1].Length))
    }) + '"'
}

function Invoke-NexoraQaChild {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$File,
        [AllowEmptyCollection()][string[]]$Arguments = @(),
        [ValidateRange(1,900000)][int]$TimeoutMilliseconds = 15000,
        [ValidateRange(1024,262144)][int]$MaximumCharacters = 65536,
        [AllowEmptyCollection()][byte[]]$BinaryInput = @(),
        [switch]$BinaryOutput,
        [switch]$KeepStdinOpen,
        [switch]$CaptureProcessIdentity,
        [switch]$RequireSignaledExit,
        [string]$OwnedFixtureDirectory
    )
    if (![IO.Path]::IsPathRooted($File) -or ![IO.File]::Exists($File)) {
        throw 'A local, fully-qualified QA executable is required.'
    }
    if ($BinaryInput.Length -gt 1024) { throw 'QA stdin payload exceeds one bounded frame batch.' }
    $start = [Diagnostics.ProcessStartInfo]::new()
    $start.FileName = $File
    $start.Arguments = ($Arguments | ForEach-Object { ConvertTo-NexoraQaArgument $_ }) -join ' '
    if ($PSBoundParameters.ContainsKey('OwnedFixtureDirectory')) {
        # Only a caller-created, empty, local fixture directory may use this narrow lab mode.
        # Do not mutate the launching process environment or working directory.
        $fixture = Get-Item -LiteralPath $OwnedFixtureDirectory -Force
        if (!$fixture.PSIsContainer -or ($fixture.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            @(Get-ChildItem -LiteralPath $fixture.FullName -Force).Count) { throw 'Fixture directory is not empty and ordinary.' }
        $start.WorkingDirectory = $fixture.FullName
        $start.EnvironmentVariables.Clear()
        $start.EnvironmentVariables['SystemRoot'] = [Environment]::GetFolderPath('Windows')
        $start.EnvironmentVariables['WINDIR'] = $start.EnvironmentVariables['SystemRoot']
        $start.EnvironmentVariables['PATH'] = [Environment]::SystemDirectory
        $start.EnvironmentVariables['TEMP'] = $fixture.FullName
        $start.EnvironmentVariables['TMP'] = $fixture.FullName
    }
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = [Text.Encoding]::UTF8
    $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $process = [Diagnostics.Process]::new()
    $process.StartInfo = $start
    $owned = $false
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $status = 'TIMEOUT'
    $stdout = [Text.StringBuilder]::new()
    $stderr = [Text.StringBuilder]::new()
    $bytes = [IO.MemoryStream]::new()
    $exitCode = $null
    $ownedPid = $null
    $createdFileTime = $null
    $exitSignaled = $false
    try {
        $owned = $process.Start()
        if (!$owned) { throw 'Failed to start owned QA process.' }
        if ($CaptureProcessIdentity) {
            $ownedPid = $process.Id
            $createdFileTime = $process.StartTime.ToUniversalTime().ToFileTimeUtc().ToString([Globalization.CultureInfo]::InvariantCulture)
        }
        if ($BinaryInput.Length) {
            $process.StandardInput.BaseStream.Write($BinaryInput,0,$BinaryInput.Length)
            $process.StandardInput.BaseStream.Flush()
        }
        if (!$KeepStdinOpen) { $process.StandardInput.Close() }
        $readers = @($process.StandardOutput, $process.StandardError)
        $buffers = @([char[]]::new(2048), [char[]]::new(2048))
        $capture = @($stdout, $stderr)
        if ($BinaryOutput) {
            $readers[0] = $readers[0].BaseStream
            $buffers[0] = [byte[]]::new(2048)
            $capture[0] = $bytes
        }
        $reads = @($readers[0].ReadAsync($buffers[0],0,2048), $readers[1].ReadAsync($buffers[1],0,2048))
        $exhausted = $false
        while ($clock.ElapsedMilliseconds -lt $TimeoutMilliseconds) {
            for ($i = 0; $i -lt 2; $i++) {
                if ($null -eq $reads[$i] -or !$reads[$i].IsCompleted) { continue }
                $count = $reads[$i].GetAwaiter().GetResult()
                if ($capture[$i].Length + $count -gt $MaximumCharacters) {
                    $status = 'OUTPUT_LIMIT'
                    $exhausted = $true
                    break
                }
                if (!$count) { $reads[$i] = $null; continue }
                if ($BinaryOutput -and $i -eq 0) { $bytes.Write($buffers[0],0,$count) }
                else { $null = $capture[$i].Append($buffers[$i],0,$count) }
                $reads[$i] = $readers[$i].ReadAsync($buffers[$i],0,2048)
            }
            if ($exhausted) { break }
            if ($null -eq $reads[0] -and $null -eq $reads[1] -and $process.HasExited) {
                # Optional stricter hosted lifecycle receipt: HasExited may
                # observe an exit code before the process handle is signaled.
                # WaitForExit(0) checks the exact Process owned from Start.
                if ($RequireSignaledExit) {
                    $exitSignaled = $process.WaitForExit(0)
                    if (!$exitSignaled) { Start-Sleep -Milliseconds 10; continue }
                }
                $status = 'EXITED'
                $exitCode = $process.ExitCode
                break
            }
            Start-Sleep -Milliseconds 10
        }
    }
    finally {
        if ($owned -and !$process.HasExited) {
            try { $process.Kill() } catch [InvalidOperationException] { if (!$process.HasExited) { throw } }
            if (!$process.WaitForExit(2000)) { throw 'Owned QA process did not stop after cancellation.' }
        }
        try {
            if ($owned -and $RequireSignaledExit -and !$process.WaitForExit(2000)) {
                throw 'Exact QA process exit was not signaled.'
            }
        } finally { $process.Dispose() }
    }
    $result = [pscustomobject]@{
        status = $status
        exitCode = $exitCode
        stdout = $stdout.ToString()
        stdoutBytes = $bytes.ToArray()
        stderr = $stderr.ToString()
        elapsedMilliseconds = $clock.ElapsedMilliseconds
        processId = $ownedPid
        processCreatedFileTime = $createdFileTime
    }
    if ($RequireSignaledExit) { $result | Add-Member -NotePropertyName exitSignaled -NotePropertyValue $exitSignaled }
    return $result
}
