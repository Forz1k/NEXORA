namespace Nexora.Core;

internal readonly record struct CareReviewSummary(int Total, long TotalBytes, int Excluded, long ExcludedBytes)
{
    internal int Remaining => Total - Excluded;
    internal long RemainingBytes => TotalBytes - ExcludedBytes;
}

// Only checks the presentation/review contract. The existing pinned file executor remains authoritative.
internal static class CarePlanReview
{
    internal const int Limit = 4096;
    internal static readonly TimeSpan ApprovalLifetime = TimeSpan.FromMinutes(5);

    internal static CareReviewSummary? Evaluate(IReadOnlyList<PreviewCleanup.PreviewItem> files,
        int expectedCount, long expectedBytes, IReadOnlyCollection<string> exclusions)
    {
        if (expectedCount is < 0 or > Limit || files.Count != expectedCount ||
            expectedBytes < 0 || exclusions.Count > files.Count) return null;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var exact = new Dictionary<string, long>(StringComparer.Ordinal);
        long total = 0, omitted = 0;
        foreach (var file in files)
        {
            if (file == null || string.IsNullOrWhiteSpace(file.Id) || file.LogicalBytes < 0 ||
                !ids.Add(file.Id) || file.LogicalBytes > long.MaxValue - total) return null;
            exact.Add(file.Id, file.LogicalBytes);
            total += file.LogicalBytes;
        }
        if (total != expectedBytes) return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in exclusions)
        {
            if (id == null || !seen.Add(id) || !exact.TryGetValue(id, out long bytes)) return null;
            omitted += bytes; // bounded by validated total, each key counted once
        }
        return new(expectedCount, total, seen.Count, omitted);
    }

    internal static bool Fresh(TimeSpan issued, TimeSpan now) =>
        issued >= TimeSpan.Zero && now >= issued && now - issued < ApprovalLifetime;
}

// In-memory only. A matching total is insufficient; every excluded opaque key must match.
// No path-taking operation, persistent permission or authority to bypass PreviewCleanup.Apply.
internal sealed class CareReviewApproval
{
    private readonly object owner;
    private readonly string[] exclusions;
    private readonly TimeSpan issued;
    private bool consumed;

    internal CareReviewApproval(object owner, IReadOnlyCollection<string> exclusions, TimeSpan issued)
    {
        this.owner = owner;
        this.exclusions = exclusions.Order(StringComparer.Ordinal).ToArray();
        this.issued = issued;
    }

    internal bool Matches(object plan, IReadOnlyCollection<string> selected, TimeSpan now) =>
        !consumed && ReferenceEquals(owner, plan) && CarePlanReview.Fresh(issued, now) &&
        selected.Count == exclusions.Length && selected.Order(StringComparer.Ordinal).SequenceEqual(exclusions, StringComparer.Ordinal);

    internal bool TryTake(object plan, IReadOnlyCollection<string> selected, TimeSpan now)
    {
        bool valid = Matches(plan, selected, now);
        consumed = true; // even a failed attempt cannot be replayed
        return valid;
    }
}
