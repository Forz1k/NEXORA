using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow{
    [DllImport("user32.dll",ExactSpelling=true,EntryPoint="IsWindowVisible")]private static extern bool HudQaWindowVisible(nint window);
    [DllImport("user32.dll",ExactSpelling=true,EntryPoint="SetWindowPos")]private static extern bool HudQaPositionOwn(nint w,nint after,int x,int y,int cx,int cy,uint flags);
    // Exact existing authenticated ordinary package fixture; no real desktop/window titles, input synthesis or screen.
    private async Task VerifyOwnedForegroundHud(string directory,GamingWriteLink link,nint island){
        static string? Env(string name)=>Environment.GetEnvironmentVariable(name);
        if(Env("GITHUB_REPOSITORY")!="Forz1k/NEXORA"||Env("RUNNER_ENVIRONMENT")!="github-hosted"||Env("GITHUB_EVENT_NAME")!="push"||
           Env("GITHUB_REF")!="refs/heads/feature/gaming-hub-v10-foreground-lease"||Env("NEXORA_GAMING_FOREGROUND_PROOF")!="1"||
           Env("NEXORA_ISOLATED_CLIPBOARD_QA")!="1"||Env("NEXORA_GAMING_ISLAND_LOCAL_PRINT_QA")=="1"||!IsOwnIslandWindow(island))throw new InvalidDataException("HUD_SCOPE");
        var steps=new List<string>();long age=0;void Mark(string label){
            steps.Add(label);File.WriteAllText(Path.Combine(directory,"gaming-hud-own.json"),JsonSerializer.Serialize(new{schema=1,steps,observed_hide_ms=age,
                physical_game=false,physical_key=false,second_monitor=false,exclusive_fullscreen=false}));}
        var pane=new Window{WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Width=420,Height=240,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterScreen,
            Content=new TextBlock{Text="NEXORA · synthetic local visibility qualification",Margin=new Thickness(25)}};
        using var tool=Process.GetCurrentProcess();var actual=new GameProcessGeneration(tool.Id,tool.StartTime.ToUniversalTime().ToFileTimeUtc());
        async Task Wait(bool visible,int ms){
            var limit=Stopwatch.StartNew();
            while(limit.ElapsedMilliseconds<ms){if(!IsOwnIslandWindow(island))throw new InvalidDataException("HUD_OWN_LOST");
                if(HudQaWindowVisible(island)==visible)return;await Task.Delay(45);}
            throw new InvalidDataException(visible?"HUD_VISIBLE_TIMEOUT":"HUD_HIDE_TIMEOUT");
        }
        try{
            pane.Show();pane.Activate();await Task.Delay(250);
            var own=new WindowInteropHelper(pane).Handle;var source=HwndSource.FromHwnd(own);
            if(own==0||source==null||GameProcessProbe.Foreground().Window!=own||GamingHudWindows.Read(actual)!=GamingScreenFootprint.Windowed||
               GamingHudWindows.Read(new(actual.Pid,actual.CreationFileTime-1))!=GamingScreenFootprint.Unknown)throw new InvalidDataException("HUD_OWN_FOREGROUND");
            Mark("EXACT_WINDOWED_WRONG_GENERATION_REFUSED");
            using(var first=new GamingHudHotkey(()=>{}))using(var second=new GamingHudHotkey(()=>{})){
                byte k=1;for(;k<=3;k++){first.Update(source,Guid.NewGuid(),actual,k);if(first.Registered)break;}
                if(k>3)throw new InvalidDataException("HUD_OS_BUSY");second.Update(source,Guid.NewGuid(),actual,k);
                if(second.Registered||!second.Conflict)throw new InvalidDataException("HUD_CONFLICT_NOT_VERIFIED");
                first.Dispose();second.Update(source,Guid.NewGuid(),actual,k);if(!second.Registered)throw new InvalidDataException("HUD_RELEASE_NOT_VERIFIED");
            }Mark("REAL_REGISTER_CONFLICT_RELEASE");
            var rect=System.Windows.Forms.Screen.FromHandle(own).Bounds;
            if(new WindowInteropHelper(pane).Handle!=own||!HudQaPositionOwn(own,0,rect.Left,rect.Top,rect.Width,rect.Height,0x14))throw new InvalidDataException("HUD_OWN_RESIZE");
            await Task.Delay(200);
            if(GamingHudWindows.Read(actual)!=GamingScreenFootprint.CoversMonitor)throw new InvalidDataException("HUD_COVER_UNKNOWN");Mark("OWN_MONITOR_COVERED_NO_EXCLUSIVE_CLAIM");
            if(!HudQaPositionOwn(own,0,rect.Left+40,rect.Top+60,420,240,0x14))throw new InvalidDataException("HUD_OWN_RESTORE");
            await Task.Delay(200);if(GamingHudWindows.Read(actual)!=GamingScreenFootprint.Windowed)throw new InvalidDataException("HUD_OWN_RECT_NOT_RESTORED");
            await Wait(true,5000);Mark("OWN_ISLAND_VISIBLE");link.Publish(null,0,hideOwned:true);await Wait(false,3500);Mark("AUTHENTICATED_OWN_HIDE");
            link.Publish(null,0);await Wait(true,3500);Mark("EXPLICIT_CLEAR_RESTORED");
            var watch=Stopwatch.StartNew();link.Publish(null,0,hideOwned:true);await Wait(false,3500);await Wait(true,8500);age=watch.ElapsedMilliseconds;
            if(age<5500||age>10000||!HudQaWindowVisible(own)||GameProcessProbe.Foreground().Window!=own)throw new InvalidDataException("HUD_EXPIRY_OR_FOCUS");
            Mark("ORIGINAL_DEADLINE_RESTORED_NO_FOCUS_LOSS");
        }catch(Exception e){Mark(e is InvalidDataException && e.Message.StartsWith("HUD_",StringComparison.Ordinal) && e.Message.Length<60&&System.Linq.Enumerable.All(e.Message,c=>c=='_'||c is >= 'A' and <= 'Z')?e.Message:"HUD_FIXTURE_FAILED");throw;}
        finally{pane.Close();}
    }
}
