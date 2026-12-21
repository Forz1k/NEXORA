using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Nexora.Core;

/// <summary>One opt-in read of current-user BITS metadata. No file names, URLs, job IDs, PID attribution or all-users query.</summary>
public static class NetworkBackgroundDownloads
{
    public sealed record Summary(string State, int Downloads=0, int Transferring=0, int QueuedOrConnecting=0, int Suspended=0);
    // Fully qualified built-in modules; no caller-supplied script, executable, path or parameter.
    internal const string Query = """
        $ErrorActionPreference='Stop'
        $ProgressPreference='SilentlyContinue'
        try {
            $s=Microsoft.PowerShell.Management\Get-Service -Name BITS -ErrorAction Stop
            if ($s.Status -ne 'Running') { [Console]::WriteLine('STOPPED'); exit 0 }
            $m=[IO.Path]::Combine($PSHOME,'Modules','BitsTransfer','BitsTransfer.psd1')
            $null=Microsoft.PowerShell.Core\Import-Module -Name $m -ErrorAction Stop -WarningAction SilentlyContinue
            $jobs=@(BitsTransfer\Get-BitsTransfer -ErrorAction Stop | Microsoft.PowerShell.Utility\Select-Object -First 65)
            if ($jobs.Count -gt 64) { [Console]::WriteLine('BOUND'); exit 0 }
            $total=0;$active=0;$waiting=0;$paused=0
            foreach($j in $jobs) {
                if ($j.TransferType.ToString() -ne 'Download') {continue}
                $total++
                switch ($j.JobState.ToString()) {
                    'Transferring' {$active++;break}
                    'Connecting' {$waiting++;break}
                    'Queued' {$waiting++;break}
                    'Suspended' {$paused++;break}
                }
            }
            [Console]::WriteLine(('OBS {0} {1} {2} {3}' -f $total,$active,$waiting,$paused))
        } catch { [Console]::WriteLine('UNAVAILABLE'); exit 1 }
        """;

    internal static Summary Parse(string? output, int exit)
    {
        if (exit!=0 || output is null || output.Length>80) return new("unavailable");
        string clean=output.TrimEnd('\r','\n');
        if(clean=="STOPPED")return new("service_inactive");
        if(clean=="BOUND")return new("bounded");
        var parts=clean.Split(' ');
        if(parts.Length!=5 || parts[0]!="OBS")return new("unavailable");
        int[] values=new int[4];
        for(int i=0;i<4;i++)
            if(!int.TryParse(parts[i+1],NumberStyles.None,CultureInfo.InvariantCulture,out values[i]) || values[i] is <0 or >64)
                return new("unavailable");
        return values[1]+values[2]+values[3] <= values[0] ? new("available",values[0],values[1],values[2],values[3]) : new("unavailable");
    }

    public static async Task<Summary> ReadAsync(CancellationToken request)
    {
        request.ThrowIfCancellationRequested();
        if(!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)return new("unavailable");
        var sys=Environment.GetFolderPath(Environment.SpecialFolder.System);
        if(string.IsNullOrEmpty(sys) || !Path.IsPathFullyQualified(sys))return new("unavailable");
        string dir=Path.Combine(sys,"WindowsPowerShell","v1.0");
        var info=new ProcessStartInfo(Path.Combine(dir,"powershell.exe")){ WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
            RedirectStandardOutput=true,RedirectStandardError=true };
        info.Environment["PSModulePath"]=Path.Combine(dir,"Modules");
        foreach(var arg in new[]{"-NoLogo","-NoProfile","-NonInteractive","-Command",Query})info.ArgumentList.Add(arg);
        using var child=new Process{StartInfo=info};
        using var bounded=CancellationTokenSource.CreateLinkedTokenSource(request);
        bounded.CancelAfter(TimeSpan.FromSeconds(8));
        bool started=false;
        try {
            started=child.Start(); if(!started)return new("unavailable");
            // Discard all unexpected output/errors without retaining module messages or private paths.
            var output=ReadLimited(child.StandardOutput,bounded.Token,true);
            var errors=ReadLimited(child.StandardError,bounded.Token,false);
            var complete=Task.WhenAll(output,errors,child.WaitForExitAsync(bounded.Token));
            // Some pipe providers are slow to honor cancellation. Bound the join itself so
            // finally can stop our helper instead of waiting indefinitely for a pipe to close.
            _=complete.ContinueWith(t=>{_=t.Exception;},CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted|TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
            await complete.WaitAsync(bounded.Token).ConfigureAwait(false);
            request.ThrowIfCancellationRequested();
            return Parse(await output.ConfigureAwait(false),child.ExitCode);
        }
        catch(OperationCanceledException) when(!request.IsCancellationRequested){return new("timeout");}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {return new("unavailable");}
        finally{
            // Only our own freshly created helper; never terminate BITS or another user's job/process.
            if(started && !child.HasExited)
            {
                try {child.Kill(); await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);}
                catch(Exception ex) when(ex is TimeoutException or System.ComponentModel.Win32Exception or InvalidOperationException) {}
            }
        }
    }
    private static async Task<string?> ReadLimited(StreamReader reader,CancellationToken cancel,bool collect)
    {
        var result=new StringBuilder(); var block=new char[256];bool overflow=false;
        while(true){
            int n=await reader.ReadAsync(block.AsMemory(),cancel).ConfigureAwait(false);if(n==0)break;
            if(collect && !overflow){if(result.Length+n>80){overflow=true;result.Clear();}else result.Append(block,0,n);}
        }
        return overflow ? null : result.ToString();
    }
}
