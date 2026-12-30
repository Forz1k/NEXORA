using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

// Data-only layout. Session authorization, notification text, device contents,
// paths, actions and network data are intentionally not representable here.
internal sealed record StandbyTile(string Kind, int X, int Y, int Width, int Height, bool Visible);
internal sealed record StandbyScreen(string Display, string Preset, string ClockFont, string ClockColor,
    int ClockSize, bool Animate, bool Notifications, ImmutableArray<StandbyTile> Tiles);
internal sealed record StandbyDocument(int Schema, int IdleMinutes, ImmutableArray<StandbyScreen> Screens);
internal sealed record StandbySnapshot(CatalogVersion Version, StandbyDocument Document);

internal static class StandbyLayout
{
    internal static readonly ImmutableArray<string> Presets=["Liquid Aurora","OLED Night","Minimal","Sakura"];
    internal static readonly ImmutableArray<string> Fonts=["Segoe UI Variable","Segoe UI","Bahnschrift","Consolas"];
    internal static readonly ImmutableArray<string> Kinds=["clock","weather","memory","cpu","calendar","music"];
    internal const int MaximumScreens=8;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive=false, RespectRequiredConstructorParameters=true, AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow, MaxDepth=8
    };
    internal static StandbyDocument Empty=>new(1,5,[]);
    internal static StandbyScreen Default(string display,string preset="Liquid Aurora")=>new(display,preset,Fonts[1],
        preset=="Liquid Aurora"||preset=="Minimal"?"#101D34":"#F9F5FF",128,preset!="OLED Night"&&preset!="Minimal",true,
        [new("clock",65,370,500,240,true),new("weather",700,280,245,102,true),
         new("memory",700,400,245,102,true),new("cpu",700,160,245,102,false),
         new("calendar",700,520,245,102,true),new("music",700,640,245,102,false)]);
    internal static bool ValidDisplay(string? id)=>id is { Length: >=12 and <=14 } &&
        id.StartsWith(@"\\.\DISPLAY",StringComparison.Ordinal) && id[11] is >= '1' and <= '9' && id[11..].All(char.IsAsciiDigit);
    internal static bool ValidColor(string? color)=>color is {Length:7} && color[0]=='#' && color[1..].All(Uri.IsHexDigit);
    internal static bool ValidScreen(StandbyScreen? item)
    {
        if(item is null||!ValidDisplay(item.Display)||!Presets.Contains(item.Preset)||!Fonts.Contains(item.ClockFont)||
            !ValidColor(item.ClockColor)||item.ClockSize is <84 or >164||item.Tiles.IsDefault||item.Tiles.Length!=Kinds.Length||
            item.Tiles.Any(t=>t is null||!Kinds.Contains(t.Kind)||t.Width is <160 or >700||t.Height is <90 or >350||
                t.X<0||t.Y<0||t.X>1000-t.Width||t.Y>1000-t.Height)||
            !Kinds.All(k=>item.Tiles.Count(t=>t.Kind==k)==1))return false;
        // Notification stack retains the bottom centre. Layout never silently
        // covers another visible widget; users move a tile before enabling it.
        var visible=item.Tiles.Where(t=>t.Visible).ToArray();
        if(item.Notifications&&visible.Any(t=>Overlaps(t,new("reserved",315,740,370,240,true))))return false;
        return !visible.SelectMany((t,i)=>visible.Skip(i+1).Select(u=>Overlaps(t,u))).Any(o=>o);
    }
    private static bool Overlaps(StandbyTile a,StandbyTile b)=>a.X<b.X+b.Width&&b.X<a.X+a.Width&&a.Y<b.Y+b.Height&&b.Y<a.Y+a.Height;
    internal static bool Valid(StandbyDocument? doc)=>doc is {Schema:1,IdleMinutes:>=1 and <=60}&&
        !doc.Screens.IsDefault&&doc.Screens.Length<=MaximumScreens&&doc.Screens.All(ValidScreen)&&
        doc.Screens.Select(s=>s.Display).Distinct(StringComparer.Ordinal).Count()==doc.Screens.Length;
    internal static StandbyScreen? Move(StandbyScreen basis,string kind,int x,int y)
    {
        if(!ValidScreen(basis)||!Kinds.Contains(kind))return null;
        var tile=basis.Tiles.Single(t=>t.Kind==kind);
        var moved=tile with {X=Math.Clamp(x,0,1000-tile.Width),Y=Math.Clamp(y,0,1000-tile.Height)};
        var result=basis with {Tiles=basis.Tiles.Replace(tile,moved)};
        return ValidScreen(result)?result:null;
    }
    internal static StandbyScreen? Resize(StandbyScreen basis,string kind,int width,int height)
    {
        if(!ValidScreen(basis)||!Kinds.Contains(kind))return null;
        var tile=basis.Tiles.Single(t=>t.Kind==kind);
        if(width is <160 or >700||height is <90 or >350)return null;
        var result=basis with {Tiles=basis.Tiles.Replace(tile,tile with{Width=width,Height=height})};
        return ValidScreen(result)?result:null;
    }
    internal static StandbyScreen? Toggle(StandbyScreen basis,string kind,bool enabled)
    {
        if(!ValidScreen(basis)||!Kinds.Contains(kind))return null;
        var tile=basis.Tiles.Single(t=>t.Kind==kind);
        var result=basis with {Tiles=basis.Tiles.Replace(tile,tile with{Visible=enabled})};
        return ValidScreen(result)?result:null;
    }
    internal static StandbyDocument? SetScreen(StandbyDocument old,StandbyScreen screen,int timeout)
    {
        if(!Valid(old)||!ValidScreen(screen))return null;
        var prior=old.Screens.FirstOrDefault(x=>x.Display==screen.Display);
        var next=new StandbyDocument(1,timeout,prior is null?old.Screens.Add(screen):old.Screens.Replace(prior,screen));
        return Valid(next)?next:null;
    }
    internal static byte[] Encode(StandbyDocument doc)
    {
        if(!Valid(doc))throw new InvalidDataException("Invalid StandBy layout.");
        var bytes=JsonSerializer.SerializeToUtf8Bytes(doc,Json);
        if(bytes.Length>StandbyStore.MaximumBytes)throw new InvalidDataException("StandBy layout size.");
        return bytes;
    }
    internal static StandbyDocument Decode(byte[] bytes)
    {
        if(bytes.Length is <2 or >StandbyStore.MaximumBytes)throw new InvalidDataException("StandBy layout size.");
        var doc=JsonSerializer.Deserialize<StandbyDocument>(bytes,Json);
        if(!Valid(doc))throw new InvalidDataException("Invalid StandBy layout.");
        return doc!;
    }
}

