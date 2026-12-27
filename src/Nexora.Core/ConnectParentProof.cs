using System.Buffers.Binary;
using System.Reflection;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace Nexora.Core;

// One local protected-child launch proof. No Job handle ever enters the
// child. The name is only a rendezvous derived from actual generations;
// authority is the verified live creator and exact kernel pipe endpoints.
internal static class ConnectParentProof
{
    private const string Prefix="NEXORA.Connect.OwnerProof.v1.";
    private static readonly TimeSpan Limit=TimeSpan.FromSeconds(8);
    internal enum ServerOutcome { Unavailable,WrongClient,Denied,Verified,Cancelled }
    internal static string Name(NativeTelemetryGeneration parent,NativeTelemetryGeneration child)
    {
        if(parent.ProcessId==0||child.ProcessId==0||parent.ProcessId==child.ProcessId||parent.CreationFileTime<=0||child.CreationFileTime<parent.CreationFileTime)
            throw new InvalidDataException("Invalid protected launch generations.");
        ReadOnlySpan<byte> domain="NEXORA.CONNECT.OWNER.PROOF.V1\0"u8;
        byte[] source=new byte[domain.Length+24];domain.CopyTo(source);
        var pair=source.AsSpan(domain.Length);
        BinaryPrimitives.WriteUInt32LittleEndian(pair,parent.ProcessId);
        BinaryPrimitives.WriteInt64LittleEndian(pair[4..],parent.CreationFileTime);
        BinaryPrimitives.WriteUInt32LittleEndian(pair[12..],child.ProcessId);
        BinaryPrimitives.WriteInt64LittleEndian(pair[16..],child.CreationFileTime);
        return Prefix+Convert.ToHexStringLower(SHA256.HashData(source));
    }
    internal static bool IsValidName(string name)=>name.Length==Prefix.Length+64&&name.StartsWith(Prefix,StringComparison.Ordinal)&&
        name.AsSpan(Prefix.Length).IndexOfAnyExcept("0123456789abcdef")<0;
    internal static byte[] Frame(bool response,ReadOnlySpan<byte> nonce)
    {
        if(nonce.Length!=16)throw new ArgumentException("Invalid fixed proof nonce.");
        byte[] frame=new byte[24];(response?"NXOP1RES"u8:"NXOP1REQ"u8).CopyTo(frame);nonce.CopyTo(frame.AsSpan(8));return frame;
    }
    internal static byte[]? RequestNonce(ReadOnlySpan<byte> frame)=>frame.Length==24&&frame[..8].SequenceEqual("NXOP1REQ"u8)?frame[8..].ToArray():null;
    internal static bool ValidResponse(ReadOnlySpan<byte> frame,ReadOnlySpan<byte> nonce)=>frame.Length==24&&nonce.Length==16&&
        frame[..8].SequenceEqual("NXOP1RES"u8)&&CryptographicOperations.FixedTimeEquals(frame[8..],nonce);

    internal static byte[] Ack(ReadOnlySpan<byte> nonce)
    {
        if(nonce.Length!=16)throw new ArgumentException("Invalid fixed proof nonce.");
        byte[] frame=new byte[24];"NXOP1ACK"u8.CopyTo(frame);nonce.CopyTo(frame.AsSpan(8));return frame;
    }
    internal static bool ValidAck(ReadOnlySpan<byte> frame,ReadOnlySpan<byte> nonce)=>frame.Length==24&&nonce.Length==16&&
        frame[..8].SequenceEqual("NXOP1ACK"u8)&&CryptographicOperations.FixedTimeEquals(frame[8..],nonce);

