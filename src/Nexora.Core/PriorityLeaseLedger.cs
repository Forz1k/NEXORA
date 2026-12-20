using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

// A durable receipt for external Win32 actions, not a permission to replay them.
// A Windows priority class doesn't expose a version stamp. Only the live guard owns
// the duplicated process handle; after a crash reconciliation is read-only.
internal enum PriorityPhase { Intent, Active, Unverified, Restored, Exited, ExternalChange, NotApplied, OriginalObserved }
internal enum PriorityObservation { Unknown, TargetGone, Original, Requested, Independent }
// 0 = still the observed NEXORA value (eligible for one checked restore), 3 = gone,
// 4 = unreadable, 5 = an independent change. Terminal evidence is sticky.
internal sealed class PriorityRestoreEvidence
{
    internal int Outcome { get; private set; }
    internal bool Sample(uint wait, uint priority)
    {
        if (Outcome == 0) Outcome = wait switch {
            0 => 3, 258 when priority == 16384 => 0, 258 when priority != 0 => 5, _ => 4 };
        return Outcome == 0;
    }
}
internal sealed record PriorityTicket(Guid Operation, int Pid, long Born, string App, DateTimeOffset Started,
    PriorityPhase Phase, int OriginalClass = 32, int RequestedClass = 16384)
{
    public bool Pending => Phase is PriorityPhase.Intent or PriorityPhase.Active or PriorityPhase.Unverified;
}
internal sealed class PriorityLeaseLedger(string folder)
{
    internal const int Limit = 4;
    private const int KeepFinished = 24, MaxBytes = 24_576;
    private sealed record Archive(int Schema, PriorityTicket[] Tickets);
    private readonly string file = Path.Combine(folder, "priority-leases-v1.json");
    private static readonly JsonSerializerOptions Format = new() { AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    internal static bool Allowed(string name) => name is "code" or "onedrive" or "chrome" or "msedge" or "firefox" or "brave";
    internal static bool ExpectedPublisher(string name,string organization) => name switch
    {
        "msedge" or "code" or "onedrive" => organization == "Microsoft Corporation",
        "chrome" => organization == "Google LLC",
        "firefox" => organization == "Mozilla Corporation",
        "brave" => organization == "Brave Software, Inc.",
        _ => false
    };
    internal PriorityTicket[] Snapshot() => Read().Tickets;

    internal sealed record LiveIntent(PriorityTicket Ticket, FileStream Gate) : IDisposable
    { public void Dispose() => Gate.Dispose(); }
    private string Marker(Guid id) => Path.Combine(folder,"priority-owner-"+id.ToString("N")+".lock");

    internal LiveIntent Acquire(int pid, long born, string app)
    {
        if (pid <= 0 || born <= 0 || !Allowed(app)) throw new ArgumentException("Target not allowed");
        var ticket = new PriorityTicket(Guid.NewGuid(), pid, born, app, DateTimeOffset.UtcNow, PriorityPhase.Intent);
        WallpaperLibrary.RequireLocal(folder,false); Directory.CreateDirectory(folder);
        // FileShare.None is system-wide, including separate logon sessions that use the same local profile.
        // On Windows a duplicated handle retains the same open file object and the delete-on-close semantics.
        var marker=Marker(ticket.Operation);
        WallpaperLibrary.RequireLocal(marker,false);
        var gate=new FileStream(marker,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,1,FileOptions.DeleteOnClose);
        try {
        Edit(tickets => {
            var active = tickets.Where(t => t.Pending).ToArray();
            if (active.Length >= Limit || active.Any(t => t.Pid == pid && t.Born == born))
                throw new InvalidOperationException("Target pending or limit reached");
            return [ticket, ..tickets];
        });
        return new(ticket,gate);
        }
        catch { gate.Dispose(); throw; }
    }

    // Only the owning call uses the guard's receipt. A stale completion is a no-op.
    internal void Receipt(Guid id, PriorityPhase phase)
    {
        if (id == Guid.Empty || !Enum.IsDefined(phase) || phase == PriorityPhase.Intent) throw new ArgumentException();
        Edit(tickets => tickets.Select(t => t.Operation != id || !t.Pending ||
            phase == PriorityPhase.Active && t.Phase != PriorityPhase.Intent ? t : t with { Phase = phase }).ToArray());
    }

    internal void Reconcile(Guid id, Func<PriorityTicket, PriorityObservation> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        var ticket=Snapshot().FirstOrDefault(t=>t.Operation==id && t.Pending);
        if (ticket is null) return;
        // Observe AFTER checking the gate, never use a sample captured while a live guard
        // might have been between its two-phase handshake and the actual OS write.
        string marker=Marker(id);
        try { WallpaperLibrary.RequireLocal(marker,false); using var f=new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.None); }
        catch (FileNotFoundException) { }
        catch (IOException) { return; }
        catch (UnauthorizedAccessException) { return; }
        var observed=read(ticket);
        if (observed is PriorityObservation.Unknown or PriorityObservation.Requested) return;
        var resolved = observed switch { PriorityObservation.Original => PriorityPhase.OriginalObserved,
            PriorityObservation.TargetGone => PriorityPhase.Exited,
            PriorityObservation.Independent => PriorityPhase.ExternalChange,
            _ => throw new ArgumentOutOfRangeException(nameof(observed)) };
        // Rechecking the live gate precedes observation. Commit that observation only if the
        // exact receipt still matches under the archive lock (a later guard receipt wins).
        Edit(tickets => tickets.Select(t => t == ticket && t.Pending ? t with { Phase = resolved } : t).ToArray());
    }

