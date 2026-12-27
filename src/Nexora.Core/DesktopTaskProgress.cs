using System.Security.Cryptography;
using System.Text.Json;

namespace Nexora.Core;

internal enum TaskProgressStatus { Missing, Unavailable, Stale, Snapshot }
internal sealed record TaskProgressSnapshot(int Schema,int Completed,int Total,long IssuedUnixMs,long IssuedTick,string LayoutSha256);
internal readonly record struct TaskProgressReading(TaskProgressStatus Status,TaskProgressSnapshot? Data=null)
{
    internal const long LifetimeMs=300_000;
    internal TaskProgressReading At(long utc,long tick)
    {
        if(Status!=TaskProgressStatus.Snapshot || Data is not {} p)return this;
        long age=utc-p.IssuedUnixMs,elapsed=tick-p.IssuedTick;
        if(age<0||elapsed<0||age>=LifetimeMs||elapsed>=LifetimeMs||Math.Abs(age-elapsed)>30_000)
            return new(TaskProgressStatus.Stale);
        return this;
    }
    internal (string Value,string Detail) Labels()=> Status==TaskProgressStatus.Snapshot&&Data is {} s
        ? ($"{s.Completed} / {s.Total}", "Снимок "+DateTimeOffset.FromUnixTimeMilliseconds(s.IssuedUnixMs).ToLocalTime().ToString("HH:mm") )
        : ("—",Status switch{TaskProgressStatus.Stale=>"Снимок устарел",TaskProgressStatus.Unavailable=>"Снимок недоступен",_=>"Нет снимка · Studio"});
}

