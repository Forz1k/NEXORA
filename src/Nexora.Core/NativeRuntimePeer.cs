using System.IO.Pipes;
using System.Buffers.Binary;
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

    // Safe fixed diagnostic categories. No process IDs, SID, paths, job
    // fields or personal data leave the boundary. The hosted list-query
    // diagnostic may carry only a bounded numeric Win32 error.
    internal enum ConnectParentReason
    {
        Verified=0,EntryDenied=3,PackageUnavailable=20,JobAbsent=21,JobAbi=22,JobLimitQuery=23,JobLimitLength=24,JobPolicyFlags=25,
        JobActiveLimit=26,JobListQuery=27,JobListLength=28,JobMembership=29,CreatorQuery=31,CreatorInfo=32,ChildTime=33,
        CreatorOpen=34,CreatorGeneration=35,CreatorSession=36,CreatorToken=37,CreatorSid=38,StudioPin=39,CreatorImage=40,
        CreatorExited=41,RetainWait=42,Unexpected=43,ProofUnavailable=44,ProofServerIdentity=45,ProofFrame=46,ProofIo=47,ConsoleAttached=48
    }
    internal sealed class ConnectParentDenied(ConnectParentReason reason,int nativeError=0):UnauthorizedAccessException("Protected Studio owner fence unavailable.")
    {
        internal int DiagnosticCode {get;}=ConnectParentDiagnosticCode(reason,nativeError);
    }
    private const int ListObservationTag=0x50000000,ConsoleObservationTag=0x60000000,ListObservationMask=unchecked((int)0xf0000000);
    internal static int ConnectParentDiagnosticCode(ConnectParentReason reason,int detail) =>
        reason==ConnectParentReason.JobMembership&&(detail&ListObservationMask)==ListObservationTag ? detail :
        (reason is ConnectParentReason.JobListQuery or ConnectParentReason.ProofUnavailable)&&detail is >0 and <=65535 ? ((int)reason<<16)|detail : (int)reason;
    private static int CountByte(uint count)=>(int)Math.Min(count,255u);
    // Numeric console error (when failed), saturated count and HWND
    // presence only. Never return the window handle or process IDs.
    internal static int ConnectConsoleDiagnosticCode(bool windowPresent,uint processCount,int nativeError)=>
        ConsoleObservationTag|(windowPresent?1<<24:0)|(CountByte(processCount)<<16)|
        (processCount==0&&nativeError is >0 and <=65535?nativeError:0);
    internal static bool IsConnectConsoleDenial(int code)=>(code&ListObservationMask)==ConsoleObservationTag&&
        ((code&(1<<24))!=0||((code>>16)&255)!=0);
    private static string CountLabel(int count)=>count==255?"255+":count.ToString(System.Globalization.CultureInfo.InvariantCulture);
    internal static string DescribeConnectParentCode(int code,bool snapshot=false)
    {
        if((code&ListObservationMask)==ConsoleObservationTag)
            return $"reason=48;consoleWindow={((code&(1<<24))!=0)};consoleProcessCount={CountLabel((code>>16)&255)};win32={code&0xffff}";
        if((code&ListObservationMask)==ListObservationTag)
        {
            int fields=(code>>24)&15;
            return (snapshot?"list_observation":"reason=29")+$";assigned={CountLabel(code&255)};listed={CountLabel((code>>8)&255)};firstMatch={(fields&1)!=0};containsCurrent={(fields&2)!=0};completeFit={(fields&4)!=0};active={( (fields&8)!=0 ? CountLabel((code>>16)&255):"unknown")}";
        }
        return (code>>16) is 27 or 44?$"reason={code>>16};win32={code&0xffff}":$"reason={code}";
    }

    // Current-process-only creator ID; no process enumeration, arbitrary
    // PID, environment token, parent override or new launch permission.
    [StructLayout(LayoutKind.Sequential)] private struct BasicProcess
    { public IntPtr ExitStatus,Peb,Affinity,Priority;public nuint Pid,ParentPid; }
    [StructLayout(LayoutKind.Sequential)] private struct BasicJobLimit
    { public long PerProcess,PerJob;public uint Flags;public nuint Minimum,Maximum;public uint ActiveProcesses;public nuint Affinity;public uint Priority,Scheduling; }
    [StructLayout(LayoutKind.Sequential)] private struct JobIo {public ulong A,B,C,D,E,F;}
    [StructLayout(LayoutKind.Sequential)] private struct JobLimit
    { public BasicJobLimit Basic;public JobIo Io;public nuint Process,Job,PeakProcess,PeakJob; }
    [StructLayout(LayoutKind.Sequential)] private struct JobAccounting
    {public long User,Kernel,PeriodUser,PeriodKernel; public uint Faults,Total,Active,Terminated; }
    private const int ConnectJobListBytes=256,ConnectJobListOneMemberBytes=16;
    [DllImport("ntdll.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtQueryInformationProcess(IntPtr process,uint kind,out BasicProcess basic,uint size,out uint returned);
    [DllImport("kernel32.dll",ExactSpelling=true,EntryPoint="GetProcessTimes")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetSelfTimes(IntPtr process,out long creation,out long exit,out long kernel,out long user);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsProcessInJob(IntPtr process,IntPtr job,[MarshalAs(UnmanagedType.Bool)] out bool result);
    [DllImport("kernel32.dll",ExactSpelling=true,EntryPoint="QueryInformationJobObject")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryJobLimit(IntPtr job,int kind,out JobLimit value,uint size,out uint returned);
    [DllImport("kernel32.dll",ExactSpelling=true,EntryPoint="QueryInformationJobObject")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryJobAccounting(IntPtr job,int kind,out JobAccounting value,uint size,out uint returned);
    [DllImport("kernel32.dll",ExactSpelling=true,EntryPoint="IsProcessInJob")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool IsProcessInExactJob(SafeProcessHandle process,SafeFileHandle job,[MarshalAs(UnmanagedType.Bool)] out bool result);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetProcessId(SafeProcessHandle process);
    [DllImport("kernel32.dll",ExactSpelling=true,EntryPoint="QueryInformationJobObject",SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool QueryJobIds(IntPtr job,int kind,IntPtr buffer,uint size,out uint returned);

    // NULL job means the current process's innermost job. The existing
    // protected launcher creates this exact private one-member job before
    // resume; a generic outer runner job alone does not satisfy the gate.
    internal static bool MatchesConnectJob(uint flags,uint activeLimit,uint assigned,uint listed,nuint pid,uint self)=>
        flags==0x2008&&activeLimit==1&&assigned==1&&listed==1&&pid==self&&self!=0;
    // JOBOBJECT_BASIC_PROCESS_ID_LIST is variable-length, even for one
    // admitted child. Use a fixed bounded padded buffer, then accept only a
    // successful complete one-member list with this exact PID. No retry on
    // ERROR_MORE_DATA or use of partial data. x64 DWORD + DWORD + ULONG_PTR.
    internal static bool MatchesConnectJobList(uint flags,uint activeLimit,ReadOnlySpan<byte> buffer,uint bytes,uint self)
    {
        if(bytes<ConnectJobListOneMemberBytes||bytes>buffer.Length||buffer.Length>ConnectJobListBytes)return false;
        uint assigned=BinaryPrimitives.ReadUInt32LittleEndian(buffer),listed=BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
        ulong pid=BinaryPrimitives.ReadUInt64LittleEndian(buffer[8..]);
        return pid<=uint.MaxValue&&MatchesConnectJob(flags,activeLimit,assigned,listed,(nuint)pid,self);
    }
    // Actual hosted evidence showed that NULL JobList/Accounting may
    // report two despite the creator's explicit private job containing one.
    // These local policy checks cannot authorize a monitor on their own.
    internal static bool InConnectOwnerJobPolicy()=>InspectConnectLocalJobPolicy()==ConnectParentReason.Verified;
    private static ConnectParentReason InspectConnectLocalJobPolicy()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||IntPtr.Size!=8||Marshal.SizeOf<JobLimit>()!=144)
            return ConnectParentReason.JobAbi;
        if(!IsProcessInJob(GetCurrentProcess(),IntPtr.Zero,out bool anyJob))return ConnectParentReason.JobLimitQuery;
        if(!anyJob)return ConnectParentReason.JobAbsent;
        if(!QueryJobLimit(IntPtr.Zero,9,out var value,144,out uint limitBytes))return ConnectParentReason.JobLimitQuery;
        if(limitBytes!=144)return ConnectParentReason.JobLimitLength;
        if(value.Basic.Flags!=0x2008)return ConnectParentReason.JobPolicyFlags;
        return value.Basic.ActiveProcesses==1?ConnectParentReason.Verified:ConnectParentReason.JobActiveLimit;
    }
    internal static NativeTelemetryGeneration ConnectCurrentGeneration()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||
            !GetSelfTimes(GetCurrentProcess(),out long creation,out _,out _,out _)||creation<=0)
            throw new ConnectParentDenied(ConnectParentReason.ChildTime);
        return new((uint)Environment.ProcessId,creation);
    }
    internal static NativeTelemetryGeneration ConnectHeldGeneration(SafeProcessHandle process)
    {
        uint pid=GetProcessId(process);
        if(pid==0||WaitForSingleObject(process,0)!=258||!GetProcessTimes(process,out long creation,out _,out _,out _)||creation<=0)
            throw new ConnectParentDenied(ConnectParentReason.CreatorGeneration);
        return new(pid,creation);
    }
    internal static bool IsConnectHeldGenerationLive(SafeProcessHandle process,NativeTelemetryGeneration generation)
    {
        try{return !process.IsInvalid&&!process.IsClosed&&GetProcessId(process)==generation.ProcessId&&
            GetProcessTimes(process,out long creation,out _,out _,out _)&&creation==generation.CreationFileTime&&WaitForSingleObject(process,0)==258;}
        catch(ObjectDisposedException){return false;}
    }
    // Parent-only proof from the exact already-held original job/child
    // handles. No generic endpoint, job duplication or child access to job.
    internal static bool VerifyOwnedConnectChild(SafeFileHandle job,SafeProcessHandle child,NativeTelemetryGeneration generation,out int diagnostic)
    {
        diagnostic=(int)ConnectParentReason.JobMembership;
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||job.IsInvalid||job.IsClosed||!IsConnectHeldGenerationLive(child,generation))return false;
        if(!ProcessIdToSessionId(generation.ProcessId,out uint childSession)||!ProcessIdToSessionId((uint)Environment.ProcessId,out uint ownSession)||childSession!=ownSession)
        {diagnostic=(int)ConnectParentReason.CreatorSession;return false;}
        if(!OpenProcessToken(child,8,out SafeAccessTokenHandle token)){diagnostic=(int)ConnectParentReason.CreatorToken;return false;}
        using(var self=WindowsIdentity.GetCurrent())
        using(token)
        using(var peer=new WindowsIdentity(token.DangerousGetHandle()))
            if(self.User?.Value is not {} sid||!string.Equals(peer.User?.Value,sid,StringComparison.Ordinal))
            {diagnostic=(int)ConnectParentReason.CreatorSid;return false;}
        bool held=false;
        try
        {
            job.DangerousAddRef(ref held);
            if(!IsProcessInExactJob(child,job,out bool exact)||!exact)return false;
            IntPtr handle=job.DangerousGetHandle();
            if(!QueryJobLimit(handle,9,out var value,144,out uint limitBytes)){diagnostic=(int)ConnectParentReason.JobLimitQuery;return false;}
            if(limitBytes!=144){diagnostic=(int)ConnectParentReason.JobLimitLength;return false;}
            if(value.Basic.Flags!=0x2008){diagnostic=(int)ConnectParentReason.JobPolicyFlags;return false;}
            if(value.Basic.ActiveProcesses!=1){diagnostic=(int)ConnectParentReason.JobActiveLimit;return false;}
            if(!ReadConnectJobList(handle,out byte[] list,out uint bytes,out int error))
            {diagnostic=ConnectParentDiagnosticCode(ConnectParentReason.JobListQuery,error);return false;}
            uint? active=ReadActiveAccounting(handle);
            diagnostic=ObserveConnectJobList(list,bytes,generation.ProcessId,active);
            if(!MatchesConnectJobList(value.Basic.Flags,value.Basic.ActiveProcesses,list,bytes,generation.ProcessId)||active!=1)return false;
            return !job.IsClosed&&IsProcessInExactJob(child,job,out bool confirmed)&&confirmed&&IsConnectHeldGenerationLive(child,generation);
        }
        catch(ObjectDisposedException){return false;}
        finally{if(held)job.DangerousRelease();}
    }
    // Fixed generation-derived local rendezvous only, with the original
    // read/write mask that excludes append / create pipe instance rights.
    internal static NamedPipeClientStream? OpenConnectProofClient(string name,out int nativeError)
    {
        nativeError=0;if(!ConnectParentProof.IsValidName(name))return null;
        var pipe=OpenPipe(@"\\.\pipe\"+name,0x0012019B,0,IntPtr.Zero,3,0x40110000,IntPtr.Zero);
        if(pipe.IsInvalid){nativeError=Marshal.GetLastPInvokeError();pipe.Dispose();return null;}
        try{return new NamedPipeClientStream(PipeDirection.InOut,true,true,pipe);}
        catch{pipe.Dispose();throw;}
    }
    internal static bool IsConnectProofServer(SafePipeHandle pipe,NativeRuntimeGenerationFence creator)=>
        creator.IsLive&&GetNamedPipeServerProcessId(pipe,out uint pid)&&pid==creator.Generation.ProcessId&&creator.IsLive;
    private static bool ReadConnectJobList(IntPtr job,out byte[] buffer,out uint bytes,out int nativeError)
    {
        nativeError=0;buffer=new byte[ConnectJobListBytes];
        var pinned=GCHandle.Alloc(buffer,GCHandleType.Pinned);
        try
        {
            if(QueryJobIds(job,3,pinned.AddrOfPinnedObject(),(uint)buffer.Length,out bytes))return true;
            nativeError=Marshal.GetLastPInvokeError();return false;
        }
        finally{pinned.Free();}
    }
    private static uint? ReadActiveAccounting(IntPtr job)=>Marshal.SizeOf<JobAccounting>()==48&&
        QueryJobAccounting(job,1,out var accounting,48,out uint bytes)&&bytes==48?accounting.Active:null;
    // Coarse observation code has only saturated counts and three booleans,
    // plus active accounting availability. Do not retain or print any PID.
    internal static int ObserveConnectJobList(ReadOnlySpan<byte> buffer,uint bytes,uint self,uint? active)
    {
        if(bytes<8||bytes>buffer.Length||buffer.Length>ConnectJobListBytes)return (int)ConnectParentReason.JobListLength;
        uint assigned=BinaryPrimitives.ReadUInt32LittleEndian(buffer),listed=BinaryPrimitives.ReadUInt32LittleEndian(buffer[4..]);
        uint slots=(bytes-8)/8;
        bool first=listed>0&&slots>0&&BinaryPrimitives.ReadUInt64LittleEndian(buffer[8..])==self;
        bool any=false;
        for(int i=0;i<Math.Min(listed,slots);i++)if(BinaryPrimitives.ReadUInt64LittleEndian(buffer[(8+i*8)..])==self){any=true;break;}
        int flags=(first?1:0)|(any?2:0)|(assigned==listed&&listed<=slots?4:0)|(active.HasValue?8:0);
        return ListObservationTag|(flags<<24)|(CountByte(active??0)<<16)|(CountByte(listed)<<8)|CountByte(assigned);
    }
    // Hosted-only read-only comparison from the parent already holding its
    // exact private job and exact created child. No handle transfer, new
    // process access, arbitrary argument, or production permission.
    internal static int ObserveOwnedConnectJobHosted(SafeFileHandle job,SafeProcessHandle child)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||System.Reflection.Assembly.GetEntryAssembly()?.GetName().Name!="Nexora"||
            Environment.GetCommandLineArgs()[1..] is not ["--qa-connect-launch-hosted","--data-dir",_]||job.IsInvalid||job.IsClosed||child.IsInvalid||child.IsClosed)
            return (int)ConnectParentReason.EntryDenied;
        bool held=false;
        try
        {
            job.DangerousAddRef(ref held);
            uint expected=GetProcessId(child);
            if(expected==0||!IsProcessInExactJob(child,job,out bool exact)||!exact)return (int)ConnectParentReason.JobMembership;
            IntPtr handle=job.DangerousGetHandle();
            if(!QueryJobLimit(handle,9,out var value,144,out uint limitBytes))return (int)ConnectParentReason.JobLimitQuery;
            if(limitBytes!=144)return (int)ConnectParentReason.JobLimitLength;
            if(value.Basic.Flags!=0x2008)return (int)ConnectParentReason.JobPolicyFlags;
            if(value.Basic.ActiveProcesses!=1)return (int)ConnectParentReason.JobActiveLimit;
            if(!ReadConnectJobList(handle,out byte[] buffer,out uint listBytes,out int nativeError))
                return ConnectParentDiagnosticCode(ConnectParentReason.JobListQuery,nativeError);
            return ObserveConnectJobList(buffer,listBytes,expected,ReadActiveAccounting(handle));
        }
        catch(Exception ex) when(ex is InvalidOperationException or UnauthorizedAccessException or NotSupportedException or EntryPointNotFoundException or DllNotFoundException or System.ComponentModel.Win32Exception)
        {return (int)ConnectParentReason.Unexpected;}
        finally{if(held)job.DangerousRelease();}
    }
    // Exact creator identity for the one-shot proof only. Local job policy
    // and creator identity without the authenticated parent reply grant nothing.
    internal static NativeRuntimeGenerationFence RetainConnectStudioCreatorForProof(NativeRuntimePackagePin scoped)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||Marshal.SizeOf<BasicProcess>()!=48)
            throw new ConnectParentDenied(ConnectParentReason.JobAbi);
        var job=InspectConnectLocalJobPolicy();
        if(job!=ConnectParentReason.Verified)throw new ConnectParentDenied(job);
        var selfProcess=GetCurrentProcess();uint selfPid=(uint)Environment.ProcessId;
        if(NtQueryInformationProcess(selfProcess,0,out var basic,48,out uint returned)!=0||returned!=48)
            throw new ConnectParentDenied(ConnectParentReason.CreatorQuery);
        if(basic.Pid!=selfPid||basic.ParentPid==0||basic.ParentPid>uint.MaxValue||basic.ParentPid==selfPid)
            throw new ConnectParentDenied(ConnectParentReason.CreatorInfo);
        if(!GetSelfTimes(selfProcess,out long childCreation,out _,out _,out _)||childCreation<=0)
            throw new ConnectParentDenied(ConnectParentReason.ChildTime);
        uint parentPid=(uint)basic.ParentPid;
        using var parent=OpenProcess(0x00101000u,false,parentPid);
        if(parent.IsInvalid)throw new ConnectParentDenied(ConnectParentReason.CreatorOpen);
        if(WaitForSingleObject(parent,0)!=258||!GetProcessTimes(parent,out long creation,out _,out _,out _)||creation<=0||creation>childCreation)
            throw new ConnectParentDenied(ConnectParentReason.CreatorGeneration);
        if(!ProcessIdToSessionId(parentPid,out uint parentSession)||!ProcessIdToSessionId(selfPid,out uint session)||parentSession!=session)
            throw new ConnectParentDenied(ConnectParentReason.CreatorSession);
        if(!OpenProcessToken(parent,8,out SafeAccessTokenHandle token))throw new ConnectParentDenied(ConnectParentReason.CreatorToken);
        using(var self=WindowsIdentity.GetCurrent())
        using(token)
        using(var owner=new WindowsIdentity(token.DangerousGetHandle()))
            if(self.User?.Value is not {} sid||!string.Equals(owner.User?.Value,sid,StringComparison.Ordinal))
                throw new ConnectParentDenied(ConnectParentReason.CreatorSid);
        // Both plain same-slot apphost and managed entry are checked while
        // the closed package's ancestor directories are already held.
        try
        {
            string expected=scoped.ConnectStudioExe(),assembly=Path.ChangeExtension(expected,".dll");
            using var apphost=NativeRuntimePackagePin.PinPackageFile(expected);
            using var managed=NativeRuntimePackagePin.PinPackageFile(assembly);
            _=WindowsCatalogFile.ReadIdentity(apphost,expected,true);
            _=WindowsCatalogFile.ReadIdentity(managed,assembly,true);
            var image=new StringBuilder(1024);uint length=(uint)image.Capacity;
            if(!QueryFullProcessImageNameW(parent,0,image,ref length)||!string.Equals(image.ToString(),expected,StringComparison.OrdinalIgnoreCase))
                throw new ConnectParentDenied(ConnectParentReason.CreatorImage);
            if(WaitForSingleObject(parent,0)!=258)throw new ConnectParentDenied(ConnectParentReason.CreatorExited);
            job=InspectConnectLocalJobPolicy();if(job!=ConnectParentReason.Verified)throw new ConnectParentDenied(job);
            scoped.RequireActive();
            try{return RetainWaitOnly(parent,new NativeTelemetryGeneration(parentPid,creation));}
            catch(Exception ex) when(ex is InvalidDataException or System.ComponentModel.Win32Exception or ObjectDisposedException)
            {throw new ConnectParentDenied(ConnectParentReason.RetainWait);}
        }
        catch(ConnectParentDenied){throw;}
        catch(Exception ex) when(ex is IOException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or ArgumentException or System.Security.SecurityException)
        {throw new ConnectParentDenied(ConnectParentReason.StudioPin);}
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
