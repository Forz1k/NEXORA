using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

// Shared local peer verification only. The internal transport also serves the
// existing Studio lifecycle; it is not an exported command/remote API.
internal sealed class NativeRuntimePeer : IDisposable
{
    private readonly SafeProcessHandle server;
    internal uint Pid { get; }
    internal NamedPipeClientStream Stream { get; }
    internal SafeProcessHandle ProcessHandle => server;
    private NativeRuntimePeer(SafePipeHandle pipe, SafeProcessHandle server, uint pid)
    {
        this.server = server;
        Pid = pid;
        Stream = new NamedPipeClientStream(PipeDirection.InOut, true, true, pipe);
    }
    internal static bool ValidTicket(string ticket) => ticket.Length == 32 &&
        ticket.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafePipeHandle OpenPipe(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ProcessIdToSessionId(uint pid, out uint session);
    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, StringBuilder name, ref uint capacity);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetProcessTimes(SafeProcessHandle process, out long creation, out long exit, out long kernel, out long user);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);
    [DllImport("advapi32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(SafeProcessHandle process, uint access, out SafeAccessTokenHandle token);


    internal static NativeRuntimePeer? Open(NativeRuntimePackagePin scoped, string ticket, bool waitable = false)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19045)) throw new NotSupportedException("Windows local Runtime only.");
        scoped.RequireActive();
        using var self = WindowsIdentity.GetCurrent();
        string owner = self.User?.Value ?? throw new InvalidDataException("Windows user SID unavailable.");
        if (!ProcessIdToSessionId((uint)Environment.ProcessId, out uint session))
            throw new InvalidDataException("Windows session identity unavailable.");
        if (!NativeRuntimePeer.ValidTicket(ticket)) throw new ArgumentException("Unsupported Runtime channel key.");
        string name = $@"\\.\pipe\NEXORA.V13.{owner}.{session}.{ticket}";
        // No GENERIC_WRITE / append-data / new-instance access. Security identification,
        // not impersonation; all operations bounded through asynchronous framing.
        SafePipeHandle pipe = OpenPipe(name, 0x0012019B, 0, IntPtr.Zero, 3, 0x40110000, IntPtr.Zero);
        if (pipe.IsInvalid)
        {
            int win32 = Marshal.GetLastPInvokeError();
            pipe.Dispose();
            if (win32 is 2 or 231 or 233) return null;
            throw new UnauthorizedAccessException("Could not establish an authorized local Runtime connection.");
        }
        SafeProcessHandle? process = null;
        try
        {
            if (!GetNamedPipeServerProcessId(pipe, out uint pid) || pid == 0 || !ProcessIdToSessionId(pid, out uint peerSession) || peerSession != session)
                throw new UnauthorizedAccessException("Runtime peer is not in this Windows session.");
            process = OpenProcess(waitable ? 0x00101000u : 0x1000u, false, pid);
            if (process.IsInvalid || !OpenProcessToken(process, 8, out SafeAccessTokenHandle token))
                throw new UnauthorizedAccessException("Could not verify the Runtime peer token.");
            using (token)
            using (var peer = new WindowsIdentity(token.DangerousGetHandle()))
                if (!string.Equals(peer.User?.Value, owner, StringComparison.Ordinal))
                    throw new UnauthorizedAccessException("Runtime peer Windows user differs.");
            var module = new StringBuilder(1024);
            uint length = (uint)module.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, module, ref length) ||
                !string.Equals(module.ToString(), scoped.PathName, StringComparison.OrdinalIgnoreCase) ||
                !GetNamedPipeServerProcessId(pipe, out uint confirmed) || confirmed != pid)
                throw new UnauthorizedAccessException("Runtime peer is not the verified packaged executable.");
            var channel = new NativeRuntimePeer(pipe, process, pid);
            process = null;
            return channel;
        }
        catch { pipe.Dispose(); throw; }
        finally { process?.Dispose(); }
    }

    internal long CreationFileTime()
    {
        if (!GetProcessTimes(server, out long creation, out _, out _, out _) || creation <= 0)
            throw new InvalidDataException("Could not pin Runtime process generation.");
        return creation;
    }

    [DllImport("kernel32.dll", ExactSpelling=true,SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool DuplicateHandle(IntPtr sourceProcess,SafeProcessHandle sourceHandle,IntPtr targetProcess,out SafeProcessHandle target,uint access,bool inherit,uint options);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetCurrentProcess();

    // Current-process-only creator ID; no process enumeration, arbitrary
    // PID, environment token, parent override or new launch permission.
    [StructLayout(LayoutKind.Sequential)] private struct BasicProcess
    { public IntPtr ExitStatus,Peb,Affinity,Priority;public nuint Pid,ParentPid; }
    [StructLayout(LayoutKind.Sequential)] private struct BasicJobLimit
    { public long PerProcess,PerJob;public uint Flags;public nuint Minimum,Maximum;public uint ActiveProcesses;public nuint Affinity;public uint Priority,Scheduling; }
    [StructLayout(LayoutKind.Sequential)] private struct JobIo {public ulong A,B,C,D,E,F;}
    [StructLayout(LayoutKind.Sequential)] private struct JobLimit
    { public BasicJobLimit Basic;public JobIo Io;public nuint Process,Job,PeakProcess,PeakJob; }
    [StructLayout(LayoutKind.Sequential)] private struct JobIds
    { public uint Assigned,Listed;public nuint Pid; }
    [DllImport("ntdll.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryInformationProcess(IntPtr process,uint kind,out BasicProcess basic,uint size,out uint returned);
    [DllImport("kernel32.dll",ExactSpelling=true,EntryPoint="GetProcessTimes")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetSelfTimes(IntPtr process,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll",ExactSpelling=true,EntryPoint="QueryInformationJobObject")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryJobLimit(IntPtr job,int kind,out JobLimit value,uint size,out uint returned);
    [DllImport("kernel32.dll",ExactSpelling=true,EntryPoint="QueryInformationJobObject")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryJobIds(IntPtr job,int kind,out JobIds value,uint size,out uint returned);

    // NULL job means the current process's innermost job. The existing
    // protected launcher creates this exact private one-member job before
    // resume; a generic outer runner job alone does not satisfy the gate.
    internal static bool MatchesConnectJob(uint flags,uint activeLimit,uint assigned,uint listed,nuint pid,uint self)=>
        flags==0x2008&&activeLimit==1&&assigned==1&&listed==1&&pid==self&&self!=0;
    internal static bool InConnectOwnerJob()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||IntPtr.Size!=8||Marshal.SizeOf<JobLimit>()!=144||Marshal.SizeOf<JobIds>()!=16)return false;
        return QueryJobLimit(IntPtr.Zero,9,out var value,144,out uint limitBytes)&&limitBytes==144&&
            QueryJobIds(IntPtr.Zero,3,out var ids,16,out uint listBytes)&&listBytes==16&&
            MatchesConnectJob(value.Basic.Flags,value.Basic.ActiveProcesses,ids.Assigned,ids.Listed,ids.Pid,(uint)Environment.ProcessId);
    }
    internal static NativeRuntimeGenerationFence RetainConnectStudioParent(NativeRuntimePackagePin scoped)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||Marshal.SizeOf<BasicProcess>()!=48||!InConnectOwnerJob())
            throw new UnauthorizedAccessException("Protected Studio owner job unavailable.");
        var selfProcess=GetCurrentProcess();uint selfPid=(uint)Environment.ProcessId;
        if(NtQueryInformationProcess(selfProcess,0,out var basic,48,out uint returned)!=0||returned!=48||basic.Pid!=selfPid||
            basic.ParentPid==0||basic.ParentPid>uint.MaxValue||basic.ParentPid==selfPid||
            !GetSelfTimes(selfProcess,out long childCreation,out _,out _,out _)||childCreation<=0)
            throw new UnauthorizedAccessException("Studio creator identity unavailable.");
        uint parentPid=(uint)basic.ParentPid;
        using var parent=OpenProcess(0x00101000u,false,parentPid);
        if(parent.IsInvalid||WaitForSingleObject(parent,0)!=258||!GetProcessTimes(parent,out long creation,out _,out _,out _)||creation<=0||creation>childCreation||
            !ProcessIdToSessionId(parentPid,out uint parentSession)||!ProcessIdToSessionId(selfPid,out uint session)||parentSession!=session||
            !OpenProcessToken(parent,8,out SafeAccessTokenHandle token))
            throw new UnauthorizedAccessException("Studio creator generation unavailable.");
        using(var self=WindowsIdentity.GetCurrent())
        using(token)
        using(var owner=new WindowsIdentity(token.DangerousGetHandle()))
            if(self.User?.Value is not {} sid||!string.Equals(owner.User?.Value,sid,StringComparison.Ordinal))
                throw new UnauthorizedAccessException("Studio creator user differs.");
        // Both plain same-slot apphost and managed entry are checked while
        // the closed package's ancestor directories are already held.
        string expected=scoped.ConnectStudioExe(),assembly=Path.ChangeExtension(expected,".dll");
        using var apphost=NativeRuntimePackagePin.PinPackageFile(expected);
        using var managed=NativeRuntimePackagePin.PinPackageFile(assembly);
        _=WindowsCatalogFile.ReadIdentity(apphost,expected,true);
        _=WindowsCatalogFile.ReadIdentity(managed,assembly,true);
        var image=new StringBuilder(1024);uint length=(uint)image.Capacity;
        if(!QueryFullProcessImageNameW(parent,0,image,ref length)||!string.Equals(image.ToString(),expected,StringComparison.OrdinalIgnoreCase)||
            WaitForSingleObject(parent,0)!=258||!InConnectOwnerJob())
            throw new UnauthorizedAccessException("Studio creator is not the fixed live slot owner.");
        scoped.RequireActive();
        return RetainWaitOnly(parent,new NativeTelemetryGeneration(parentPid,creation));
    }

    internal NativeRuntimeGenerationFence RetainGeneration(NativeTelemetryGeneration generation)
    {
        if(generation.ProcessId!=Pid||generation.CreationFileTime!=CreationFileTime()||!IsLive())
            throw new InvalidDataException("Runtime peer generation changed.");
        return RetainWaitOnly(server,generation);
    }
    private static NativeRuntimeGenerationFence RetainWaitOnly(SafeProcessHandle process,NativeTelemetryGeneration generation)
    {
        // Retain only SYNCHRONIZE access from the exact already authenticated
        // process. No PID reopen, process control, wait thread or callback.
        if(!DuplicateHandle(GetCurrentProcess(),process,GetCurrentProcess(),out var handle,0x00100000u,false,0)||handle.IsInvalid)
        {handle?.Dispose();throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());}
        try
        {
            var fence=new NativeRuntimeGenerationFence(handle,generation);
            if(!fence.IsLive)throw new InvalidDataException("Runtime peer already exited.");
            return fence;
        }
        catch{handle.Dispose();throw;}
    }

    internal bool IsLive()
    {
        // Caller opened the exact same process object with SYNCHRONIZE.
        uint wait = WaitForSingleObject(server, 0);
        if (wait is not (0 or 258)) throw new InvalidDataException("Cannot prove Runtime process lifetime.");
        return wait == 258;
    }
    public void Dispose()
    {
        try { Stream.Dispose(); }
        finally { server.Dispose(); }
    }
}


// Retained exact original wait-only process handle. Checks only when a
// grant/status/read is requested; no timer, thread, process lookup or action.
internal sealed class NativeRuntimeGenerationFence(SafeProcessHandle handle,NativeTelemetryGeneration generation):IDisposable
{
    internal NativeTelemetryGeneration Generation {get;}=generation;
    internal bool IsLive
    {
        get{try{return !handle.IsClosed&&!handle.IsInvalid&&WaitForSingleObject(handle,0)==258;}catch(ObjectDisposedException){return false;}}
    }
    public void Dispose()=>handle.Dispose();
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint WaitForSingleObject(SafeProcessHandle process,uint milliseconds);
}
