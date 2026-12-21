using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Nexora.Core;
using Kind = Nexora.Core.CareRegistry.Kind;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    internal sealed record HttpScope(string Profile, string Application);
    internal sealed record HttpRoots(IReadOnlyList<HttpScope> Items, int Unverified, bool Limited);

    internal static HttpRoots DiscoverHttpRoots(string local, string roaming, Kind kind, CancellationToken token)
    {
        if(kind==Kind.FirefoxHttp)
        {
            var f=CareRegistry.FindThumbnailProfiles(local,roaming,token,http:true);
            return new(f.Roots.Select(p=>new HttpScope(p,"firefox")).ToArray(),f.Unverified,f.Limited);
        }
        if(kind!=Kind.ChromiumHttp || !Path.IsPathFullyQualified(local))throw new InvalidDataException();
        List<HttpScope> result=[];int bad=0;bool limited=false;
        foreach(var app in CareRegistry.Products.Where(a=>a.Image is "chrome" or "msedge"))
        {
            string root=Path.Combine(local,app.Folder);
            try
            {
                using var scope=PreviewCleanup.PinForObservation(root);
                if(scope is null)continue;
                int visited=0;
                foreach(string p in Directory.EnumerateFileSystemEntries(root))
                {
                    token.ThrowIfCancellationRequested();
                    if(++visited>256){limited=true;break;}
                    if(!Regex.IsMatch(Path.GetFileName(p),@"\A(Default|Profile [1-9][0-9]{0,4})\z",RegexOptions.CultureInvariant))continue;
                    try{
                        using var cache=PreviewCleanup.PinForObservation(Path.Combine(p,@"Cache\Cache_Data"));
                        if(cache is null)continue;
                        if(!PreviewCleanup.HasOrdinaryProfileMarker(p,chromium:true)){bad++;continue;}
                        if(result.Count>=16){limited=true;break;}
                        result.Add(new(p,app.Image));
                    }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException){bad++;}
                }
            }catch(Exception e) when(e is IOException or UnauthorizedAccessException or InvalidDataException or System.Security.SecurityException){bad++;}
        }
        return new(result,bad,limited);
    }

    internal ThumbnailComparison CompareHttpDirectory(HttpScope scope,Kind kind,long cutoff,CancellationToken token,
        Action<ScanProgress>? progress=null,Func<bool>? inactive=null)
    {
        if (kind is not (Kind.FirefoxHttp or Kind.ChromiumHttp)) throw new InvalidDataException();
        const int limit=CareRegistry.FirefoxThumbnailEntryLimit;
        string folder=kind==Kind.FirefoxHttp?@"cache2\entries":@"Cache\Cache_Data";
        using var compare=new PagedPlanParity(kind,token);
        var cleaner=new PreviewCleanup(scope.Profile,kind,inactive==null?null:scope.Application,folder);
        long bytes=0;
        var m=cleaner.ObservePlanPages(cutoff,token,p=>{
            compare.Add(false,p);foreach(var row in p)bytes=checked(bytes+row.LogicalBytes);
        },visited=>progress?.Invoke(new ScanProgress {Visited=(ulong)visited}),limit);
        token.ThrowIfCancellationRequested();
        if(inactive!=null && !inactive())return new(m,new(PreviewScanState.Partial,0,0,1,0),new(PreviewPlanState.Incomplete,0,0,0,0),0);
        var n=ObservePreviewPages(scope.Profile,cutoff,token,p=>compare.Add(true,p),s=>{
            if(inactive!=null && !inactive())throw new IOException("Browser active; comparison incomplete.");
            progress?.Invoke(s);
        },kind,limit);
        token.ThrowIfCancellationRequested();
        var result=compare.Finish(m,n);
        return new(m,n,result,result.State==PreviewPlanState.Match?bytes:0);
    }

    private bool CompareV19BrowserFixture(string parent)
    {
        string local=Path.Combine(parent,"HTTP QA V19"), roaming=Path.Combine(parent,"HTTP настройки V19");
        var files=new Dictionary<string,byte[]>(StringComparer.Ordinal);

        void Add(string path,byte[] bytes,bool old=true){
            string folder=Path.GetDirectoryName(path)!;

            Directory.CreateDirectory(folder);
            using var f=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);files.Add(path,bytes);f.Write(bytes);f.Flush();
            if(old)File.SetLastWriteTimeUtc(f.SafeFileHandle,DateTime.UtcNow.AddDays(-45));
        }
        static (string Name,byte[] Data) Entry(bool ff,string label){
            byte[] key=Encoding.ASCII.GetBytes((ff?":":"1/0/_dk_https://example.test https://example.test ")+"https://example.test:12345/"+label);
            if(ff){
                const int body=100,h=106;byte[] meta="response-head\0HTTP/1.1 200 OK\r\nCache-Control: max-age=60\0"u8.ToArray();
                var d=new byte[h+33+key.Length+meta.Length+4];
                void U(int i,uint n)=>BinaryPrimitives.WriteUInt32BigEndian(d.AsSpan(i),n);
                U(h,3);U(h+24,(uint)key.Length);key.CopyTo(d,h+32);meta.CopyTo(d,h+33+key.Length);U(d.Length-4,body);
                return(Convert.ToHexString(SHA1.HashData(key)),d);
            }
            var b=new byte[24+key.Length+128+24+32+32+24];
            void W(int p,uint n)=>BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(p),n);
            void L(int p,ulong n)=>BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(p),n);
            L(0,0xfcfb6d1ba7725c30);W(8,5);W(12,(uint)key.Length);key.CopyTo(b,24);
            L(24+key.Length+128,0xf4fa6f45970d41d8);SHA256.HashData(key).CopyTo(b,b.Length-56);
            L(b.Length-24,0xf4fa6f45970d41d8);W(b.Length-16,2);W(b.Length-8,32);
            return (BinaryPrimitives.ReadUInt64LittleEndian(SHA1.HashData(key)).ToString("x16")+"_0",b);
        }
        {
            foreach(var kind in new[]{Kind.FirefoxHttp,Kind.ChromiumHttp})
            {
                bool ff=kind==Kind.FirefoxHttp;
                string[] profiles=ff?[@"Mozilla\Firefox\Profiles\abcd1234.default-release"]:[@"Google\Chrome\User Data\Default",@"Microsoft\Edge\User Data\Profile 2"];
                foreach(string relative in profiles){
                    Add(Path.Combine(ff?roaming:local,relative,ff?"prefs.js":"Preferences"),"fixture marker"u8.ToArray());
                    Add(Path.Combine(ff?roaming:local,relative,ff?"cookies.sqlite":"Cookies"),"keep owner state"u8.ToArray());
                    string c=Path.Combine(local,relative,ff?@"cache2\entries":@"Cache\Cache_Data");
                    foreach(string variant in new[]{"valid","fresh","invalid","extra"}){
                        var e=Entry(ff,variant);
                        if(variant=="invalid")e.Data[ff?106+31:e.Data.Length-56]^=1;
                        if(variant=="extra" && ff)e.Data[106+31]=1; // pinned flag
                        if(variant=="extra" && !ff)Add(Path.Combine(c,e.Name[..16]+"_1"),new byte[128]);
                        Add(Path.Combine(c,e.Name),e.Data,old:variant!="fresh");
                    }
                    Add(Path.Combine(c,"index"),new byte[128]);
                }
                var found=DiscoverHttpRoots(local,roaming,kind,CancellationToken.None);
                if(found.Unverified!=0 || found.Limited || found.Items.Count!=profiles.Length)return false;
                long cutoff=DateTime.UtcNow.AddDays(-30).ToFileTimeUtc();
                foreach(var scope in found.Items){
                    var r=CompareHttpDirectory(scope,kind,cutoff,CancellationToken.None);
                    if(r.Comparison.State!=PreviewPlanState.Match || r.Managed!=r.Native ||
                       r.Managed is not {State:PreviewScanState.Complete,Selected:1,Blocked:0} || r.Managed.Visited!=(ff?5:6) ||
                       r.LogicalBytes!=Entry(ff,"valid").Data.Length)return false;
                    var denied=ObservePreviewPages(parent,cutoff,CancellationToken.None,_=>{},kind:kind,limit:8);
                    if(denied is not {State:PreviewScanState.Partial,Selected:0,Visited:0})return false;
                }
            }
            if(files.Any(f=>!File.ReadAllBytes(f.Key).AsSpan().SequenceEqual(f.Value)))return false;
            Console.WriteLine("NEXORA Care V19: full Chrome, Edge and Firefox HTTP plans agree on isolated synthetic entries; fresh, malformed, pinned and companion streams excluded. Profile sentinels unchanged.");
            return true;
        // Hosted disposable job owns the fixture lifetime; never delete any member by a reopened path.
        }
    }
}

