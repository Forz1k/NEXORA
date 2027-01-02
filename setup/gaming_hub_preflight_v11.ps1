# Read-only diagnostic preparation. Does not launch games, PresentMon, nvidia-smi, Studio or installers.
# Run on a client only after the owner has agreed. Stdout only; never records desktop or personal names.
[CmdletBinding()]param()
$ErrorActionPreference='Stop'
if([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT){throw 'Windows client only'}
function Read-LocalCim([string]$class,[string[]]$properties){
    try{
        $rows=@(Get-CimInstance -ClassName $class -Property $properties -OperationTimeoutSec 10 -ErrorAction Stop)
        $result=@(foreach($row in $rows){$v=[ordered]@{};foreach($p in $properties){$v[$p]=$row.$p};[pscustomobject]$v})
        return [pscustomobject]@{available=$true;rows=$result}
    }catch{return [pscustomobject]@{available=$false;rows=@();reason='WMI_READ_FAILED'}}
}
function Get-SafePinnedFile([string]$path){
    try{
        if([string]::IsNullOrWhiteSpace($path) -or $path -notmatch '^[A-Za-z]:\\' -or ![IO.Path]::IsPathFullyQualified($path)){return $null}
        $item=Get-Item -LiteralPath $path -Force -ErrorAction Stop
        if($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -le 0 -or $item.Length -gt 100MB){return $null}
        $parent=$item.Directory
        while($parent){if($parent.Attributes -band [IO.FileAttributes]::ReparsePoint){return $null};$parent=$parent.Parent}
        return $item
    }catch{return $null}
}
$os=Read-LocalCim 'Win32_OperatingSystem' @('Caption','Version','BuildNumber','OSArchitecture','ProductType')
$cpu=Read-LocalCim 'Win32_Processor' @('Name','NumberOfCores','NumberOfLogicalProcessors','MaxClockSpeed')
$memory=Read-LocalCim 'Win32_ComputerSystem' @('TotalPhysicalMemory')
$gpu=Read-LocalCim 'Win32_VideoController' @('Name','DriverVersion','AdapterRAM','CurrentHorizontalResolution','CurrentVerticalResolution','CurrentRefreshRate','VideoModeDescription')
$principal=[Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
$tokenAdmin=$principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
$prog=[Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles)
$expected='809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a'
$file=Get-SafePinnedFile (Join-Path $prog 'NEXORA-PresentMon\PresentMon-2.6.1-x64.exe')
$pm=[ordered]@{present=$false;hash_matches=$null;authenticode_status=$null;signer_intel=$null;qualification='NOT_RUN'}
if($file){
  try{
    $hash=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
    $sig=Get-AuthenticodeSignature -LiteralPath $file.FullName
    $intel=$false;if($sig.SignerCertificate){$intel=$sig.SignerCertificate.Subject -match '(?i)(^|,\s*)O=Intel Corporation(,|$)'}
    $pm.present=$true;$pm.hash_matches=($hash -ceq $expected);$pm.authenticode_status=[string]$sig.Status;$pm.signer_intel=$intel
  }catch{$pm.qualification='PIN_READ_FAILED'}
}
$paths=@((Join-Path ([Environment]::SystemDirectory) 'nvml.dll'),(Join-Path $prog 'NVIDIA Corporation\NVSMI\nvml.dll'))
$nvml=@(foreach($p in $paths){$i=Get-SafePinnedFile $p;if($i){[pscustomobject]@{location=if($p -eq $paths[0]){'SYSTEM_DIRECTORY'}else{'NVIDIA_NVSMI'};signature=[string](Get-AuthenticodeSignature -LiteralPath $i.FullName).Status}}})
$display=@()
try{
 Add-Type -AssemblyName System.Windows.Forms -ErrorAction Stop
 $display=@(foreach($s in [System.Windows.Forms.Screen]::AllScreens){[pscustomobject]@{width=$s.Bounds.Width;height=$s.Bounds.Height;primary=$s.Primary}})
}catch{}
[pscustomobject]@{
 schema=1
 scope='read-only-preflight';environment=if($env:RUNNER_ENVIRONMENT -eq 'github-hosted'){'HOSTED_NOT_OWNER_PC'}else{'CLIENT_PRECHECK_ONLY'}
 utc=[DateTimeOffset]::UtcNow.ToString('o')
 elevated_token=$tokenAdmin
 os=$os;cpu=$cpu;memory=$memory;adapter_wmi=$gpu;display_bounds=$display
 display_note='WMI refresh: adapter current mode only, not a proof of per-monitor physical refresh or VRR; AdapterRAM may be truncated.'
 presentmon=$pm;nvml_file_candidates=$nvml
 actual_etw='NOT_RUN';actual_nvml='NOT_RUN';actual_frame_metrics='NOT_RUN';physical_gameplay='NOT_RUN'
} | ConvertTo-Json -Depth 7
