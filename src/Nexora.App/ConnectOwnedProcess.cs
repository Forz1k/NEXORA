using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Nexora.Core;

namespace Nexora.App;

// One explicitly owned process. Suspended create in a bounded private job,
// then resume the verified exact file. No process enumeration, shell, inherited
// handles or commands supplied by the UI. The parent job dies on Studio crash.
internal sealed class ConnectOwnedProcess : IDisposable
{
    private SafeFileHandle? job;
    private SafeProcessHandle? process;
    private ConnectPackagePin? pin;
    private ConnectParentProof.Server? parentProof;
    internal System.Threading.Tasks.Task<ConnectParentProof.ServerOutcome> ParentProofCompletion {get;private set;}=
        System.Threading.Tasks.Task.FromResult(ConnectParentProof.ServerOutcome.Unavailable);
    internal bool HostedForeignProofDenied {get;private set;}
    internal string ParentProofStartReceipt {get;private set;}="not_requested";
    internal int ParentProofJobDiagnostic=>parentProof?.JobDiagnostic??3;
    private bool assigned;
    internal bool LaunchConfirmed { get; private set; }
    internal bool JobMembershipConfirmed => assigned;
    internal bool ExitVerified { get; private set; }
    internal int HostedJobSuspendedDiagnostic {get;private set;}=3;
    internal int HostedJobResumedDiagnostic {get;private set;}=3;
    internal bool StopRequested { get; private set; }
    internal System.Threading.Tasks.Task<int?> Exit { get; }

    internal ConnectOwnedProcess(ConnectPackagePin verified, Func<bool> permitResume,bool windowed=false):this(verified,permitResume,windowed,false,false){}

