using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Nexora.App;
public partial class MainWindow
{
    [DllImport("user32.dll",ExactSpelling=true,SetLastError=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr w,uint message,IntPtr wp,IntPtr lp,uint flags,uint timeout,out IntPtr result);

    // GHA-only clean, digest-pinned synthetic package fixture. No desktop/user screen capture.
    // The test surface is the app's own DC and only a written/not-written boolean is retained.
    private async Task VerifyGamingIslandSourceHosted(string directory)
    {
        if(Environment.GetEnvironmentVariable("NEXORA_ISOLATED_CLIPBOARD_QA")!="1" ||
           Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
           Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
           IslandWindow!=IntPtr.Zero || IslandDigest==null || !NamedRuntimePilot.HasIslandPortableAnchor)
            throw new InvalidOperationException("An isolated owned package is required.");
        void Mark(string token)=>File.AppendAllText(Path.Combine(directory,"gaming-link-stages.txt"),token+"\n");
        Mark("GAMING_PAIR_START");
        var proof=await Task.Run(()=>LaunchIslandAsync(IslandDigest,true,true));
        using var link=proof.Link;
        if(!proof.Authenticated || link==null || proof.Pid<=0 || proof.Problem!=null)throw new IOException("No verified V2 surface");
        Mark("V2_AUTHENTICATED");using var child=Process.GetProcessById(proof.Pid);
        _=child.SafeHandle;
        if(child.StartTime.ToFileTimeUtc()!=proof.Generation || child.HasExited)throw new IOException("Wrong child");
        int oldPid=startedIslandPid;long oldBorn=startedIslandGeneration;
        startedIslandPid=proof.Pid;startedIslandGeneration=proof.Generation;
        try{
            var window=IslandWindow;
            if(window==IntPtr.Zero || !IsOwnIslandWindow(window))throw new IOException("No verified window");
            bool Printed(){
                if(!IsOwnIslandWindow(window))throw new IOException("Window changed");
                using var bmp=new Bitmap(512,80);using(var g=Graphics.FromImage(bmp)){
                    g.Clear(Color.Fuchsia);var dc=g.GetHdc();try{
                        if(SendMessageTimeoutW(window,0x0318,dc,IntPtr.Zero,2,500,out _)==IntPtr.Zero)throw new IOException("Print route timeout");
                    }finally{g.ReleaseHdc(dc);}
                }
                for(int y=4;y<75;y+=5)for(int x=4;x<500;x+=5)if(bmp.GetPixel(x,y).ToArgb()!=Color.Fuchsia.ToArgb())return true;
                return false;
            }
            async Task WaitPrint(bool expected,int maxMs){
                long begin=Stopwatch.GetTimestamp();
                do{if(Printed()==expected)return;await Task.Delay(100);}while(Stopwatch.GetElapsedTime(begin).TotalMilliseconds<maxMs);
                throw new IOException("Unexpected verified window print policy: "+expected);
            }
            await WaitPrint(true,3000);Mark("BASELINE_PRINT");link.Publish(9,0);
            await WaitPrint(false,3000);Mark("LIVE_PRINT_DENIED"); // External print cannot leak the live context.
            await WaitPrint(true,8500);Mark("SILENCE_RESTORED");  // source silent: expires and returns to K.
            link.Publish(10,0);await WaitPrint(false,3000);
            link.Publish(null,0);await WaitPrint(true,3000);Mark("REVOKE_RESTORED"); // explicit revoke
            link.Publish(11,0);await WaitPrint(false,3000);
            link.Dispose();await WaitPrint(true,3500);Mark("EOF_RESTORED"); // pipe loss clears without waiting out TTL
            if(!TryCloseOwnIsland(window))throw new IOException("Owned close failed");
            using var timeout=new CancellationTokenSource(6500);await child.WaitForExitAsync(timeout.Token);
            if(child.ExitCode!=0)throw new IOException("Child did not exit naturally");
            File.WriteAllText(Path.Combine(directory,"gaming-island-link.txt"),
                "VERIFIED_PAIR V2_HELLO APPLIED_PRINT_DENIED EXPIRED_RESTORED REVOKED_RESTORED EOF_RESTORED OWNED_EXIT");
        }finally{
            startedIslandPid=oldPid;startedIslandGeneration=oldBorn;
            if(!child.HasExited){child.Kill();if(!child.WaitForExit(3000))throw new IOException("Exact child stop unconfirmed");}
        }
    }
}
