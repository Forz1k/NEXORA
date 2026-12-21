using System.Text;

namespace Nexora.Core;

// Exact order-independent comparison without retaining the whole inventory. 1024 rows
// in each sort, then private delete-on-close sorted runs, compacted at powers of two.
// No files from the inspected roots are written. Runs are not deletion receipts.
internal sealed class PagedPlanParity(CareRegistry.Kind kind, CancellationToken token) : IDisposable
{
    private sealed record Tagged(bool Native, PreviewPlanFact Fact);
    private readonly Sort names = new((a,b) => StringComparer.OrdinalIgnoreCase.Compare(a.Fact.Name,b.Fact.Name),token, inMemoryOnly: kind == CareRegistry.Kind.FirefoxThumb);
    private readonly Sort ids = new((a,b) => {
        var c=a.Fact.Volume.CompareTo(b.Fact.Volume);
        return c!=0 ? c : a.Fact.FileId.CompareTo(b.Fact.FileId);
    },token, identityOnly: true, inMemoryOnly: kind == CareRegistry.Kind.FirefoxThumb);
    private int invalid, leftRows, rightRows;

    internal void Add(bool native,IReadOnlyList<PreviewPlanFact> page)
    {
        if (page.Count > 128) throw new InvalidDataException("Invalid scanner page.");
        foreach (var fact in page)
        {
            token.ThrowIfCancellationRequested();
            if ((native ? ++rightRows : ++leftRows) > (kind == CareRegistry.Kind.FirefoxThumb ? CareRegistry.FirefoxThumbnailEntryLimit : PreviewScanReport.MaxEntries))
                throw new InvalidDataException("Scanner exceeded its published work budget.");
            if (!PreviewCleanup.IsNormalizedLeaf(kind,fact.Name) || fact.FileId==0 ||
                fact.Modified<=0 || fact.LogicalBytes is <64 or >Mp4PreviewProbe.MaxBytes)
            { invalid++; continue; }
            var row = new Tagged(native,fact);
            names.Add(row); ids.Add(row);
        }
    }

    internal PreviewPlanComparison Finish(PreviewScanReport managed,PreviewScanReport native)
    {
        int left=0,right=0,drift=0;
        void Groups(Sort sort,bool byName)
        {
            Tagged? key=null; PreviewPlanFact? m=null,n=null;
            void Emit()
            {
                if (!byName || key is null) return;
                if (m is null) right++;
                else if (n is null) left++;
                else if (m!=n) drift++;
            }
            foreach (var row in sort.Ordered())
            {
                token.ThrowIfCancellationRequested();
                if (key is null || sort.CompareKey(key,row)!=0) { Emit(); m=null; n=null; key=row; }
                if (row.Native) { if (n!=null) invalid++; n=row.Fact; }
                else { if (m!=null) invalid++; m=row.Fact; }
            }
            Emit();
        }
        Groups(names,true); Groups(ids,false);
        bool Full(PreviewScanReport r,int count) => r.State==PreviewScanState.Complete && r.Blocked==0 &&
            r.Selected==count && r.Excluded>=0 && r.Selected+r.Excluded==r.Visited;
        var state= !Full(managed,leftRows) || !Full(native,rightRows) || invalid!=0 ? PreviewPlanState.Incomplete :
            left+right+drift!=0 || managed.Excluded!=native.Excluded ? PreviewPlanState.Different : PreviewPlanState.Match;
        return new(state,left,right,drift,invalid);
    }

    public void Dispose() { names.Dispose(); ids.Dispose(); }