    private Archive Read()
    {
        WallpaperLibrary.RequireLocal(file, false);
        FileStream input;
        try { input = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete); }
        catch (FileNotFoundException) { return new(1, []); }
        catch (DirectoryNotFoundException) { return new(1, []); }
        using (input)
        {
            if (input.Length is <= 0 or > MaxBytes) throw new InvalidDataException("Invalid receipt size");
            var data = JsonSerializer.Deserialize<Archive>(input, Format);
            if (data is not { Schema: 1, Tickets: { Length: <= Limit + KeepFinished } rows } ||
                rows.Any(t => t == null || t.Operation == Guid.Empty || t.Pid <= 0 || t.Born <= 0 || !Allowed(t.App) ||
                    !Enum.IsDefined(t.Phase) || t.OriginalClass != 32 || t.RequestedClass != 16384 || t.Started == default) ||
                rows.Select(t => t.Operation).Distinct().Count() != rows.Length || rows.Count(t => t.Pending) > Limit ||
                rows.Where(t => t.Pending).GroupBy(t => (t.Pid,t.Born)).Any(g => g.Count() > 1))
                throw new InvalidDataException("Unrecognized priority receipts");
            return data;
        }
    }
    private void Edit(Func<PriorityTicket[], PriorityTicket[]> change)
    {
        WallpaperLibrary.RequireLocal(folder, false); Directory.CreateDirectory(folder);
        var guardPath = Path.Combine(folder,"priority-leases-v1.lock");
        WallpaperLibrary.RequireLocal(guardPath, false);
        using var guard = new FileStream(guardPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        var previous = Read().Tickets;
        var next = change(previous);
        if (next.SequenceEqual(previous)) return;
        int finished = 0;
        var saved = new Archive(1,next.Where(t => t.Pending || ++finished <= KeepFinished).ToArray());
        var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool mine = false;
        try
        {
            using (var stream = new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { mine = true; JsonSerializer.Serialize(stream,saved,Format); stream.Flush(true); }
            WallpaperLibrary.RequireLocal(file, false); File.Move(tmp,file,true); mine = false;
        }
        finally { if (mine) File.Delete(tmp); }
    }
}
