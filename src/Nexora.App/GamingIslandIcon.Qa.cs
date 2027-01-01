using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;

namespace Nexora.App;
public partial class MainWindow
{
    // Only the pinned GitHub-hosted private pair with the native compile-time boolean DC probe.
    // Does not read the user's games or attempt to synthesize their local process identities.
    private async Task VerifyGamingIconPairForHosted(string output){
        if(Environment.GetEnvironmentVariable("NEXORA_GAMING_ICON_PAIR")!="1")return;
        if(Environment.GetEnvironmentVariable("NEXORA_ISOLATED_CLIPBOARD_QA")!="1"||
            Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true"||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted"||
            Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||
            Environment.GetEnvironmentVariable("GITHUB_REF")!="refs/heads/feature/gaming-hub-v1-1-physical-visual"||
            Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME")!="push"||
            Environment.GetEnvironmentVariable("NEXORA_GAMING_ISLAND_LOCAL_PRINT_QA")!="1"||
            IslandWindow!=IntPtr.Zero||IslandDigest==null||!NamedRuntimePilot.HasIslandPortableAnchor)
            throw new InvalidOperationException("A verified, hosted and isolated icon pair is required.");
        string self=Path.Combine(AppContext.BaseDirectory,"Nexora.exe");
        if(!string.Equals(self,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Exact local Studio resource absent");
        byte[] tile=LocalGameIcon.ReadIslandTile(self)??throw new InvalidDataException("Owned synthetic EXE icon resource could not be decoded");
        void Mark(string v)=>File.AppendAllText(Path.Combine(output,"gaming-icon-pair.txt"),v+"\n");
        Mark("OWN_EXE_RESOURCE_EXTRACTED_NOT_GAME_NOT_SCREEN");
        // Test the legacy authenticated route before the new one. The writer must never emit a V10
        // envelope to a peer that did not prove the V10 handshake, regardless of supplied fixture texels.
        foreach(bool capability in new[]{false,true}){
            var route=await Task.Run(()=>LaunchIslandAsync(IslandDigest,true,true,capability));
            using var link=route.Link;
            if(route.Problem!=null||!route.Authenticated||link==null||link.IconCapable!=capability||route.Pid<=0)throw new IOException("Wrong icon feature proof");
            using var child=Process.GetProcessById(route.Pid);_=child.SafeHandle;
            int oldPid=startedIslandPid;long oldBorn=startedIslandGeneration;
            startedIslandPid=route.Pid;startedIslandGeneration=route.Generation;
            try{
                if(child.HasExited||child.StartTime.ToFileTimeUtc()!=route.Generation)throw new IOException("Wrong generation");
                nint hwnd=IntPtr.Zero;
                for(int i=0;i<80;i++){hwnd=IslandWindow;if(IsOwnIslandWindow(hwnd))break;await Task.Delay(100);}
                if(!IsOwnIslandWindow(hwnd))throw new IOException("No verified icon test window");
                async Task Expect(byte expected,int ms){
                    using var limit=new CancellationTokenSource(ms);var response=new byte[1];
                    if(await link.ReadOwnedDibProofAsync(response,limit.Token).WaitAsync(limit.Token)!=1||response[0]!=expected)
                        throw new IOException("Own HWND pixel/print classification unavailable");
                }
                GamingIconAttachment Fresh()=>new((ulong)Environment.TickCount64,tile);
                await Expect((byte)'C',5000);
                if(!capability){
                    link.Publish(10,0,icon:Fresh());await Expect((byte)'P',3000);
                    Mark("OP2_PLAIN_ONLY");
                }else{
                    // Supply a known same-owner icon with an authorization time newer than original context.
                    // Tests observe actual relative display lifetime independently of the 6s numeric context.
                    var sent=Stopwatch.GetTimestamp();link.Publish(10,50,icon:Fresh());await Expect((byte)'I',1900);
                    Mark("OP3_LIVE_ICON_AND_PRINT_DENY");
                    await Expect((byte)'P',3500);
                    if(Stopwatch.GetElapsedTime(sent).TotalMilliseconds<1700)throw new IOException("Icon expired too early");
                    Mark("ICON_TTL_WITH_CONTEXT_LIVE");
                    link.Publish(10,50,icon:Fresh());await Expect((byte)'I',1900);
                    link.Publish(11,0);await Expect((byte)'P',1900);Mark("PLAIN_CONTEXT_RETIRES_ICON");
                }
                link.Publish(null,0);await Expect((byte)'C',3500);Mark(capability?"OP3_REVOKE":"OP2_REVOKE");
                if(!TryCloseOwnIsland(hwnd))throw new IOException("Owned close failed");
                using var exit=new CancellationTokenSource(6500);await child.WaitForExitAsync(exit.Token);
                if(child.ExitCode!=0)throw new IOException("Native exact child failed close");
            }finally{
                startedIslandPid=oldPid;startedIslandGeneration=oldBorn;
                if(!child.HasExited){child.Kill();if(!child.WaitForExit(3000))throw new IOException("Fixture child did not stop");}
            }
        }
        Mark("BOTH_EXACT_OWNED_ROUTES_EXIT");
    }
}