    // Closed alternative only for the existing explicitly selected, isolated
    // hosted launch fixture; never a general argument or runtime permission.
    internal static ConnectOwnedProcess VerifyHostedParentFence(ConnectPackagePin verified,Func<bool> permitResume,bool foreignPeer=false,bool attachedConsole=false)
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||
            Environment.GetCommandLineArgs()[1..] is not ["--qa-connect-launch-hosted","--data-dir",_])
            throw new InvalidOperationException("Isolated hosted Connect parent proof required.");
        if(foreignPeer&&attachedConsole)throw new InvalidOperationException("Distinct closed hosted diagnostics required.");
        return new ConnectOwnedProcess(verified,permitResume,!attachedConsole,true,foreignPeer);
    }

    private ConnectOwnedProcess(ConnectPackagePin verified,Func<bool> permitResume,bool windowed,bool hostedParentProof,bool foreignProofPeer)
    {
        verified.RequireActive();
        pin = verified;
        try
        {
            if (Marshal.SizeOf<Startup>() != 104 || Marshal.SizeOf<StartupEx>() != 112 || Marshal.SizeOf<Created>() != 24 || Marshal.SizeOf<ExtendedLimit>() != 144)
                throw new InvalidDataException("Unsupported Connect launch layout.");
            job = CreateJobObjectW(IntPtr.Zero, null);
            if (job.IsInvalid) throw new Win32Exception(Marshal.GetLastPInvokeError());
            var limits = new ExtendedLimit { Basic = new BasicLimit { Flags = 0x2000 | 0x8, ActiveProcesses = 1 } }; // KILL_ON_JOB_CLOSE, one process
            if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimit>()))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            Created created = CreateSuspended(verified,job,windowed,hostedParentProof);
            process = new SafeProcessHandle(created.Process, ownsHandle: true);
            using var thread = new SafeFileHandle(created.Thread, ownsHandle: true);
            var actual = new StringBuilder(1024);
            uint length = (uint)actual.Capacity;
            if (!IsProcessInJob(process, job, out assigned) || !assigned ||
                !QueryFullProcessImageNameW(process, 0, actual, ref length) ||
                !string.Equals(actual.ToString(), verified.ExePath, StringComparison.OrdinalIgnoreCase))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            verified.Recheck();
            if(hostedParentProof)HostedJobSuspendedDiagnostic=NativeRuntimePeer.ObserveOwnedConnectJobHosted(job,process);
            if (!permitResume()) RequestStop();
            else
            {
                // The exact private job and suspended child already exist. A
                // single local parent proof may now be offered for the separate
                // windowed route. Failure denies windowed setup and listener;
                // ordinary console pairing is independent. Hosted ordinary
                // setup refusal still has no pipe at all.
                bool hosted=Environment.GetEnvironmentVariable("GITHUB_ACTIONS")=="true"&&
                    Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")=="github-hosted";
                if(windowed&&(!hosted||hostedParentProof))
                {
                    parentProof=ConnectParentProof.Server.TryStart(verified,job,process,out string startReceipt);ParentProofStartReceipt=startReceipt;
                    if(parentProof is not null)
                    {
                        ParentProofCompletion=parentProof.Completion;
                        if(hostedParentProof&&foreignProofPeer)HostedForeignProofDenied=parentProof.RejectForeignPeerBeforeResumeHosted();
                    }
                }
                // Recheck the existing authorization immediately before resume.
                if(!permitResume())RequestStop();
                else
                {
                    if (ResumeThread(thread) != 1) throw new Win32Exception(Marshal.GetLastPInvokeError());
                    LaunchConfirmed = true;
                    if(hostedParentProof)HostedJobResumedDiagnostic=NativeRuntimePeer.ObserveOwnedConnectJobHosted(job,process);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException)
        {
            if (process is null || process.IsInvalid)
            { job?.Dispose(); process?.Dispose(); pin.Dispose(); pin = null; throw; }
            // Creation succeeded. Keep the exact original native handle and
            // all file pins even if termination/exit cannot be confirmed.
            // No second launch while this object still owns an uncertain child.
            RequestStop();
        }
        // One blocking wait only while an explicitly created child is live.
        // No idle polling, no PID reconstruction, no detached helper.
        var exact = process ?? throw new InvalidOperationException("No owned Connect child.");
        Exit = System.Threading.Tasks.Task.Run(() =>
        {
            try { return WaitForSingleObject(exact, 0xffffffff) == 0 && GetExitCodeProcess(exact, out uint code) ? (int?)unchecked((int)code) : null; }
            catch (ObjectDisposedException) { return null; } // shutdown raced a verified native exit
        });
    }

    private static Created CreateSuspended(ConnectPackagePin verified,SafeFileHandle job,bool windowed,bool hostedParentProof)
    {
        // Win10/Server2016+ documented creation-time association, avoiding a
        // deliberate unassigned suspension window. No breakaway/fallback.
        // We still do not claim a kernel transaction if the parent dies
        // *inside* the CreateProcessW call.
        nuint bytes = 0;
        _ = InitializeProcThreadAttributeList(IntPtr.Zero,1,0,ref bytes);
        if (bytes is 0 or > 65536) throw new Win32Exception(Marshal.GetLastPInvokeError());
        IntPtr attributes = IntPtr.Zero, jobArray = IntPtr.Zero;
        bool initialized = false, held = false;
        GCHandle envBuffer = default;
        try
        {
            attributes = Marshal.AllocHGlobal(checked((int)bytes));
            jobArray = Marshal.AllocHGlobal(IntPtr.Size);
            if (!InitializeProcThreadAttributeList(attributes,1,0,ref bytes)) throw new Win32Exception(Marshal.GetLastPInvokeError());
            initialized = true;
            job.DangerousAddRef(ref held);
            Marshal.WriteIntPtr(jobArray,job.DangerousGetHandle());
            if (!UpdateProcThreadAttribute(attributes,0,0x0002000D,jobArray,(nuint)IntPtr.Size,IntPtr.Zero,IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            var startup = new StartupEx { Info = new Startup { Size = 112 }, Attributes = attributes };
            var command = new StringBuilder("\"" + verified.ExePath + "\" " + (hostedParentProof?"--qa-normal-shared-parent-fence":windowed?ConnectPackagePin.WindowedLaunchArgument:ConnectPackagePin.LaunchArgument));
            envBuffer = GCHandle.Alloc(BuildEnvironment(), GCHandleType.Pinned);
            verified.Recheck();
            // DETACHED_PROCESS (0x8) creates a console EXE with no console
            // association. CREATE_NO_WINDOW only hid the actual hosted console
            // (process list count 1). Do not combine console creation flags.
            // This is NOT CREATE_BREAKAWAY_FROM_JOB; the exact private job
            // attribute and all pre/post-resume identity checks are unchanged.
            if (!CreateProcessW(verified.ExePath, command, IntPtr.Zero, IntPtr.Zero, false,
                    0x4 | (windowed?0x8u:0x10u) | 0x400 | 0x80000, envBuffer.AddrOfPinnedObject(), Path.GetDirectoryName(verified.ExePath)!, ref startup, out var created))
                throw new Win32Exception(Marshal.GetLastPInvokeError());
            return created;
        }
        finally
        {
            if (initialized) DeleteProcThreadAttributeList(attributes);
            if (envBuffer.IsAllocated) envBuffer.Free();
            if (jobArray != IntPtr.Zero) Marshal.FreeHGlobal(jobArray);
            if (attributes != IntPtr.Zero) Marshal.FreeHGlobal(attributes);
            if (held) job.DangerousRelease();
        }
    }

    // No inherited DOTNET/ASPNETCORE/COMPLUS/profile/debugger/startup-hook
    // variables, no account secrets. The only copied CI values are fixed
    // fail-closed markers, so ordinary owner-setup still refuses hosted use.
    private static char[] BuildEnvironment()
    {
        string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        string system = Environment.SystemDirectory;
        if (!Path.IsPathFullyQualified(windows) || !Path.IsPathFullyQualified(system))
            throw new InvalidDataException("Windows system directory unavailable.");
        var values = new SortedDictionary<string,string>(StringComparer.OrdinalIgnoreCase)
        { ["SystemRoot"] = windows, ["WINDIR"] = windows, ["PATH"] = system };
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS") == "true" &&
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT") == "github-hosted")
        {
            values["GITHUB_ACTIONS"] = "true"; values["RUNNER_ENVIRONMENT"] = "github-hosted"; values["RUNNER_OS"] = "Windows";
        }
        return (string.Join('\0', values.Select(kv => kv.Key + "=" + kv.Value)) + "\0\0").ToCharArray();
    }

    internal void RequestStop()
    {
        StopRequested = true;
        job?.Dispose(); job = null; // only the private owned job
        parentProof?.Dispose();parentProof=null; // no retained local pipe
        // Job membership could not be confirmed before resume. The just-created suspended process
        // is the only object that may be terminated directly.
        if (!assigned && process is {IsInvalid:false,IsClosed:false})
            _ = TerminateProcess(process, 3);
    }

    internal bool TryGetExit(out int code)
    {
        code = 0;
        if (process is null || process.IsClosed || WaitForSingleObject(process,0) != 0 ||
            !GetExitCodeProcess(process,out uint result)) return false;
        code = unchecked((int)result);
        return true;
    }

    // Only verified signaled exact process permits releasing the pins while
    // Studio is alive. At actual process shutdown OS closes the held job and
    // handles; an uncertain wait is not a successful cleanup receipt.
    internal bool FinishAfterExit()
    {
        if (!TryGetExit(out _)) return false;
        RequestStop();
        process!.Dispose(); process = null; pin?.Dispose(); pin = null; ExitVerified = true;
        return true;
    }

    public void Dispose()
    {
        RequestStop();
        if (process is {IsClosed:false}) _ = WaitForSingleObject(process,3000);
        _ = FinishAfterExit(); // retain exact handles if still uncertain
    }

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
    [DllImport("kernel32.dll", ExactSpelling=true, SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateProcess(SafeProcessHandle process, uint code);
}
