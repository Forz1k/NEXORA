using Nexora.Core;

internal static class PreviewPlanChecks
{
    internal static void Check()
    {
        string Good(char id) => $"preview-{new string(id,32)}-{new string('a',64)}.mp4";
        var first = new PreviewPlanFact(Good('1'), 9, 123, 540, 64);
        var second = new PreviewPlanFact(Good('2'), 9, 124, 545, 128);
        PreviewPlanView Full(params PreviewPlanFact[] files) => new(files, true, 0, 0);
        void Expect(bool condition)
        {
            if (!condition) throw new InvalidDataException("A normalized preview plan hid a missing, changed, or ambiguous item.");
        }

        Expect(PreviewPlanComparison.Compare(Full(first, second), Full(second, first)).State == PreviewPlanState.Match);
        Expect(PreviewPlanComparison.Compare(Full(first), Full(second)) is
            { State: PreviewPlanState.Different, OnlyManaged: 1, OnlyNative: 1 });
        foreach (var changed in new[]
        {
            first with { FileId = 99 }, first with { Volume = 8 }, first with { Modified = 542 },
            first with { LogicalBytes = 65 }, first with { Name = $"preview-{new string('1',32)}-{new string('A',64)}.mp4" }
        })
            Expect(PreviewPlanComparison.Compare(Full(first), Full(changed)) is
                { State: PreviewPlanState.Different, MetadataMismatch: 1 });
        Expect(PreviewPlanComparison.Compare(Full(first), Full(first) with { Complete = false }).State == PreviewPlanState.Incomplete);
        Expect(PreviewPlanComparison.Compare(Full(first), Full(first) with { Blocked = 1 }).State == PreviewPlanState.Incomplete);
        Expect(PreviewPlanComparison.Compare(Full(first, first), Full(first)) is
            { State: PreviewPlanState.Incomplete, DuplicateOrInvalid: 1 });
        Expect(PreviewPlanComparison.Compare(Full(first, second with { FileId = first.FileId }), Full(first)) is
            { State: PreviewPlanState.Incomplete, DuplicateOrInvalid: 1 });
        Expect(PreviewPlanComparison.Compare(Full(first), Full(first with { Name = "user-file.mp4" })) is
            { State: PreviewPlanState.Incomplete, DuplicateOrInvalid: 1 });
    }
}