// The only data source the selected desktop card can read. No access to widget-board.json,
// item names, task IDs, provider, history, IPC actions or background task collection.
internal sealed class DesktopTaskProgressStore(string directory)
{
    internal const string FileName="desktop-task-progress-v1.json";
    private const int MaxBytes=512;
    private static readonly byte[] Disabled="disabled"u8.ToArray();
    private readonly string root=Path.GetFullPath(directory);
    private string ProgressPath=>Path.Combine(root,FileName);
    private string LayoutPath=>Path.Combine(root,DesktopWidgetRollback.LayoutName);
    private static readonly JsonSerializerOptions Strict=new(DesktopWidgetLayout.Json);
    internal static byte[] LayoutBytes(DesktopWidgetPlacement[] placements)=>JsonSerializer.SerializeToUtf8Bytes(placements);
    private static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    private byte[]? Read(string path,int bound)
    {
        WidgetBoardStore.RequireUnredirected(root);
        FileAttributes attrs;
        try{attrs=File.GetAttributes(path);}catch(FileNotFoundException){return null;}catch(DirectoryNotFoundException){return null;}
        if((attrs&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device|FileAttributes.Offline))!=0)
            throw new InvalidDataException("A plain profile file is required.");
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete);
        _=WindowsCatalogFile.ReadIdentity(stream,path);
        if(stream.Length is <=0 || stream.Length>bound)throw new InvalidDataException("Profile file size invalid.");
        var bytes=new byte[(int)stream.Length];stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new InvalidDataException("Profile file changed during read.");
        return bytes;
    }
    private static bool Valid(TaskProgressSnapshot? s)=>s is {Schema:1,Completed:>=0,Total:>=0 and <=WidgetChecklist.MaximumItems,
        IssuedUnixMs:>=0 and <=253402300799999,IssuedTick:>=0,LayoutSha256.Length:64} && s.Completed<=s.Total&&
        s.LayoutSha256.All(c=>char.IsAsciiDigit(c)||c is >= 'A' and <= 'F');
    private static bool HasTaskCard(byte[] layout)
    {
        if(layout.Length is <=0 or >DesktopWidgetLayout.MaxBytes)return false;
        var rows=JsonSerializer.Deserialize<DesktopWidgetPlacement[]>(layout,DesktopWidgetLayout.Json);
        return rows is not null && DesktopWidgetLayout.IsValid(rows)&&rows.Any(r=>r.Kind=="tasks");
    }
    internal void Publish(byte[] exactLayout,int completed,int total,long utc,long tick)
    {
        if(!HasTaskCard(exactLayout)||Read(LayoutPath,DesktopWidgetLayout.MaxBytes) is not {} onDisk||!onDisk.AsSpan().SequenceEqual(exactLayout))
            throw new InvalidDataException("The selected saved desktop layout changed.");
        var payload=new TaskProgressSnapshot(1,completed,total,utc,tick,Hash(exactLayout));
        if(!Valid(payload))throw new InvalidDataException("Invalid aggregate progress.");
        var prior=Read(ProgressPath,MaxBytes);
        Replace(JsonSerializer.SerializeToUtf8Bytes(payload,Strict),prior,()=>Read(LayoutPath,DesktopWidgetLayout.MaxBytes)?.SequenceEqual(exactLayout)==true);
    }
    internal void Revoke()
    {
        var before=Read(ProgressPath,MaxBytes);
        if(before is null||before.AsSpan().SequenceEqual(Disabled))return;
        Replace(Disabled,before,()=>true);
    }
    private static bool Same(byte[]? a,byte[]? b)=>a is null?b is null:b is not null&&a.AsSpan().SequenceEqual(b);
    private void Replace(byte[] payload,byte[]? prior,Func<bool> stillPermitted)
    {
        if(payload.Length>MaxBytes)throw new InvalidDataException("Snapshot size.");
        string tmp=Path.Combine(root,".task-progress-"+Guid.NewGuid().ToString("N")+".tmp");
        WidgetBoardStore.RequireUnredirected(root);
        bool created=false;
        try
        {
            using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { created=true;_=WindowsCatalogFile.ReadIdentity(output,tmp);output.Write(payload);output.Flush(true); }
            if(!stillPermitted()||!Same(prior,Read(ProgressPath,MaxBytes)))
                throw new IOException("Progress publication changed externally.");
            WidgetBoardStore.RequireUnredirected(root);
            File.Move(tmp,ProgressPath,overwrite:prior is not null);created=false;
        }
        finally { if(created){WidgetBoardStore.RequireUnredirected(root);File.Delete(tmp);} }
    }
    internal TaskProgressReading ReadForLayout(byte[] expected)
    {
        try
        {
            if(!HasTaskCard(expected))return new(TaskProgressStatus.Missing);
            var bytes=Read(ProgressPath,MaxBytes);
            if(bytes is null||bytes.AsSpan().SequenceEqual(Disabled))return new(TaskProgressStatus.Missing);
            var value=JsonSerializer.Deserialize<TaskProgressSnapshot>(bytes,Strict);
            if(!Valid(value))return new(TaskProgressStatus.Unavailable);
            if(value!.LayoutSha256!=Hash(expected)||
                Read(LayoutPath,DesktopWidgetLayout.MaxBytes)?.SequenceEqual(expected)!=true)
                return new(TaskProgressStatus.Stale);
            return new(TaskProgressStatus.Snapshot,value);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException)
        {return new(TaskProgressStatus.Unavailable);}
    }
}

// Shares the existing renderer's visibility/tick cadence. No timer or collection worker.
// Cache only a bounded snapshot; evaluate expiry on every observed renderer tick.
internal sealed class DesktopTaskProgressPoller(Func<TaskProgressReading> read)
{
    internal const long MinimumReadIntervalMs=5000;
    private long? lastTick;
    private TaskProgressReading cached=new(TaskProgressStatus.Missing);
    internal int Reads {get;private set;}
    internal TaskProgressReading Observe(long utc,long tick)
    {
        if(lastTick is null||tick<lastTick||tick-lastTick>=MinimumReadIntervalMs)
        {lastTick=tick;Reads++;cached=read();}
        cached=cached.At(utc,tick);
        return cached;
    }
}