public partial class MainWindow
{
    private static string CompareBrowserHttp(Kind kind,IProgress<NativePilot.ScanProgress> progress,CancellationToken token)
    {
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var found=NativePilot.DiscoverHttpRoots(local,roaming,kind,token);
        long count=0,bytes=0,excluded=0,blocked=found.Unverified,total=0;
        int verified=0,busy=0,partial=0,different=0;
        long lastUpdate=Environment.TickCount64-250;
        using var pilot=NativePilot.OpenPackaged();
        foreach(var scope in found.Items){
            token.ThrowIfCancellationRequested();
            bool Closed()=>CareRegistry.Closed(scope.Application);
            if(!Closed()){busy++;continue;}
            var r=pilot.CompareHttpDirectory(scope,kind,DateTime.UtcNow.AddDays(-30).ToFileTimeUtc(),token,s=>{
                if(Environment.TickCount64-lastUpdate<250)return;
                lastUpdate=Environment.TickCount64;
                progress.Report(new NativePilot.ScanProgress{Visited=(ulong)total+s.Visited});
            },Closed);
            total+=Math.Max(r.Managed.Visited,r.Native.Visited);
            if(!Closed()){busy++;continue;}
            excluded+=r.Managed.Excluded;blocked+=Math.Max(r.Native.Blocked,r.Managed.Blocked);
            if(r.Comparison.State==PreviewPlanState.Match){verified++;count+=r.Managed.Selected;bytes+=r.LogicalBytes;}
            else if(r.Comparison.State==PreviewPlanState.Different)different++;
            else partial++;
        }
        var end=NativePilot.DiscoverHttpRoots(local,roaming,kind,token);
        bool changed=end.Unverified!=found.Unverified || end.Limited!=found.Limited || !end.Items.ToHashSet().SetEquals(found.Items);
        bool full=!changed && !found.Limited && busy+blocked+partial+different==0;
        string source=kind==Kind.FirefoxHttp?"Firefox cache2 v3":"Chrome / Edge Simple Cache v5";
        string verdict=found.Items.Count==0 && full?"Стандартные кэши не найдены.":full?
            $"Полные списки совпали: {count:N0} файлов, {bytes:N0} Б (логический объём).":"Сверка неполная или есть различия. Общий объём не подтверждён.";
        return $"{source}: {verdict}\nПрофилей сверено: {verified}; пропущено из-за работы браузера: {busy}; неполных: {partial}; различий: {different}; не проверено: {blocked}; исключено при просмотре: {excluded}.\nТолько отдельные обычные HTTP(S)-записи старше 30 дней. Базы cookies, истории и настроек не открываются. Удаление недоступно.";
    }
}