    private sealed class Sort(Comparison<Tagged> compare, CancellationToken token, bool identityOnly=false, bool inMemoryOnly=false) : IDisposable
    {
        private const int Chunk=1024;
        private readonly List<Tagged> buffer = new(Chunk);
        private readonly FileStream?[] tiers=new FileStream?[12]; // up to 2M observations across both engines
        private bool finished;
        internal int CompareKey(Tagged a,Tagged b)=>compare(a,b);
        internal void Add(Tagged row)
        {
            if(finished) throw new InvalidOperationException();
            buffer.Add(row);
            if(!inMemoryOnly && buffer.Count==Chunk) Flush();
        }
        private void Flush()
        {
            if(buffer.Count==0)return;
            buffer.Sort(compare);
            FileStream? run=WriteRun(buffer);
            try
            {
                buffer.Clear();
                for(int i=0;i<tiers.Length;++i)
                {
                    if(tiers[i] is not { } prev) { tiers[i]=run; run=null; return; }
                    var united=WriteRun(Merge(ReadRun(prev),ReadRun(run!)));
                    prev.Dispose(); tiers[i]=null;
                    run!.Dispose(); run=united;
                }
                throw new InvalidDataException("External sort exhausted its bounded tiers.");
            }
            finally {run?.Dispose();}
        }
        private FileStream WriteRun(IEnumerable<Tagged> rows)
        {
            // The MSI rule enumerates LocalAppData/Temp. Never spill into the directory
            // under comparison: our own transient files could change its exclusion count.
            string temp = OperatingSystem.IsWindows()
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Path.GetTempPath();
            if (!Path.IsPathFullyQualified(temp)) throw new IOException("No local scratch path.");
            temp=Path.GetFullPath(temp);
            WallpaperLibrary.RequireLocal(temp);
            var options=new FileStreamOptions{Mode=FileMode.CreateNew,Access=FileAccess.ReadWrite,Share=FileShare.None,
                Options=FileOptions.DeleteOnClose | FileOptions.SequentialScan,BufferSize=32768};
            if(!OperatingSystem.IsWindows()) options.UnixCreateMode=UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var file=new FileStream(Path.Combine(temp,"nexora-plan-"+Guid.NewGuid().ToString("N")+".tmp"),options);
            try
            {
                using(var writer=new BinaryWriter(file,Encoding.ASCII,true))
                foreach(var row in rows)
                {
                    token.ThrowIfCancellationRequested();
                    writer.Write(row.Native); writer.Write(row.Fact.Volume); writer.Write(row.Fact.FileId);
                    if (!identityOnly) {
                        writer.Write(row.Fact.Modified); writer.Write(row.Fact.LogicalBytes); writer.Write(row.Fact.Name);
                    }
                }
                file.Position=0; return file;
            }
            catch {file.Dispose(); throw;}
        }
        private IEnumerable<Tagged> ReadRun(FileStream file)
        {
            file.Position=0;
            using var r=new BinaryReader(file,Encoding.ASCII,true);
            while(file.Position<file.Length)
            {
                var native=r.ReadBoolean(); var volume=r.ReadUInt32();var id=r.ReadUInt64();
                if (identityOnly) {yield return new(native,new(string.Empty,volume,id,0,0));continue;}
                var when=r.ReadInt64();var bytes=r.ReadInt64();var name=r.ReadString();
                yield return new(native,new(name,volume,id,when,bytes));
            }
        }
        private IEnumerable<Tagged> Merge(IEnumerable<Tagged> a,IEnumerable<Tagged> b)
        {
            using var x=a.GetEnumerator(); using var y=b.GetEnumerator();
            bool hx=x.MoveNext(),hy=y.MoveNext();
            while(hx || hy)
            {
                token.ThrowIfCancellationRequested();
                if(!hy || hx && compare(x.Current,y.Current)<=0){yield return x.Current; hx=x.MoveNext();}
                else {yield return y.Current;hy=y.MoveNext();}
            }
        }
        internal IEnumerable<Tagged> Ordered()
        {
            if(finished)throw new InvalidOperationException();
            finished=true;
            buffer.Sort(compare);
            IEnumerable<Tagged> seq=buffer;
            foreach(var run in tiers) if(run!=null) seq=Merge(seq,ReadRun(run));
            return seq;
        }
        public void Dispose()
        {
            foreach(var run in tiers)run?.Dispose();
            buffer.Clear();
        }
    }
}
