
namespace Nexora.Core;

internal enum SessionOutcome { Previewed, Saved, Unchanged, Cancelled, Expired, Conflict, Unavailable, NotAuthorized, Restored }
internal sealed record HistoryEntry(DateTimeOffset At, string Outcome);

// Single local trusted UI owns this session. A pasted JSON document never
// grants authority. An approval is only for the exact, immutable preview.
internal sealed class AppearanceSession(SettingsStore store, TimeProvider clock, bool permitInitialDefault = false)
{
    internal static readonly TimeSpan ApprovalTtl = TimeSpan.FromSeconds(60);
    private readonly object gate = new();
    private readonly Queue<HistoryEntry> history = new();
    private AppearancePreview? offered;
    private bool prepared, consumed;
    private ModeProfileUndo? undo;
    private long started;
    private SettingsStatus initialStatus;

    internal HistoryEntry[] History { get { lock (gate) return history.ToArray(); } }
    private SessionOutcome Record(SessionOutcome result)
    {
        // All callers already take the lock; a finite history contains status
        // only, no raw input, account, file path or system data.
        if (history.Count == 16) history.Dequeue();
        history.Enqueue(new(clock.GetUtcNow(), result.ToString()));
        return result;
    }

    internal SessionOutcome Preview(AppearanceSequence sequence, out AppearancePreview? preview)
    {
        lock (gate)
        {
            preview = null;
            if (prepared) return Record(SessionOutcome.NotAuthorized);
            prepared = true;
            var current = store.Load();
            if (current.Status != SettingsStatus.Loaded && !(permitInitialDefault && current.Status == SettingsStatus.Default))
                return Record(SessionOutcome.Unavailable);
            initialStatus = current.Status;
            offered = preview = sequence.Preview(current.Value);
            started = clock.GetTimestamp();
            return Record(SessionOutcome.Previewed);
        }
    }

    // Called only after the actual local UI has shown all stages and requested
    // explicit confirmation. No serialized consent, profile path, or LLM action.
    internal SessionOutcome Commit(AppearancePreview? preview, bool confirmed, CancellationToken token)
    {
        lock (gate)
        {
            if (consumed || offered is null || !ReferenceEquals(preview, offered)) return Record(SessionOutcome.NotAuthorized);
            consumed = true;
            var exact = offered; offered = null;
            long now = clock.GetTimestamp();
            if (now < started || clock.GetElapsedTime(started, now) >= ApprovalTtl) return Record(SessionOutcome.Expired);
            if (!confirmed || token.IsCancellationRequested) return Record(SessionOutcome.Cancelled);
            var current = store.Load();
            if (current.Status != initialStatus) return Record(SessionOutcome.Unavailable);
            if (current.Value != exact.Before) return Record(SessionOutcome.Conflict);
            if (token.IsCancellationRequested) return Record(SessionOutcome.Cancelled);
            // Commit boundary: one existing CAS-backed appearance write, never
            // partially execute superseded intermediate stages. If cancellation
            // arrives during the synchronous save, report the actual result.
            var result = ModeProfileTransaction.Apply(exact.FinalProfile, exact.Before, store.SaveIfUnchanged, out undo);
            return Record(result switch {
                ModeWriteStatus.Saved => SessionOutcome.Saved,
                ModeWriteStatus.Unchanged => SessionOutcome.Unchanged,
                ModeWriteStatus.Conflict => SessionOutcome.Conflict,
                _ => SessionOutcome.Unavailable
            });
        }
    }

    internal SessionOutcome Restore(bool confirmed, CancellationToken token)
    {
        lock (gate)
        {
            if (undo is not { } exact) return Record(SessionOutcome.NotAuthorized);
            undo = null; // One undo attempt; a conflict can never be retried automatically.
            if (!confirmed || token.IsCancellationRequested) return Record(SessionOutcome.Cancelled);
            var current = store.Load();
            if (current.Status != SettingsStatus.Loaded) return Record(SessionOutcome.Unavailable);
            if (current.Value != exact.Applied) return Record(SessionOutcome.Conflict);
            if (token.IsCancellationRequested) return Record(SessionOutcome.Cancelled);
            var result = ModeProfileTransaction.Undo(exact, current.Value, store.SaveIfUnchanged);
            return Record(result switch {
                ModeWriteStatus.Saved => SessionOutcome.Restored,
                ModeWriteStatus.Conflict => SessionOutcome.Conflict,
                _ => SessionOutcome.Unavailable
            });
        }
    }
}
