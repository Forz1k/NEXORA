# Optional, exact-archive Host proof; the caller owns the verified binary and process.
function New-NexoraRuntimeV12Frame {
    param([uint16]$Command,[uint32]$RequestId,[uint32]$Mode = 0,[uint16]$Version = 1)
    [byte[]]$frame = [byte[]]::new($(if ($Mode -eq 0) {16} else {20}))
    [Text.Encoding]::ASCII.GetBytes('NX12').CopyTo($frame,0)
    [BitConverter]::GetBytes($Version).CopyTo($frame,4)
    [BitConverter]::GetBytes($Command).CopyTo($frame,6)
    [BitConverter]::GetBytes($RequestId).CopyTo($frame,8)
    if ($Mode -ne 0) {
        [BitConverter]::GetBytes([uint32]4).CopyTo($frame,12)
        [BitConverter]::GetBytes($Mode).CopyTo($frame,16)
    }
    return ,$frame
}

function Assert-NexoraRuntimeV12Header {
    param([byte[]]$Data,[int]$Offset,[uint16]$Command,[uint32]$Id,[uint32]$Length)
    if ($Offset + 16 + $Length -gt $Data.Length -or
        [Text.Encoding]::ASCII.GetString($Data,$Offset,4) -cne 'NX12' -or
        [BitConverter]::ToUInt16($Data,$Offset + 4) -ne 1 -or
        [BitConverter]::ToUInt16($Data,$Offset + 6) -ne ($Command -bor 0x8000) -or
        [BitConverter]::ToUInt32($Data,$Offset + 8) -ne $Id -or
        [BitConverter]::ToUInt32($Data,$Offset + 12) -ne $Length) {
        throw 'Runtime V12 produced an unexpected reply header.'
    }
}

function Invoke-NexoraRuntimeV12 {
    param([Parameter(Mandatory)][string]$File)
    if (![BitConverter]::IsLittleEndian -or !(Test-Path -LiteralPath $File -PathType Leaf)) {
        throw 'Runtime V12 requires the exact bundled binary and little-endian process.'
    }
    $arguments = @('--owned-runtime-v12')
    $frames = (New-NexoraRuntimeV12Frame 1 1) + (New-NexoraRuntimeV12Frame 2 2 2) +
              (New-NexoraRuntimeV12Frame 3 3) + (New-NexoraRuntimeV12Frame 3 4) +
              (New-NexoraRuntimeV12Frame 4 5) + (New-NexoraRuntimeV12Frame 5 6)
    $child = Invoke-NexoraQaChild -File $File -Arguments $arguments -BinaryInput $frames -BinaryOutput -TimeoutMilliseconds 6500 -MaximumCharacters 2048
    if ($child.status -ne 'EXITED' -or $child.exitCode -ne 0 -or $child.stdoutBytes.Length -ne 472) {
        throw "Runtime V12 did not complete the monitored lifecycle ($($child.status), $($child.exitCode))."
    }
    $data = [byte[]]$child.stdoutBytes
    Assert-NexoraRuntimeV12Header $data 0 1 1 8
    if ([BitConverter]::ToUInt32($data,16) -ne 7 -or [BitConverter]::ToUInt32($data,20) -ne 184) {
        throw 'Runtime V12 advertised an unsupported capability profile.'
    }
    Assert-NexoraRuntimeV12Header $data 24 2 2 0
    Assert-NexoraRuntimeV12Header $data 40 3 3 184
    Assert-NexoraRuntimeV12Header $data 240 3 4 184
    Assert-NexoraRuntimeV12Header $data 440 4 5 0
    Assert-NexoraRuntimeV12Header $data 456 5 6 0
    $sequence = [BitConverter]::ToUInt64($data,56)
    $nextSequence = [BitConverter]::ToUInt64($data,256)
    $mask = [BitConverter]::ToUInt64($data,64)
    if ($sequence -ne 1 -or ($mask -shr 21) -ne 0 -or $nextSequence -lt $sequence) {
        throw 'Runtime V12 produced an inconsistent first sample.'
    }
    for ($i=0; $i -lt 21; $i++) {
        $present = ($mask -band ([uint64]1 -shl $i)) -ne 0
        if (!$present -and [BitConverter]::ToUInt64($data,(72 + 8*$i)) -ne 0) {
            throw 'Runtime V12 returned data for a field that was not measured.'
        }
    }
    if ($env:OS -eq 'Windows_NT' -and (($mask -band 256) -eq 0 -or [BitConverter]::ToUInt64($data,136) -eq 0)) {
        throw 'Runtime V12 did not measure its real Windows working set.'
    }
    $cacheResult = 'NOT_RUN_SLOW_TRANSPORT'
    if ($child.elapsedMilliseconds -lt 1900) {
        $cacheResult = 'IDENTICAL'
        if ([Convert]::ToBase64String($data,56,184) -cne [Convert]::ToBase64String($data,256,184)) {
            throw 'Runtime V12 sampled again sooner than its configured economy cadence.'
        }
    }

    $disconnect = (New-NexoraRuntimeV12Frame 1 1) + (New-NexoraRuntimeV12Frame 2 2 1)
    $eof = Invoke-NexoraQaChild -File $File -Arguments $arguments -BinaryInput $disconnect -BinaryOutput -TimeoutMilliseconds 6500 -MaximumCharacters 1024
    if ($eof.status -ne 'EXITED' -or $eof.exitCode -ne 0 -or $eof.stdoutBytes.Length -ne 40) {
        throw 'Owned Runtime V12 did not exit when the input pipe was disconnected.'
    }
    $wrong = Invoke-NexoraQaChild -File $File -Arguments $arguments -BinaryInput (New-NexoraRuntimeV12Frame 1 1 -Version 2) -BinaryOutput -TimeoutMilliseconds 6500 -MaximumCharacters 1024
    if ($wrong.status -ne 'EXITED' -or $wrong.exitCode -ne 2 -or $wrong.stdoutBytes.Length -ne 0) {
        throw 'Owned Runtime V12 did not reject the incompatible protocol version.'
    }
    return [ordered]@{
        protocol = 'NX12/1'
        mode = 'owned-pipes; not detached; no named endpoint'
        sampleMask = $mask
        hostWorkingSetBytes = if (($mask -band 256) -ne 0) {[BitConverter]::ToUInt64($data,136)} else {$null}
        hostPrivateBytes = if (($mask -band 512) -ne 0) {[BitConverter]::ToUInt64($data,144)} else {$null}
        cache = $cacheResult
        disconnect = 'EXITED'
        incompatibleVersion = 'REJECTED_AS_EXPECTED'
    }
}
