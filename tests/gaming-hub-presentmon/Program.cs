// Hosted QA, not an NEXORA feature or capability. Calls exactly the product adapter via
// reflection, without adding a test bypass to the shipped app or exposing internal controls.
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Text.Json;
using Nexora.Core;

if(!OperatingSystem.IsWindows() || args.Length!=1 || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
   Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true")return 2;
string dir=Path.GetFullPath(args[0]), exe=Path.Combine(dir,"NexoraSyntheticPresent.exe"), log=Path.Combine(dir,"receipt.json");
var adapter=typeof(Nexora.App.MainWindow).Assembly.GetType("Nexora.App.PresentMonGameCapture",true)!;
var method=adapter.GetMethod("RunAsync",BindingFlags.Static|BindingFlags.NonPublic)!;
using var render=Process.Start(new ProcessStartInfo(exe){WorkingDirectory=dir,UseShellExecute=false})!;
try
{
    var gen=new GameProcessGeneration(render.Id,render.StartTime.ToUniversalTime().ToFileTimeUtc());
    async Task<object> Measure(CancellationToken ct)
    {
        var t=(Task)method.Invoke(null,[exe,gen,ct])!;await t;return t.GetType().GetProperty("Result")!.GetValue(t)!;
    }
    string Status(object x)=>(string)x.GetType().GetProperty("Status")!.GetValue(x)!;
    await Task.Delay(1800);if(render.HasExited)throw new Exception("DXGI renderer did not start: "+render.ExitCode);
    using var deadline=new CancellationTokenSource(50000);
    var positive=Measure(deadline.Token);var concurrent=await Measure(deadline.Token);var result=await positive;
    var status=Status(result);var summary=result.GetType().GetProperty("Summary")!.GetValue(result);
    int? frames=summary==null?null:Convert.ToInt32(summary.GetType().GetProperty("Frames")!.GetValue(summary));
    if(summary!=null){
        const BindingFlags fl=BindingFlags.Instance|BindingFlags.NonPublic;
        var accepted=summary.GetType().GetProperty("Accepted",fl)!.GetValue(summary);
        var frequency=summary.GetType().GetProperty("QpcFrequency",fl)!.GetValue(summary);
        // Only intervals and relative ticks from our synthetic DXGI window; never process paths/IDs or HWND.
        File.WriteAllText(Path.Combine(dir,"intervals.json"),JsonSerializer.Serialize(new{schema=1,frequency,accepted}));
    }
    using var cancel=new CancellationTokenSource(1500);var cancelled=await Measure(cancel.Token);
    var admin=new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    bool passed=status=="measured-window" && Status(concurrent)=="busy" && Status(cancelled)=="cancelled" && frames>=100;
    var receipt=new { fixture="owned DXGI D3D11 WARP HWND, no game/anti-cheat",provider="PresentMon 2.6.1 x64",runner_admin=admin,
        positive=status,concurrent=Status(concurrent),cancellation=Status(cancelled),summary,passed };
    File.WriteAllText(log,JsonSerializer.Serialize(receipt,new JsonSerializerOptions{WriteIndented=true}));
    Console.WriteLine($"provider={status}; frames={frames}; concurrency={Status(concurrent)}; cancellation={Status(cancelled)}; hosted-admin={admin}");
    return passed?0:3;
}
finally{if(!render.HasExited){render.CloseMainWindow();if(!render.WaitForExit(2000)){render.Kill(false);if(!render.WaitForExit(2000))throw new Exception("Owned renderer did not exit");}}}
