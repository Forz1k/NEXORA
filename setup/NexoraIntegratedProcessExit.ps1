# The integrated gate rejects all unknown/live/mismatched processes. Only an
# exact previously owned signaled Studio process may briefly remain listed.
# The path classification avoids exporting unrelated absolute process paths.
function Get-NexoraIntegratedProcessObservation([Diagnostics.Process]$process,[string]$expectedExe){
 $o=[ordered]@{pid=$process.Id;name='unavailable';creationFileTime=$null;pathScope='UNAVAILABLE';signaled=$null}
 try{
  $name=$process.ProcessName
  $o.name=if($name -iin @('Nexora','nexora-host','Nexora.Connect','notepad')){$name}else{'OTHER'}
 }catch{}
 try{$o.creationFileTime=$process.StartTime.ToUniversalTime().ToFileTimeUtc().ToString([Globalization.CultureInfo]::InvariantCulture)}catch{}
 try{
  $path=$process.MainModule.FileName
  if(![string]::IsNullOrWhiteSpace($path)){$o.pathScope=if($path -ieq $expectedExe){'EXACT_PAYLOAD_STUDIO'}else{'OTHER'}}
 }catch{}
 try{$o.signaled=$process.WaitForExit(0)}catch{}
 return [pscustomobject]$o
}
function Test-NexoraIntegratedRetiredProcess($observation,$completed){
 return ($null -ne $completed -and $completed.status -ceq 'EXITED' -and $completed.exitSignaled -eq $true -and
  $completed.processId -gt 0 -and $completed.processCreatedFileTime -cmatch '^[1-9][0-9]{1,18}$' -and
  $observation.pid -eq $completed.processId -and $observation.name -ieq 'Nexora' -and
  $observation.creationFileTime -ceq $completed.processCreatedFileTime -and $observation.signaled -eq $true -and
  $observation.pathScope -cin @('EXACT_PAYLOAD_STUDIO','UNAVAILABLE'))
}
