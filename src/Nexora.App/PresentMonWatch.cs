using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
namespace Nexora.App;
public partial class MainWindow
{
    internal sealed class CaptureWatch(Process child,FileStream pin,string name) : IAsyncDisposable
    {
        internal readonly string Name=name;
        internal bool Alive=>!child.HasExited;
        internal bool CleanupConfirmed {get;private set;}
        internal int Id=>child.Id;
        private int requested;
        internal void RequestStop(){
            if(Interlocked.Exchange(ref requested,1)!=0)return;
            try{child.StandardInput.Close();}catch(IOException) when(child.HasExited){}
        }
        public async ValueTask DisposeAsync(){
            try{
                // Closing our sole writer is a stop message even if Studio crashes.
                RequestStop();
                using var bound=new CancellationTokenSource(5500);
                await child.WaitForExitAsync(bound.Token).ConfigureAwait(false);
                if(child.ExitCode!=0)throw new InvalidDataException("watchdog-cleanup-unverified");CleanupConfirmed=true;
            }finally{pin.Dispose();child.Dispose();}
        }
    }
#if NEXORA_PM_WATCH_QA
    internal static Task<CaptureWatch> AcquireTraceWatchQa(CancellationToken ct)
    {
        if(Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA" ||
            !NamedRuntimePilot.HasIslandPortableAnchor || IslandDigest==null)throw new InvalidDataException("unqualified-long-stream");
        return AcquireTraceWatchCore(ct,"--owned-gaming-trace-watch-qa-v1",1);
    }
#endif
    internal static Task<CaptureWatch> AcquireProfileTraceWatch(CancellationToken ct)=>
        AcquireTraceWatchCore(ct,"--owned-gaming-profile-trace-v1",3);
    internal static Task<CaptureWatch> AcquireShortTraceWatch(CancellationToken ct)=>
        AcquireTraceWatchCore(ct,"--owned-gaming-trace-watch-v1",2);
    private static async Task<CaptureWatch> AcquireTraceWatchCore(CancellationToken ct,string flag,byte role)
    {
        if(!NamedRuntimePilot.HasIslandPortableAnchor || IslandDigest==null)throw new InvalidDataException("verified-package-required");
        string identity=NamedRuntimePilot.IslandLaunchIdentity();
        var pin=new FileStream(IslandFile,FileMode.Open,FileAccess.Read,FileShare.Read);
        Process? child=null;
        try{
            if(!Convert.ToHexString(await SHA256.HashDataAsync(pin,ct).ConfigureAwait(false)).Equals(IslandDigest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("watchdog-pin");
            var psi=new ProcessStartInfo(IslandFile){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true,RedirectStandardOutput=true,WorkingDirectory=Environment.SystemDirectory};
            psi.ArgumentList.Add(flag);psi.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));psi.ArgumentList.Add(identity);
            psi.Environment.Clear();psi.Environment["SystemRoot"]=Path.GetDirectoryName(Environment.SystemDirectory);psi.Environment["PATH"]=Environment.SystemDirectory;
            child=Process.Start(psi)??throw new InvalidDataException("watchdog-launch");
            using var self=Process.GetCurrentProcess();var nonce=RandomNumberGenerator.GetBytes(16);
            var msg=IslandHello(1,(uint)self.Id,(ulong)self.StartTime.ToFileTimeUtc(),(ulong)child.StartTime.ToFileTimeUtc(),nonce);
            "NXWG"u8.CopyTo(msg);msg[5]=role;
            using var fence=CancellationTokenSource.CreateLinkedTokenSource(ct);fence.CancelAfter(9000);
            await child.StandardInput.BaseStream.WriteAsync(msg,fence.Token).ConfigureAwait(false);
            await child.StandardInput.BaseStream.FlushAsync(fence.Token).ConfigureAwait(false);
            byte[] answer=new byte[64];await child.StandardOutput.BaseStream.ReadExactlyAsync(answer,fence.Token).ConfigureAwait(false);
            msg[5]=(byte)(0x80|role);
            if(!CryptographicOperations.FixedTimeEquals(msg,answer.AsSpan(0,48)) || answer.AsSpan(48).IndexOfAnyExcept((byte)0)<0 || child.HasExited)throw new InvalidDataException("watchdog-origin");
            return new(child,pin,"NEXORA-LIVE-"+Convert.ToHexStringLower(answer.AsSpan(48)));
        }catch{
            if(child!=null){try{child.StandardInput.Close();if(!child.WaitForExit(5500))throw new InvalidDataException("watchdog-preflight-cleanup");}finally{child.Dispose();pin.Dispose();}}
            else pin.Dispose();throw;
        }
    }
}
