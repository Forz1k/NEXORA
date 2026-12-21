# Tests a single owned, unprivileged Host over redirected anonymous streams.
# Does not start a system service, touch Studio profiles, or open a named endpoint.
function New-NexoraQaFrame {
    param([uint16]$Command, [uint32]$RequestId, [uint16]$Version = 1)
    [byte[]]$frame = [byte[]]::new(16)
    [Text.Encoding]::ASCII.GetBytes('NX10').CopyTo($frame,0)
    [BitConverter]::GetBytes($Version).CopyTo($frame,4)
    [BitConverter]::GetBytes($Command).CopyTo($frame,6)
    [BitConverter]::GetBytes($RequestId).CopyTo($frame,8)
    return ,$frame
}

function Assert-NexoraQaReply {
    param([byte[]]$Data, [int]$Offset, [uint16]$Command, [uint32]$RequestId, [uint32]$Length)
    if ($Data.Length -lt $Offset + 16 + $Length -or
        [Text.Encoding]::ASCII.GetString($Data,$Offset,4) -cne 'NX10' -or
        [BitConverter]::ToUInt16($Data,$Offset + 4) -ne 1 -or
        [BitConverter]::ToUInt16($Data,$Offset + 6) -ne ($Command -bor 0x8000) -or
        [BitConverter]::ToUInt32($Data,$Offset + 8) -ne $RequestId -or
        [BitConverter]::ToUInt32($Data,$Offset + 12) -ne $Length) {
        throw 'Unexpected Host reply header.'
    }
}

function Invoke-NexoraQaHost {
    param([Parameter(Mandatory)][string]$File, [switch]$Negative)
    if (![BitConverter]::IsLittleEndian) { throw 'Little-endian process is required.' }
    $state = [ordered]@{}
    if (!$Negative) {
        $frames = (New-NexoraQaFrame 1 1) + (New-NexoraQaFrame 2 2) + (New-NexoraQaFrame 3 3)
        $child = Invoke-NexoraQaChild -File $File -BinaryInput $frames -BinaryOutput -TimeoutMilliseconds 6000 -MaximumCharacters 1024
        if ($child.status -ne 'EXITED' -or $child.exitCode -ne 0 -or $child.stdoutBytes.Length -ne 72) {
            throw "Host did not complete hello/sample/shutdown ($($child.status), $($child.exitCode))."
        }
        Assert-NexoraQaReply $child.stdoutBytes 0 1 1 0
        Assert-NexoraQaReply $child.stdoutBytes 16 2 2 24
        Assert-NexoraQaReply $child.stdoutBytes 56 3 3 0
        $flags = [BitConverter]::ToUInt64($child.stdoutBytes,32)
        if ($flags -gt 3) { throw 'Host returned unknown sample flags.' }
        $workingSet = [BitConverter]::ToUInt64($child.stdoutBytes,40)
        $private = [BitConverter]::ToUInt64($child.stdoutBytes,48)
        if ((($flags -band 1) -eq 0 -and $workingSet -ne 0) -or
            (($flags -band 2) -eq 0 -and $private -ne 0) -or
            (($flags -band 1) -ne 0 -and $workingSet -eq 0) -or
            (($flags -band 2) -ne 0 -and $private -eq 0)) { throw 'Host returned inconsistent sample flags.' }
        $state.replyTimingMs = $child.elapsedMilliseconds
        $state.workingSetBytes = if (($flags -band 1) -ne 0) { $workingSet } else { $null }
        $state.privateBytes = if (($flags -band 2) -ne 0) { $private } else { $null }
        $eof = Invoke-NexoraQaChild -File $File -BinaryOutput -TimeoutMilliseconds 6000 -MaximumCharacters 1024
        if ($eof.status -ne 'EXITED' -or $eof.exitCode -ne 0 -or $eof.stdoutBytes.Length -ne 0) {
            throw 'The separately owned Host did not exit cleanly on disconnected stdin.'
        }
        $state.eofExitMs = $eof.elapsedMilliseconds
        $idle = Invoke-NexoraQaChild -File $File -BinaryOutput -KeepStdinOpen -TimeoutMilliseconds 6500 -MaximumCharacters 1024
        if ($idle.status -ne 'EXITED' -or $idle.exitCode -ne 0 -or $idle.stdoutBytes.Length -ne 0 -or
            $idle.elapsedMilliseconds -lt 2000) {
            throw 'The separately owned Host did not enforce its idle budget with open stdin.'
        }
        $state.openInputIdleExitMs = $idle.elapsedMilliseconds
        return $state
    }
    $cases = @(
        @{name='unsupported_version'; data=(New-NexoraQaFrame 1 1 2); length=0},
        @{name='partial_frame'; data=[byte[]](0x4e,0x58,0x31); length=0},
        @{name='duplicate_request'; data=((New-NexoraQaFrame 1 1) + (New-NexoraQaFrame 2 1)); length=16}
    )
    foreach ($case in $cases) {
        $child = Invoke-NexoraQaChild -File $File -BinaryInput $case.data -BinaryOutput -TimeoutMilliseconds 6000 -MaximumCharacters 1024
        if ($child.status -ne 'EXITED' -or $child.exitCode -ne 2 -or $child.stdoutBytes.Length -ne $case.length) {
            throw "Host did not reject $($case.name)."
        }
        if ($case.length) { Assert-NexoraQaReply $child.stdoutBytes 0 1 1 0 }
        $state[$case.name] = 'REJECTED_AS_EXPECTED'
    }
    return $state
}
