namespace Nexora.Core;

public enum ModeWriteStatus { Saved, Unchanged, Conflict, Unavailable }
public sealed record ModeProfileUndo(Preferences Previous, Preferences Applied);

public static class ModeProfileTransaction
{
    public static ModeWriteStatus Apply(ModeProfile profile, Preferences current,
        Func<Preferences, Preferences, bool> saveIfUnchanged, out ModeProfileUndo? undo)
    {
        undo = null;
        var next = profile.PreviewOn(current);
        if (next is null) return ModeWriteStatus.Unavailable;
        if (next == current) return ModeWriteStatus.Unchanged;
        var status = TryWrite(current, next, saveIfUnchanged);
        if (status == ModeWriteStatus.Saved) undo = new(current, next);
        return status;
    }

    public static ModeWriteStatus Undo(ModeProfileUndo undo, Preferences current,
        Func<Preferences, Preferences, bool> saveIfUnchanged) =>
        current != undo.Applied ? ModeWriteStatus.Conflict : TryWrite(current, undo.Previous, saveIfUnchanged);

    private static ModeWriteStatus TryWrite(Preferences current, Preferences replacement,
        Func<Preferences, Preferences, bool> saveIfUnchanged)
    {
        try { return saveIfUnchanged(current, replacement) ? ModeWriteStatus.Saved : ModeWriteStatus.Conflict; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        { return ModeWriteStatus.Unavailable; }
    }
}
