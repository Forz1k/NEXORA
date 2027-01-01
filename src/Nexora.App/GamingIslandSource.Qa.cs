using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace Nexora.App;
public partial class MainWindow
{
    [DllImport("user32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int PrintWindow(IntPtr window,IntPtr dc,uint flags);
    [StructLayout(LayoutKind.Sequential)]private struct GamingPrintRect{internal int Left,Top,Right,Bottom;}
    [DllImport("user32.dll",EntryPoint="GetClientRect",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GetGamingPrintRect(IntPtr window,out GamingPrintRect rect);
    [DllImport("gdi32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CreateCompatibleDC(IntPtr reference);
    [DllImport("gdi32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr CreateDIBSection(IntPtr dc,int[] info,uint usage,out IntPtr pixels,IntPtr section,uint offset);
    [DllImport("gdi32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SelectObject(IntPtr dc,IntPtr obj);
    [DllImport("gdi32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int GdiFlush();
    [DllImport("gdi32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll",ExactSpelling=true)][DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int DeleteDC(IntPtr dc);

    private enum PairPrint{NoResult,Untouched,Solid,Drawn}
    // An app memory HDC is not a transferable pointer. Use the documented USER32
    // print facility, the exact owned HWND and a persistent explicit 32-bit DIB.
    // No desktop DC, screenshots, BitBlt from screen or export of pixels.
    private PairPrint ProbeOwnedClient(IntPtr window,int sentinel)
    {
        if(!IsOwnIslandWindow(window) || GetGamingPrintRect(window,out var rect)==0) return PairPrint.NoResult;
        int w=rect.Right-rect.Left,h=rect.Bottom-rect.Top;
        if(w is <32 or >1200 || h is <12 or >400)return PairPrint.NoResult;
        var dc=CreateCompatibleDC(IntPtr.Zero);if(dc==IntPtr.Zero)return PairPrint.NoResult;
        IntPtr bm=IntPtr.Zero,old=IntPtr.Zero;
        try{
            bm=CreateDIBSection(dc,[40,w,-h,0x00200001,0,0,0,0,0,0,0],0,out var ptr,IntPtr.Zero,0);
            if(bm==IntPtr.Zero || ptr==IntPtr.Zero)return PairPrint.NoResult;
            old=SelectObject(dc,bm);if(old==IntPtr.Zero||old==new IntPtr(-1))return PairPrint.NoResult;
            var data=new int[checked(w*h)];Array.Fill(data,sentinel);Marshal.Copy(data,0,ptr,data.Length);
            if(PrintWindow(window,dc,1)==0 || GdiFlush()==0 || !IsOwnIslandWindow(window))return PairPrint.NoResult;
            Marshal.Copy(ptr,data,0,data.Length);int first=-1;
            foreach(int pixel in data){int rgb=pixel&0xffffff;if(rgb==sentinel)continue;
                if(first<0)first=rgb;else if(rgb!=first)return PairPrint.Drawn;}
            return first<0?PairPrint.Untouched:PairPrint.Solid;
        }finally{
            if(old!=IntPtr.Zero&&old!=new IntPtr(-1))SelectObject(dc,old);
            if(bm!=IntPtr.Zero)DeleteObject(bm);DeleteDC(dc);
        }
    }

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
        Mark("V2_GENERATION_VERIFIED");int oldPid=startedIslandPid;long oldBorn=startedIslandGeneration;
        startedIslandPid=proof.Pid;startedIslandGeneration=proof.Generation;
        try{
            IntPtr window=IntPtr.Zero;
            for(int i=0;i<30;i++){window=IslandWindow;if(IsOwnIslandWindow(window))break;await Task.Delay(100);}
            if(window==IntPtr.Zero || !IsOwnIslandWindow(window))throw new IOException("No verified window");
            Mark("V2_HWND_VERIFIED");
            int probes=0;
            async Task WaitPrint(bool expected,int maxMs){
                long begin=Stopwatch.GetTimestamp();PairPrint value=PairPrint.NoResult;
                do{
                    int color=(++probes%2==0?0x00ff17e7:0x0013d5fa);
                    try{value=await Task.Run(()=>ProbeOwnedClient(window,color)).WaitAsync(TimeSpan.FromSeconds(2));}
                    catch(TimeoutException){Mark("PRINT_TIMEOUT");throw;}
                    if(value==(expected?PairPrint.Drawn:PairPrint.Untouched))return;
                    await Task.Delay(120);
                }while(Stopwatch.GetElapsedTime(begin).TotalMilliseconds<maxMs);
                Mark(value switch{PairPrint.NoResult=>"PRINT_NO_RESULT",PairPrint.Solid=>"PRINT_SOLID",PairPrint.Drawn=>"PRINT_DRAWN",_=>"PRINT_UNTOUCHED"});
                throw new IOException("Owned PrintWindow contract not established");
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