internal sealed class StandbyStore
{
    internal const int MaximumBytes=32*1024;
    internal const string FileName="standby-layout-v1.json",PendingName=".standby-layout-pending.tmp",
        BackupName="standby-layout.replace-backup.json",RecoveryName="standby-layout.recovery.json";
    private readonly FixedCatalogStore<StandbySnapshot> store;
    internal StandbyStore(SettingsStore profile,Action<string,string,string?>? testPublication=null)
        =>store=new(profile,CatalogPurpose.Standby,(v,b)=>new(v,b is null?StandbyLayout.Empty:StandbyLayout.Decode(b)),s=>s.Version,testPublication);
    internal CatalogStoreResult<StandbySnapshot> Inspect()=>store.Inspect();
    internal bool IsCurrent(StandbySnapshot snapshot)=>store.Inspect().Snapshot is { } live&&store.Same(snapshot.Version,live.Version);
    internal CatalogStoreResult<StandbySnapshot> Save(StandbySnapshot basis,StandbyDocument document)
        =>store.Change(basis.Version,current=>!StandbyLayout.Valid(document)?new(CatalogOutcome.Invalid):
            StandbyLayout.Encode(current.Document).AsSpan().SequenceEqual(StandbyLayout.Encode(document))?new(CatalogOutcome.Unchanged):
            new(CatalogOutcome.Saved,StandbyLayout.Encode(document)));
}

// Policy separated from HWND/input witnesses. No clock manipulation and no
// permission persisted across application restart or security boundary.
internal static class StandbyAdmission
{
    internal static bool MayShow(bool enabled,bool sessionSafe,bool desktopSafe,bool acceptsNotifications,bool foregroundSafe,
        bool topologyCurrent,bool gaming,bool idle,uint? lastInput,uint now,int minutes) =>
        enabled&&sessionSafe&&desktopSafe&&acceptsNotifications&&foregroundSafe&&topologyCurrent&&!gaming&&
        lastInput.HasValue&&minutes is >=1 and <=60&&(!idle||unchecked(now-lastInput.Value)>=(uint)(minutes*60_000))&&
        unchecked(now-lastInput.Value)<=24u*60*60*1000;
    internal static bool MustRetire(bool stillPermitted,uint? lastInput,uint shownAtInput)=>!stillPermitted||lastInput!=shownAtInput;
}


// Win32 mutex ownership is recursive on the same thread. This per-process gate
// ensures that a still-retained render generation cannot acquire a second lease.
// The (independent) user/session mutex still fences separate processes.
internal sealed class StandbyLeaseGuard
{
    private int held;
    internal IDisposable? TryEnter()=>Interlocked.CompareExchange(ref held,1,0)==0?new Entry(this):null;
    private sealed class Entry(StandbyLeaseGuard guard):IDisposable
    {
        private StandbyLeaseGuard? owner=guard;
        public void Dispose()
        {
            var current=Interlocked.Exchange(ref owner,null);
            if(current is not null)Interlocked.Exchange(ref current.held,0);
        }
    }
}
