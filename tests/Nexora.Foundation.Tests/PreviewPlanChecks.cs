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

        var allowed = Enumerable.Range(0,CareRegistry.Labels.Count).Select(CareRegistry.NormalizedKind).Where(k=>k.HasValue).ToArray();
        Expect(allowed.SequenceEqual(new CareRegistry.Kind?[]{CareRegistry.Kind.Video,CareRegistry.Kind.Msi,CareRegistry.Kind.Dump,CareRegistry.Kind.ChromiumHttp,CareRegistry.Kind.FirefoxHttp,CareRegistry.Kind.MsbuildFailure,CareRegistry.Kind.JavaFatal,CareRegistry.Kind.FirefoxThumb}));
        Expect(CareRegistry.NormalizedKind(-1) is null && CareRegistry.NormalizedKind(int.MaxValue) is null);
        Expect(CareRegistry.IsCanonicalFirefoxProfile("x4yz0000.default-release") &&
            !CareRegistry.IsCanonicalFirefoxProfile("X4yz0000.default") &&
            !CareRegistry.IsCanonicalFirefoxProfile("x4yz0000.default.old"));
        using (var thumbs = new PagedPlanParity(CareRegistry.Kind.FirefoxThumb,CancellationToken.None))
        {
            // Multiple chunks in other categories spill. Browser-derived names never do.
            var rows=Enumerable.Range(1,2048).Select(i=>new PreviewPlanFact($"{i:x32}.png",9,(ulong)i,540,100)).ToArray();
            foreach(var page in rows.Chunk(64)) thumbs.Add(false,page);
            foreach(var page in rows.Reverse().Chunk(64)) thumbs.Add(true,page);
            var report=new PreviewScanReport(PreviewScanState.Complete,rows.Length,rows.Length,0,0);
            Expect(thumbs.Finish(report,report).State==PreviewPlanState.Match);
        }
        var archive=System.Text.Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(
            "2024-02-29T23:59:58.1234567+00:00 settings_Loaded\n",2800)));
        Expect(CareArchiveObservation.Complete(new MemoryStream(archive)));
        Expect(!CareArchiveObservation.Complete(new MemoryStream(archive[..^1])));
        archive[3]=(byte)'3';
        Expect(!CareArchiveObservation.Complete(new MemoryStream(archive)));
        Expect(PreviewCleanup.IsNormalizedLeaf(CareRegistry.Kind.NexoraLogArchive,"nexora.log.1") &&
            !PreviewCleanup.IsNormalizedLeaf(CareRegistry.Kind.NexoraLogArchive,"nexora.log") &&
            !allowed.Contains(CareRegistry.Kind.NexoraLogArchive));
        var diagnostic=new PreviewCleanup(Path.Combine(Path.GetTempPath(),"NEXORA"),CareRegistry.Kind.NexoraLogArchive,null);
        try { diagnostic.Prepare(CancellationToken.None); Expect(false); }
        catch(InvalidOperationException) {}
        try { diagnostic.Execute([],CancellationToken.None); Expect(false); }
        catch(InvalidOperationException) {}
        // Force more than one spill/merge tier; compare opposite orders without retaining
        // all rows in the product comparator. Size, identity and exclusion mismatches fail.
        const int n=10000;
        PreviewPlanFact At(int i) => new($"preview-{i:x32}-{i:x64}.mp4",19,(ulong)i+1,812,64);
        foreach (int caseId in new[]{0,1,2,3,4,5})
        {
            using var index=new PagedPlanParity(CareRegistry.Kind.Video,CancellationToken.None);
            const int page=64;
            for(int offset=0;offset<n;offset+=page)
            {
                var left=Enumerable.Range(offset,Math.Min(page,n-offset)).Select(At).ToArray();
                var right=Enumerable.Range(offset,Math.Min(page,n-offset)).Select(i=>At(n-i-1)).ToArray();
                if(offset==0 && caseId==2)right[0]=right[0] with { LogicalBytes=65 };
                if(offset==0 && caseId==3)right[0]=right[0] with { FileId=right[1].FileId };
                index.Add(false,left);index.Add(true,right);
            }
            var m=new PreviewScanReport(PreviewScanState.Complete,n,n,0,0);
            var r=caseId switch { 1=>m with {Visited=n+1,Excluded=1},4=>m with {State=PreviewScanState.Partial},
                5=>m with {State=PreviewScanState.Cancelled}, _=>m };
            var expected=caseId switch { 0=>PreviewPlanState.Match, 1 or 2=>PreviewPlanState.Different, _=>PreviewPlanState.Incomplete };
            Expect(index.Finish(m,r).State==expected);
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