    internal static byte[] End(ReadOnlySpan<byte> nonce)
    {
        if(nonce.Length!=16)throw new ArgumentException("Invalid fixed proof nonce.");
        byte[] frame=new byte[24];"NXOP1END"u8.CopyTo(frame);nonce.CopyTo(frame.AsSpan(8));return frame;
    }
    internal static bool ValidEnd(ReadOnlySpan<byte> frame,ReadOnlySpan<byte> nonce)=>frame.Length==24&&nonce.Length==16&&
        frame[..8].SequenceEqual("NXOP1END"u8)&&CryptographicOperations.FixedTimeEquals(frame[8..],nonce);
    internal static async Task<bool> ReadEndAsync(Stream pipe,byte[] nonce,CancellationToken token)
    {
        byte[] final=new byte[24];
        try{await pipe.ReadExactlyAsync(final,token).ConfigureAwait(false);}
        catch(IOException){return false;} // EOF, truncation and I/O loss are never success.
        return !token.IsCancellationRequested&&ValidEnd(final,nonce);
    }

    [StructLayout(LayoutKind.Sequential)] private struct SecurityAttributes
    { public uint Size;public IntPtr Descriptor;public int Inherit; }
    [DllImport("advapi32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool ConvertStringSecurityDescriptorToSecurityDescriptorW(string sddl,uint revision,out IntPtr descriptor,IntPtr size);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr LocalFree(IntPtr memory);
    [DllImport("kernel32.dll",ExactSpelling=true,CharSet=CharSet.Unicode,SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern SafePipeHandle CreateNamedPipeW(string name,uint openMode,uint pipeMode,uint maxInstances,uint outBuffer,uint inBuffer,uint defaultTimeout,ref SecurityAttributes security);
    [DllImport("kernel32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return:MarshalAs(UnmanagedType.Bool)] private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out uint pid);

    private sealed class StartDenied(string stage,int nativeError):IOException("Local parent proof startup denied.")
    {internal string Receipt {get;}=stage+"_win32_"+(nativeError is >0 and <=65535?nativeError:0);}
    private static NamedPipeServerStream OpenServer(string name)
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||!IsValidName(name)||Marshal.SizeOf<SecurityAttributes>()!=24)
            throw new NotSupportedException("Protected local pipe unavailable.");
        using var identity=WindowsIdentity.GetCurrent();
        string sid=identity.User?.Value??throw new InvalidDataException("Local user identity unavailable.");
        // Current-user owner and protected DACL, exact read/write mask minus
        // FILE_APPEND_DATA / CREATE_PIPE_INSTANCE, matching native Runtime.
        if(!ConvertStringSecurityDescriptorToSecurityDescriptorW($"O:{sid}D:P(A;;0x0012019B;;;{sid})",1,out IntPtr descriptor,IntPtr.Zero)||descriptor==IntPtr.Zero)
            throw new StartDenied("descriptor",Marshal.GetLastPInvokeError());
        try
        {
            var security=new SecurityAttributes{Size=24,Descriptor=descriptor,Inherit=0};
            // DUPLEX|OVERLAPPED|FIRST_PIPE_INSTANCE; byte pipe, REJECT_REMOTE,
            // one instance, non-inheritable. Never use a network pipe.
            var handle=CreateNamedPipeW(@"\\.\pipe\"+name,0x40080003,8,1,128,128,1000,ref security);
            if(handle.IsInvalid){int error=Marshal.GetLastPInvokeError();handle.Dispose();throw new StartDenied("create",error);}
            try{return new NamedPipeServerStream(PipeDirection.InOut,true,false,handle);}
            catch{handle.Dispose();throw;}
        }
        finally{_ = LocalFree(descriptor);}
    }
    private static bool Boundary(Exception ex)=>ex is IOException or InvalidDataException or InvalidOperationException or UnauthorizedAccessException or NotSupportedException or
        EntryPointNotFoundException or DllNotFoundException or System.ComponentModel.Win32Exception or System.Security.SecurityException or ArgumentException or OperationCanceledException or CryptographicException;

    internal static async Task<int> VerifyCreatorReplyAsync(NativeRuntimeGenerationFence creator)
    {
        try
        {
            if(!creator.IsLive||!NativeRuntimePeer.InConnectOwnerJobPolicy())return (int)NativeRuntimePeer.ConnectParentReason.CreatorExited;
            string name=Name(creator.Generation,NativeRuntimePeer.ConnectCurrentGeneration());
            using var timeout=new CancellationTokenSource(Limit);
            // Parent publishes the first instance before child resume. One
            // local open only; missing/busy/collision is unavailable, no retry.
            using var pipe=NativeRuntimePeer.OpenConnectProofClient(name,out int nativeError);
            if(pipe is null)return NativeRuntimePeer.ConnectParentDiagnosticCode(NativeRuntimePeer.ConnectParentReason.ProofUnavailable,nativeError);
            if(!NativeRuntimePeer.IsConnectProofServer(pipe.SafePipeHandle,creator))return (int)NativeRuntimePeer.ConnectParentReason.ProofServerIdentity;
            byte[] nonce=RandomNumberGenerator.GetBytes(16),reply=new byte[24];
            await pipe.WriteAsync(Frame(false,nonce),timeout.Token).ConfigureAwait(false);
            await pipe.ReadExactlyAsync(reply,timeout.Token).ConfigureAwait(false);
            if(!ValidResponse(reply,nonce))return (int)NativeRuntimePeer.ConnectParentReason.ProofFrame;
            if(timeout.IsCancellationRequested||!NativeRuntimePeer.IsConnectProofServer(pipe.SafePipeHandle,creator)||!NativeRuntimePeer.InConnectOwnerJobPolicy())
                return (int)NativeRuntimePeer.ConnectParentReason.ProofServerIdentity;
            await pipe.WriteAsync(Ack(nonce),timeout.Token).ConfigureAwait(false);
            // Completion is a separate nonce-bound authenticated END, not
            // EOF after ACK (which could equally mean denial or cancellation).
            if(!await ReadEndAsync(pipe,nonce,timeout.Token).ConfigureAwait(false))return (int)NativeRuntimePeer.ConnectParentReason.ProofFrame;
            // The same non-reconnected client handle was verified before
            // ACK; now the server may have closed its own pipe immediately
            // after END. Retain the exact already-authenticated live creator.
            return !timeout.IsCancellationRequested&&creator.IsLive&&NativeRuntimePeer.InConnectOwnerJobPolicy()?
                (int)NativeRuntimePeer.ConnectParentReason.Verified:(int)NativeRuntimePeer.ConnectParentReason.ProofIo;
        }
        catch(Exception ex) when(Boundary(ex)){return (int)NativeRuntimePeer.ConnectParentReason.ProofIo;}
    }

    internal sealed class Server : IDisposable
    {
        private readonly NamedPipeServerStream pipe;
        private readonly string name;
        private readonly CancellationTokenSource limit=new(Limit);
        private readonly object lifecycle=new();
        private bool disposed,finished,cancelInProgress;
        internal Task<ServerOutcome> Completion {get;}
        internal int JobDiagnostic {get;private set;}=3;
        private Server(string name,NamedPipeServerStream pipe,ConnectPackagePin package,SafeFileHandle job,SafeProcessHandle child,NativeTelemetryGeneration generation)
        {
            this.name=name;this.pipe=pipe;
            Completion=OnceAsync(package,job,child,generation);
        }
        internal static Server? TryStart(ConnectPackagePin package,SafeFileHandle job,SafeProcessHandle child,out string receipt)
        {
            receipt="unavailable";
            try
            {
                if(Assembly.GetEntryAssembly()?.GetName().Name!="Nexora")return null;
                package.RequireActive();
                var generation=NativeRuntimePeer.ConnectHeldGeneration(child);
                string name=Name(NativeRuntimePeer.ConnectCurrentGeneration(),generation);
                var result=new Server(name,OpenServer(name),package,job,child,generation);
                receipt="created";return result;
            }
            catch(StartDenied ex){receipt=ex.Receipt;return null;}
            catch(Exception ex) when(Boundary(ex)){receipt="boundary_"+ex.GetType().Name;return null;}
        }
        private bool MatchesClient(SafeProcessHandle child,NativeTelemetryGeneration generation)=>
            GetNamedPipeClientProcessId(pipe.SafePipeHandle,out uint pid)&&pid==generation.ProcessId&&NativeRuntimePeer.IsConnectHeldGenerationLive(child,generation);
        private async Task<ServerOutcome> OnceAsync(ConnectPackagePin package,SafeFileHandle job,SafeProcessHandle child,NativeTelemetryGeneration generation)
        {
            try
            {
                var token=limit.Token;
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                if(!MatchesClient(child,generation))return ServerOutcome.WrongClient;
                byte[] request=new byte[24];await pipe.ReadExactlyAsync(request,token).ConfigureAwait(false);
                if(RequestNonce(request) is not {} nonce||!MatchesClient(child,generation))return ServerOutcome.Denied;
                token.ThrowIfCancellationRequested();
                package.Recheck();
                // The exact existing private job is queried by its only owner
                // during the authenticated handshake. No implicit list or
                // accounting fallback. All checks precede the one reply.
                bool exactJob=NativeRuntimePeer.VerifyOwnedConnectChild(job,child,generation,out int diagnostic);JobDiagnostic=diagnostic;
                if(!exactJob||!MatchesClient(child,generation))return ServerOutcome.Denied;
                token.ThrowIfCancellationRequested();
                await pipe.WriteAsync(Frame(true,nonce),token).ConfigureAwait(false);
                byte[] ack=new byte[24];await pipe.ReadExactlyAsync(ack,token).ConfigureAwait(false);
                if(!ValidAck(ack,nonce)||!MatchesClient(child,generation))return ServerOutcome.Denied;
                token.ThrowIfCancellationRequested();
                package.Recheck();
                exactJob=NativeRuntimePeer.VerifyOwnedConnectChild(job,child,generation,out diagnostic);JobDiagnostic=diagnostic;
                if(!exactJob||!MatchesClient(child,generation))return ServerOutcome.Denied;
                token.ThrowIfCancellationRequested();
                await pipe.WriteAsync(End(nonce),token).ConfigureAwait(false);
                return ServerOutcome.Verified;
            }
            catch(OperationCanceledException){return ServerOutcome.Cancelled;}
            catch(Exception ex) when(Boundary(ex)){return ServerOutcome.Denied;}
            finally
            {
                // Dispose/Cancel and CTS disposal are serialized. Handle
                // release happens in exactly one of these two paths.
                lock(lifecycle)
                {
                    finished=true;
                    try{if(!disposed)pipe.Dispose();}
                    finally{if(!cancelInProgress)limit.Dispose();}
                }
            }
        }
        // Hosted negative only: this actual parent PID is not the expected
        // suspended child. Its same-user connection consumes the one-shot
        // pipe; no request/reply or membership oracle is provided.
        internal bool RejectForeignPeerBeforeResumeHosted()
        {
            if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
                Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows"||Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||
                Environment.GetCommandLineArgs()[1..] is not ["--qa-connect-launch-hosted","--data-dir",_])return false;
            try
            {
                using var foreign=NativeRuntimePeer.OpenConnectProofClient(name,out _);
                return foreign is not null&&Completion.Wait(TimeSpan.FromSeconds(3))&&Completion.Result==ServerOutcome.WrongClient;
            }
            catch(Exception ex) when(Boundary(ex)){return false;}
        }
        public void Dispose()
        {
            lock(lifecycle)
            {
                if(disposed||finished)return;
                disposed=true;
                cancelInProgress=true;
            }
            // Cancellation callbacks may synchronously complete the task.
            // Do not call Cancel while holding the lock or dispose its CTS
            // from OnceAsync until the cancellation request has returned.
            try{limit.Cancel();}
            finally
            {
                try{pipe.Dispose();}
                finally
                {
                    lock(lifecycle)
                    {
                        cancelInProgress=false;
                        if(finished)limit.Dispose();
                    }
                }
            }
        }
    }
}
