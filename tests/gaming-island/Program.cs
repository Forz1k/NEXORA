using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Nexora.App;

internal static class Program
{
    [STAThread] static int Main()
    {
        if(Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" || Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
           Environment.GetEnvironmentVariable("GITHUB_REPOSITORY")!="Forz1k/NEXORA")return 2;
        var api=typeof(MainWindow).GetMethod("ReadGamingGallery",BindingFlags.NonPublic|BindingFlags.Static)!;
        var digest=(string?)typeof(MainWindow).GetField("IslandDigest",BindingFlags.NonPublic|BindingFlags.Static)!.GetValue(null);
        if(digest is not {Length:64})return 2;
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task<BitmapSource[]> Call(string hash)=>(Task<BitmapSource[]>)api.Invoke(null,[hash,limit.Token])!;
        try { Call(new string('0',64)).GetAwaiter().GetResult();return 3; }catch(InvalidDataException){}
        var data=Call(digest).GetAwaiter().GetResult();
        if(data.Length!=17 || Array.Exists(data,x=>!x.IsFrozen) || data[1].PixelWidth!=388 || data[2].PixelHeight!=306)return 4;
        Console.WriteLine("STUDIO_GAMING_GALLERY 17/17 frozen decoded surfaces; invalid pin denied; no desktop/ETW");
        return 0;
    }
}
