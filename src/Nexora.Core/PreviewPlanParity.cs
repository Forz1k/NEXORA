namespace Nexora.Core;

internal enum PreviewScanState { Complete, Partial, Cancelled }
internal sealed record PreviewScanReport(PreviewScanState State,long Visited,long Selected,long Blocked,long Excluded)
{
    internal const int MaxEntries = 1_000_000; // global work bound; never a per-page stop
}

// Read-only normalized observations. Deliberately cannot be converted to PreparedPlan.
internal sealed record PreviewPlanFact(string Name, uint Volume, ulong FileId, long Modified, long LogicalBytes);

internal sealed record PreviewPlanView(IReadOnlyList<PreviewPlanFact> Files, bool Complete, long Blocked, long Excluded);

internal enum PreviewPlanState { Match, Different, Incomplete }

internal sealed record PreviewPlanComparison(PreviewPlanState State, int OnlyManaged, int OnlyNative, int MetadataMismatch,
    int DuplicateOrInvalid)
{
    internal static PreviewPlanComparison Compare(PreviewPlanView managed, PreviewPlanView native)
    {
        int ambiguous = 0;
        var left = Index(managed.Files, ref ambiguous);
        var right = Index(native.Files, ref ambiguous);
        int onlyManaged = left.Keys.Count(x => !right.ContainsKey(x));
        int onlyNative = right.Keys.Count(x => !left.ContainsKey(x));
        int drift = left.Count(item => right.TryGetValue(item.Key, out var other) && item.Value != other);
        var state = !managed.Complete || !native.Complete || managed.Blocked != 0 || native.Blocked != 0 || ambiguous != 0
            ? PreviewPlanState.Incomplete
            : onlyManaged + onlyNative + drift != 0 || managed.Excluded != native.Excluded ? PreviewPlanState.Different : PreviewPlanState.Match;
        return new(state, onlyManaged, onlyNative, drift, ambiguous);
    }

    private static Dictionary<string, PreviewPlanFact> Index(IReadOnlyList<PreviewPlanFact> facts, ref int ambiguous)
    {
        var index = new Dictionary<string, PreviewPlanFact>(StringComparer.OrdinalIgnoreCase);
        var identities = new HashSet<(uint Volume, ulong FileId)>();
        foreach (var fact in facts)
        {
            if (!PreviewCleanup.IsManaged(fact.Name) || fact.FileId == 0 || fact.Modified <= 0 ||
                fact.LogicalBytes is < 64 or > Mp4PreviewProbe.MaxBytes ||
                !index.TryAdd(fact.Name, fact) || !identities.Add((fact.Volume, fact.FileId)))
                ambiguous++;
        }
        return index;
    }
}
