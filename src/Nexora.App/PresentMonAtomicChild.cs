using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
namespace Nexora.App;

// No arbitrary program, command, path from UI, or inherited job/STDIN. See ConnectOwnedProcess for the existing
// atomic PROC_THREAD_ATTRIBUTE_JOB_LIST policy; here only three explicitly allowed pipe handles are inherited.
internal sealed class PresentMonAtomicChild : IDisposable
{
    private SafeFileHandle? job;
    private SafeProcessHandle? process;
    internal StreamReader Output {get; private set;}=null!;
    internal StreamReader Error {get; private set;}=null!;
    internal bool Exited=>process is {IsClosed:false} && WaitForSingleObject(process,0)==0;
    internal int Code=>process is {IsClosed:false} && GetExitCodeProcess(process,out var c)?unchecked((int)c):-1;
    private static Win32Exception Fail()=>new(Marshal.GetLastPInvokeError());
    [StructLayout(LayoutKind.Sequential)] private struct Sec {internal uint Length; internal IntPtr Descriptor;internal int Inherit;}
    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool CreatePipe(out SafeFileHandle read,out SafeFileHandle write,ref Sec security,uint bytes);
    [DllImport("kernel32.dll",ExactSpelling=true,SetLastError=true),DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool SetHandleInformation(SafeFileHandle h,uint mask,uint flags);
    private sealed class Pipe:IDisposable
    {
        internal readonly SafeFileHandle Read,Write;
        internal Pipe(bool inheritRead){
            var s=new Sec{Length=(uint)Marshal.SizeOf<Sec>(),Inherit=1};
            if(!CreatePipe(out Read,out Write,ref s,16384))throw Fail();
            if(!SetHandleInformation(inheritRead?Write:Read,1,0)){Dispose();throw Fail();}
        }
        public void Dispose(){Read.Dispose();Write.Dispose();}
    }
    private static StreamReader Take(SafeFileHandle h)
    {
        var owned=new SafeFileHandle(h.DangerousGetHandle(),true);
        h.SetHandleAsInvalid(); // transfer single ownership into the bounded sync pipe reader
        try{return new StreamReader(new FileStream(owned,FileAccess.Read,4096,false),new UTF8Encoding(false,true));}
        catch{owned.Dispose();throw;}
    }
    internal static PresentMonAtomicChild LaunchShort(string pinned,int pid,string ownedTrace,Func<bool> valid)=>
        LaunchFixed(pinned,pid,ownedTrace,valid,30);
#if NEXORA_PM_WATCH_QA
    internal static PresentMonAtomicChild Launch(string pinned,int pid,string ownedTrace,Func<bool> valid)=>
        LaunchFixed(pinned,pid,ownedTrace,valid,600);
#endif
#if NEXORA_PM_V2_QA
    internal static PresentMonAtomicChild LaunchV2SourceQa(string pinned,int pid,string ownedTrace,Func<bool> valid)=>
        LaunchFixed(pinned,pid,ownedTrace,valid,30,true);
#endif
    private static PresentMonAtomicChild LaunchFixed(string pinned,int pid,string ownedTrace,Func<bool> valid,int seconds
#if NEXORA_PM_V2_QA
        , bool v2=false
#endif
        )
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045) || !Environment.Is64BitProcess || pid<=0 ||
            !string.Equals(pinned,Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"NEXORA-PresentMon",PresentMonGameCapture.Asset),StringComparison.OrdinalIgnoreCase) ||
            !ownedTrace.StartsWith("NEXORA-LIVE-",StringComparison.Ordinal) || ownedTrace.Length!=44 ||
            !Guid.TryParseExact(ownedTrace.AsSpan(12),"N",out _))throw new InvalidDataException("long-source-scope");
        if(Marshal.SizeOf<StartupEx>()!=112 || Marshal.SizeOf<ExtendedLimit>()!=144)throw new NotSupportedException();
        var result=new PresentMonAtomicChild();
        try{
            result.job=CreateJobObjectW(IntPtr.Zero,null);
            var limit=new ExtendedLimit{Basic=new BasicLimit{Flags=0x2008,ActiveProcesses=1}};
            if(result.job.IsInvalid || !SetInformationJobObject(result.job,9,ref limit,144))throw Fail();
            using var input=new Pipe(true);using var output=new Pipe(false);using var error=new Pipe(false);
            using var childThread=result.Spawn(pinned,pid,ownedTrace,input.Read,output.Write,error.Write,seconds
#if NEXORA_PM_V2_QA
                ,v2
#endif
                );
            var actual=new StringBuilder(1024);uint len=1024;
            if(!IsProcessInJob(result.process!,result.job,out bool assigned)||!assigned ||
                !QueryFullProcessImageNameW(result.process!,0,actual,ref len) ||
                !string.Equals(actual.ToString(),pinned,StringComparison.OrdinalIgnoreCase) || !valid())throw new InvalidDataException("suspended-child-scope");
            result.Output=Take(output.Read);result.Error=Take(error.Read);
            if(ResumeThread(childThread)!=1)throw Fail();
            return result;
        }catch{result.Dispose();throw;}
    }
    private SafeFileHandle Spawn(string exe,int pid,string trace,SafeFileHandle stdin,SafeFileHandle stdout,SafeFileHandle stderr,int seconds
#if NEXORA_PM_V2_QA
        , bool v2
#endif
        )
    {
        nuint bytes=0;_=InitializeProcThreadAttributeList(IntPtr.Zero,2,0,ref bytes);
        if(bytes is 0 or >65536)throw Fail();
        IntPtr attr=Marshal.AllocHGlobal((int)bytes),handles=Marshal.AllocHGlobal(IntPtr.Size*4);bool init=false;
        GCHandle env=default;
        try{
            if(!InitializeProcThreadAttributeList(attr,2,0,ref bytes))throw Fail();init=true;
            Marshal.WriteIntPtr(handles,stdin.DangerousGetHandle());Marshal.WriteIntPtr(handles,IntPtr.Size,stdout.DangerousGetHandle());
            Marshal.WriteIntPtr(handles,2*IntPtr.Size,stderr.DangerousGetHandle());Marshal.WriteIntPtr(handles,3*IntPtr.Size,job!.DangerousGetHandle());
            if(!UpdateProcThreadAttribute(attr,0,0x20002,handles,(nuint)(3*IntPtr.Size),0,0) ||
               !UpdateProcThreadAttribute(attr,0,0x2000D,handles+3*IntPtr.Size,(nuint)IntPtr.Size,0,0))throw Fail();
            var startup=new StartupEx{Info=new Startup{Size=112,Flags=0x100,Input=stdin.DangerousGetHandle(),Output=stdout.DangerousGetHandle(),Error=stderr.DangerousGetHandle()},Attributes=attr};
            string windir=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            env=GCHandle.Alloc(($"PATH={Environment.SystemDirectory}\0SystemRoot={windir}\0WINDIR={windir}\0\0").ToCharArray(),GCHandleType.Pinned);
            var cmd=new StringBuilder($"\"{exe}\" --process_id {pid.ToString(CultureInfo.InvariantCulture)} --session_name {trace} --v1_metrics --qpc_time --output_stdout --no_console_stats --no_track_display --no_track_input --no_track_gpu --timed {seconds.ToString(CultureInfo.InvariantCulture)} --terminate_after_timed --terminate_on_proc_exit");
#if NEXORA_PM_V2_QA
            if(v2){
                if(seconds!=30)throw new InvalidDataException("source-scope");
                string probe=Environment.GetEnvironmentVariable("NEXORA_DISPLAY_PROBE")??"";
                string metric=probe switch {"v1-display"=>"--v1_metrics","v2-no-frame-type"=>"--v2_metrics", _=>throw new InvalidDataException("display-probe-mode")};
                cmd=new StringBuilder($"\"{exe}\" --process_id {pid.ToString(CultureInfo.InvariantCulture)} --session_name {trace} {metric} --qpc_time --output_stdout --no_console_stats --no_track_input --no_track_gpu --timed 30 --terminate_after_timed --terminate_on_proc_exit");
            }
#endif
            if(!CreateProcessW(exe,cmd,0,0,true,0x08080404,env.AddrOfPinnedObject(),Environment.SystemDirectory,ref startup,out var c))throw Fail();
            process=new SafeProcessHandle(c.Process,true);return new SafeFileHandle(c.Thread,true);
        }finally{
            if(init)DeleteProcThreadAttributeList(attr);Marshal.FreeHGlobal(attr);Marshal.FreeHGlobal(handles);
            if(env.IsAllocated)env.Free();GC.KeepAlive(stdin);GC.KeepAlive(stdout);GC.KeepAlive(stderr);GC.KeepAlive(job);
        }
    }
    internal bool Stop(){
        job?.Dispose();job=null;
        return process is null || process.IsClosed || WaitForSingleObject(process,2500)==0;
    }
    public void Dispose(){_=Stop();Output?.Dispose();Error?.Dispose();process?.Dispose();process=null;}
    [StructLayout(LayoutKind.Sequential)] private struct BasicLimit
    {
        public long PerProcess, PerJob; public uint Flags; public nuint Minimum, Maximum;
        public uint ActiveProcesses; public nuint Affinity; public uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong A,B,C,D,E,F; }
    [StructLayout(LayoutKind.Sequential)] private struct ExtendedLimit
    { public BasicLimit Basic; public IoCounters Io; public nuint Process, Job, PeakProcess, PeakJob; }
    [StructLayout(LayoutKind.Sequential)] private struct Startup
    {
        public uint Size; public IntPtr Reserved, Desktop, Title; public uint X,Y,XSize,YSize,XChars,YChars,Fill,Flags;
        public ushort Show, Reserved2; public IntPtr Extra, Input, Output, Error;
    }
    [StructLayout(LayoutKind.Sequential)] private struct StartupEx { public Startup Info; public IntPtr Attributes; }
    [StructLayout(LayoutKind.Sequential)] private struct Created
    { public IntPtr Process,Thread; public uint Id,ThreadId; }

    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimit limits, uint size);
    [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsProcessInJob(SafeProcessHandle process, SafeFileHandle job, [MarshalAs(UnmanagedType.Bool)] out bool result);
    [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool InitializeProcThreadAttributeList(IntPtr list,uint count,uint flags,ref nuint bytes);
    [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool UpdateProcThreadAttribute(IntPtr list,uint flags,nuint attribute,IntPtr value,nuint size,IntPtr previous,IntPtr returned);
    [DllImport("kernel32.dll", ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool CreateProcessW(string application, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity,
        [MarshalAs(UnmanagedType.Bool)] bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupEx startup, out Created created);
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder path, ref uint length);
    [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint ResumeThread(SafeFileHandle thread);
    [DllImport("kernel32.dll", ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
    [DllImport("kernel32.dll", ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetExitCodeProcess(SafeProcessHandle process,out uint code);

}
