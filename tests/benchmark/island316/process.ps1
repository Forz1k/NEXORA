# Shared verified Cargo-artifact selector and direct owned-child execution.
function Resolve-OwnedTestExecutable([object[]]$messages,[string]$source,[string]$target) {
  $records = @($messages | ForEach-Object { ConvertFrom-Json -InputObject $_ -ErrorAction Stop })
  $finished = @($records | Where-Object { $_.reason -ceq 'build-finished' -and $_.success -eq $true })
  $artifacts = @($records | Where-Object {
    $_.reason -ceq 'compiler-artifact' -and $_.target.name -ceq 'nexora-host' -and
    ($_.target.kind -join ',') -ceq 'bin' -and ($_.target.crate_types -join ',') -ceq 'bin' -and
    $_.profile.test -eq $true -and $_.profile.opt_level -ceq '3' -and
    $_.features -ccontains 'gsmtc-media' -and $_.executable
  })
  if ($finished.Count -ne 1 -or $artifacts.Count -ne 1) { throw 'Expected exactly one successful release test artifact' }
  $artifact = $artifacts[0]
  $comparison = [StringComparison]::OrdinalIgnoreCase
  $expectedManifest = [IO.Path]::GetFullPath((Join-Path $source 'native/media-experiment/Cargo.toml'))
  $expectedMain = [IO.Path]::GetFullPath((Join-Path $source 'native/crates/nexora-host/src/main.rs'))
  if (![IO.Path]::IsPathFullyQualified([string]$artifact.manifest_path) -or
      ![IO.Path]::IsPathFullyQualified([string]$artifact.target.src_path) -or
      ![IO.Path]::IsPathFullyQualified([string]$artifact.executable) -or
      ![string]::Equals([IO.Path]::GetFullPath($artifact.manifest_path),$expectedManifest,$comparison) -or
      ![string]::Equals([IO.Path]::GetFullPath($artifact.target.src_path),$expectedMain,$comparison) -or
      @($artifact.filenames | Where-Object { [string]::Equals($_,$artifact.executable,$comparison) }).Count -ne 1) {
    throw 'Test executable does not belong to the expected source/manifest'
  }
  $targetDir = Get-Item -LiteralPath $target -Force
  if (!$targetDir.PSIsContainer -or ($targetDir.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
    throw 'Unsafe build output directory'
  }
  $releaseDir = [IO.Path]::GetFullPath((Join-Path $targetDir.FullName 'x86_64-pc-windows-msvc/release'))
  $exePath = [IO.Path]::GetFullPath($artifact.executable)
  if (!$exePath.StartsWith($releaseDir + [IO.Path]::DirectorySeparatorChar,$comparison)) {
    throw 'Test executable escaped the exact Windows release target'
  }
  $exe = Get-Item -LiteralPath $exePath -Force
  if ($exe.PSIsContainer -or ($exe.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
      $exe.Name -cnotmatch '^nexora[_-]host-[0-9a-f]{16}\.exe$' -or $exe.Length -le 0) {
    throw 'Unexpected test executable file'
  }
  # No redirected path component between the selected executable and the fresh target root.
  for ($parent = $exe.Directory; $null -ne $parent; $parent = $parent.Parent) {
    if ($parent.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse point in test build path' }
    if ([string]::Equals($parent.FullName,$targetDir.FullName,$comparison)) { return $exe }
  }
  throw 'Test executable escaped its fresh target directory'
}

# Only this compiled test binary receives the fresh LOCALAPPDATA and fixture flags.
# The driver and compiler retain the original environment. No fake hosted identity.
function Invoke-OwnedPerfBinary([IO.FileInfo]$exe,[string]$source,[string]$profile,[string]$variant,[string]$slot) {
  if (Test-Path -LiteralPath $profile) { throw 'Fresh test profile must not exist before launch' }
  $info = [Diagnostics.ProcessStartInfo]::new()
  $info.FileName = $exe.FullName
  $info.WorkingDirectory = $source
  $info.UseShellExecute = $false
  $info.RedirectStandardOutput = $true
  $info.RedirectStandardError = $true
  $soak = ($slot -ceq 'soak' -and $variant -ceq 'cand')
  $aurora = ($slot -cmatch '^aurora-(ab1|ba1|ba2|ab2)$' -and $variant -cmatch '^(g|clip)$')
  $entry = if($soak){'tray::island::perf_qa::scope316::hosted_owned_soak'}elseif($aurora){'tray::island::perf_qa::aurora318::hosted_aurora_experiment'}else{'tray::island::perf_qa::hosted_owned_performance'}
  foreach ($arg in $entry,'--exact','--ignored','--test-threads=1','--nocapture') {
    $info.ArgumentList.Add($arg)
  }
  $info.Environment['LOCALAPPDATA'] = $profile
  $info.Environment['NEXORA_ISLAND_HOSTED_HWND'] = '1'
  $info.Environment['NEXORA_ISLAND_PERF_VARIANT'] = $variant
  $info.Environment['NEXORA_ISLAND_PERF_SLOT'] = $slot
  $proc = [Diagnostics.Process]::new()
  $proc.StartInfo = $info
  try {
    # Do this immediately before process creation, after all Cargo/VS work.
    [void](New-Item -ItemType Directory -Path $profile)
    $profileDir = Get-Item -LiteralPath $profile -Force
    if (!$profileDir.PSIsContainer -or ($profileDir.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
        @(Get-ChildItem -LiteralPath $profileDir.FullName -Force).Count) {
      throw 'Fresh test profile guard failed before direct exec'
    }
    if (!$proc.Start()) { throw 'Exact test process could not start' }
    $stdout = $proc.StandardOutput.ReadToEndAsync()
    $stderr = $proc.StandardError.ReadToEndAsync()
    $deadline = if($soak){940000}elseif($aurora){90000}else{210000}
    $timedOut = !$proc.WaitForExit($deadline)
    if ($timedOut) {
      $proc.Kill($true) # disposable own test subtree only; no other process
      $proc.WaitForExit()
    }
    $text = $stdout.GetAwaiter().GetResult()
    $err = $stderr.GetAwaiter().GetResult()
    $record = [ordered]@{slot=$slot;arm=$variant;exit_code=$proc.ExitCode;timed_out=$timedOut;stdout=$text;stderr=$err}
    $record | ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $export "$slot-$variant-process.json")
    $text | Out-Host
    if ($err) { $err | Out-Host }
    if ($timedOut) { throw 'Exact owned test subprocess exceeded its bounded watchdog' }
    if ($proc.ExitCode -ne 0) {
      Write-Host "NX315_PERF_PROFILE_AFTER variant=$variant entries=$(@(Get-ChildItem -LiteralPath $profile -Force).Count)"
      throw "Exact owned test process failed: $variant ($($proc.ExitCode))"
    }
    return $text
  } finally {
    $proc.Dispose()
  }
}
