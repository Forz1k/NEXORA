using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using Nexora.Core;

namespace Nexora.App;

// Explicit short measurement, never auto-download/install/elevate. No game memory access.
internal static partial class PresentMonGameCapture
{
    internal const string Asset = "PresentMon-2.6.1-x64.exe";
    internal const string Hash = "809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a";
    private const int Bytes = 980320;
    private static readonly SemaphoreSlim Single = new(1,1);
    private static readonly HashSet<string> Trusted = new(StringComparer.Ordinal)
    { "S-1-5-18", "S-1-5-32-544", "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464" };
    private const FileSystemRights Mutation=FileSystemRights.Write|FileSystemRights.Delete|FileSystemRights.DeleteSubdirectoriesAndFiles|
        FileSystemRights.ChangePermissions|FileSystemRights.TakeOwnership;
    private static bool TrustedDirectory(DirectoryInfo dir)
    {
        if(!dir.Exists || (dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        var acl=dir.GetAccessControl();
        if(acl.GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner || !Trusted.Contains(owner.Value))return false;
        // Reject even effective Deny/Allow combinations that we cannot safely establish. Inherit-only entries don't grant
        // access on this directory itself; child directories are separately checked.
        var raw=new RawSecurityDescriptor(acl.GetSecurityDescriptorBinaryForm(),0);
        if(raw.DiscretionaryAcl is null)return false;
        foreach(GenericAce ace in raw.DiscretionaryAcl)
        {
            if((ace.AceFlags&AceFlags.InheritOnly)!=0)continue;
            if(ace is not CommonAce common || common.IsCallback)return false;
            if(common.AceQualifier==AceQualifier.AccessDenied)continue;
            if(common.AceQualifier!=AceQualifier.AccessAllowed)return false;
            if(!Trusted.Contains(common.SecurityIdentifier.Value) &&
              (((FileSystemRights)common.AccessMask&Mutation)!=0 || ((uint)common.AccessMask&0x50000000)!=0))return false;
        }
        return true;
    }

    private static FileStream LockTool(out string exe)
    {
        var pf=new DirectoryInfo(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        var dir=new DirectoryInfo(Path.Combine(pf.FullName,"NEXORA-PresentMon"));exe=Path.Combine(dir.FullName,Asset);
        if(!Environment.Is64BitOperatingSystem || !Environment.Is64BitProcess || !Path.IsPathFullyQualified(exe) ||
           exe.StartsWith(@"\\",StringComparison.Ordinal) || !TrustedDirectory(pf) || !TrustedDirectory(dir) ||
           dir.EnumerateFileSystemInfos().Take(2).Count()!=1 || (File.GetAttributes(exe)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("install-location");
        var stream=new FileStream(exe,FileMode.Open,FileAccess.Read,FileShare.Read);
        try
        {
            if(stream.Length!=Bytes || !Convert.ToHexString(SHA256.HashData(stream)).Equals(Hash,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("provider-pin");
            return stream;
        }
        catch {stream.Dispose();throw;}
    }

    [DllImport("kernel32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int pid);
    [DllImport("kernel32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport("kernel32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetProcessTimes(SafeProcessHandle process,out long creation,out long exit,out long kernel,out long user);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ControlTraceW(ulong session,string name,IntPtr properties,uint control);
    private static uint PrivateTrace(string name,uint operation)
    {
        // EVENT_TRACE_PROPERTIES in the x64 ABI: Wnode.BufferSize (0), LoggerNameOffset (116), size 120.
        // Generated per capture; never selects the system/global PresentMon session.
        byte[] buffer=new byte[4096];BitConverter.GetBytes(buffer.Length).CopyTo(buffer,0);BitConverter.GetBytes(120).CopyTo(buffer,116);
        var pin=GCHandle.Alloc(buffer,GCHandleType.Pinned);
        try {return ControlTraceW(0,name,pin.AddrOfPinnedObject(),operation);}finally {pin.Free();}
    }

    private static async Task ReadStdoutAsync(StreamReader reader,PresentMonFrames frames,CancellationToken cancel,int maxBytes=16*1024*1024)
    {
        char[] chars=new char[4096];var line=new StringBuilder();int size=0,count;
        while((count=await reader.ReadAsync(chars.AsMemory(),cancel).ConfigureAwait(false))!=0)
        {
            size+=count;if(size>maxBytes)throw new InvalidDataException("stream-size");
            for(int i=0;i<count;i++)
            {
                if(chars[i]=='\n'){frames.ReadLine(line.ToString().TrimEnd('\r'));line.Clear();}
                else {if(line.Length>=4096)throw new InvalidDataException("line-size");line.Append(chars[i]);}
            }
        }
        if(line.Length!=0)throw new InvalidDataException("truncated-line");
    }

    private static async Task<bool> ReadStderrAsync(StreamReader reader,CancellationToken cancel)
    {
        // Compare only in memory. Upstream emits this one exact warning for ordinary users;
        // it concerns foreign/short-lived targets, never relaxes our verified PID/FILETIME/path checks.
        // Lost ETW events, truncated/unknown/mixed diagnostics invalidate the entire measurement.
        const string ordinary="warning: PresentMon requires elevated privilege in order to query processes that are\n"+
            "         short-running or started on another account.  Without it, those processes will\n"+
            "         be listed as '<unknown>' and they can't be targeted by --process_name nor trigger\n"+
            "         --terminate_on_proc_exit.";
        char[] buf=new char[512];int count;var text=new StringBuilder();
        while((count=await reader.ReadAsync(buf.AsMemory(),cancel).ConfigureAwait(false))!=0)
        {
            if(text.Length+count>4096)throw new InvalidDataException("diagnostic-size");text.Append(buf,0,count);
            string partial=text.ToString().Replace("\r\n","\n",StringComparison.Ordinal).Trim();
            if(!ordinary.StartsWith(partial,StringComparison.Ordinal))throw new InvalidDataException("etw-unavailable-or-warning");
        }
        string observed=text.ToString().Replace("\r\n","\n",StringComparison.Ordinal).Trim();
        return observed.Length!=0 && !string.Equals(observed,ordinary,StringComparison.Ordinal);
    }

    internal static Task<PresentMonCaptureResult> RunAsync(string executable,GameProcessGeneration generation,CancellationToken cancel)=>
        RunWindow(executable,generation,null,cancel);
    // Outcome still refers only to the 30s bounded window. Reports are transient, source-timestamped and may become unavailable.
    internal static Task<PresentMonCaptureResult> RunLiveWindowAsync(string executable,GameProcessGeneration generation,
        Action<StreamFrameView?> publish,CancellationToken cancel)=>
        RunLiveAdvisoryWindowAsync(executable,generation,publish,cancel,null,default);
    internal static async Task<PresentMonCaptureResult> RunLiveAdvisoryWindowAsync(string executable,GameProcessGeneration generation,
        Action<StreamFrameView?> publish,CancellationToken cancel,GamingEventScope? alertScope=null,CancellationToken alertPermission=default)
    {
        try{return await RunWindow(executable,generation,publish,cancel,alertScope,alertPermission).ConfigureAwait(false);}
        finally{publish(null);} // EOF, cancel, busy, exception or rejected source synchronously revoke this sample
    }
    private static async Task<PresentMonCaptureResult> RunWindow(string executable,GameProcessGeneration generation,
        Action<StreamFrameView?>? publish,CancellationToken cancel,GamingEventScope? alertScope=null,CancellationToken alertPermission=default)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045) || !generation.IsVerified || !GameProcessProbe.IsLocalGamePath(executable))
            return new("target-unavailable",null);
        if(!Single.Wait(0))return new("busy",null);
        try {return await Task.Run(()=>CaptureAsync(executable,generation,publish,cancel,alertScope,alertPermission)).ConfigureAwait(false);}
        catch(OperationCanceledException){return new(cancel.IsCancellationRequested?"cancelled":"deadline",null);}
        catch(FileNotFoundException){return new("provider-not-installed",null);}
        catch(DirectoryNotFoundException){return new("provider-not-installed",null);}
        catch(InvalidDataException ex){return new(ex.Message,null);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or NotSupportedException
            or System.Security.SecurityException or ArgumentException){return new("provider-unavailable",null);}
        finally {Single.Release();}
    }

    private static async Task<PresentMonCaptureResult> CaptureAsync(string executable,GameProcessGeneration gen,
        Action<StreamFrameView?>? publish,CancellationToken cancel,GamingEventScope? alertScope=null,CancellationToken alertPermission=default)
    {
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(cancel);limit.CancelAfter(TimeSpan.FromSeconds(38));
        var ct=limit.Token;ct.ThrowIfCancellationRequested();
        if(GameProcessProbe.Observe(executable,gen.Pid).Generation!=gen)return new("target-changed",null);
        using var target=OpenProcess(0x00101000,false,gen.Pid);
        if(target.IsInvalid || !GetProcessTimes(target,out long born,out _,out _,out _) || born!=gen.CreationFileTime ||
           WaitForSingleObject(target,0)!=258)return new("target-changed",null);
        using var file=LockTool(out string exe);
        string session="NEXORA-GH-"+Guid.NewGuid().ToString("N");
        if(PrivateTrace(session,0)!=4201)return new("private-trace-preflight",null); // absent, never stop an existing logger
        var info=new ProcessStartInfo(exe) {UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory,
            RedirectStandardOutput=true,RedirectStandardError=true};
        info.Environment.Clear();info.Environment["SystemRoot"]=Path.GetDirectoryName(Environment.SystemDirectory);
        info.Environment["PATH"]=Environment.SystemDirectory;
        foreach(string arg in new[]{"--process_id",gen.Pid.ToString(CultureInfo.InvariantCulture),"--session_name",session,
            "--v1_metrics","--qpc_time","--output_stdout","--no_console_stats","--no_track_display","--no_track_input","--no_track_gpu",
            "--timed","30","--terminate_after_timed","--terminate_on_proc_exit"})info.ArgumentList.Add(arg);
        ct.ThrowIfCancellationRequested();
        using var child=Process.Start(info) ?? throw new InvalidDataException("provider-start");
        var online=publish==null?null:new PresentMonStreamWindow(Stopwatch.Frequency,alertScope?.Generation==gen?alertScope:null,alertPermission);
        var gate=new object();long lastReport=0;
        var focus=new List<PresentMonFocus>(360);var frames=new PresentMonFrames(Path.GetFileName(executable),gen.Pid,
            online==null?null:v=>{lock(gate)online.Frame(v);});
        Task stdout=ReadStdoutAsync(child.StandardOutput,frames,ct);
        Task<bool> stderr=ReadStderrAsync(child.StandardError,ct);
        try
        {
            while(!child.HasExited)
            {
                ct.ThrowIfCancellationRequested();
                if(stdout.IsFaulted)await stdout.ConfigureAwait(false);if(stderr.IsFaulted)await stderr.ConfigureAwait(false);
                // Closed/recycled target invalidates the entire short sample, even if delayed stdout was still arriving.
                if(WaitForSingleObject(target,0)!=258) return new("target-changed",null);
                var (window,pid)=GameProcessProbe.Foreground();long tick=Stopwatch.GetTimestamp();
                var obs=new PresentMonFocus(tick,pid==gen.Pid?window:0);focus.Add(obs);
                if(online!=null){
                    StreamFrameView? snapshot=null;
                    lock(gate){
                        online.Observe(obs);
                        if(tick-lastReport>=Stopwatch.Frequency/4){lastReport=tick;snapshot=online.View(tick);}
                    }
                    if(snapshot!=null)publish!(snapshot);
                }
                if(focus.Count>600)throw new InvalidDataException("focus-limit");
                await Task.Delay(100,ct).ConfigureAwait(false);
            }
            await Task.WhenAll(stdout,stderr).WaitAsync(ct).ConfigureAwait(false);
            if(child.ExitCode!=0 || await stderr.ConfigureAwait(false))return new("etw-unavailable-or-warning",null);
            if(WaitForSingleObject(target,0)!=258)return new("target-changed",null);
            return new("measured-window",frames.Finish(focus,Stopwatch.Frequency));
        }
        finally
        {
            limit.Cancel();
            // The PID-filtered ETW capture is temporary. Avoid killing an ETW producer before requesting a clean stop.
            if(!child.HasExited)
            {
                _=PrivateTrace(session,1);
                using var grace=new CancellationTokenSource(1500);
                try {await child.WaitForExitAsync(grace.Token).ConfigureAwait(false);}
                catch(OperationCanceledException)
                {
                    if(!child.HasExited)child.Kill(entireProcessTree:false); // held child only; never terminate the game
                    if(!child.WaitForExit(2000))throw new InvalidDataException("provider-stop-unconfirmed");
                }
            }
            bool stopped=PrivateTrace(session,0)==4201; // read-only postcondition on normal exit; never stop a pre-existing logger
            try {await Task.WhenAll(stdout,stderr).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);}
            catch(Exception ex) when(ex is OperationCanceledException or IOException or TimeoutException or InvalidDataException) {}
            if(!stopped)throw new InvalidDataException("trace-stop-unconfirmed");
        }
    }
}
