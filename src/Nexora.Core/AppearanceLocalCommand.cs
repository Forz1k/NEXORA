using System.Globalization;
using System.Text;

namespace Nexora.Core;

internal enum LocalAppearanceMatch { Invalid, Unknown, Ambiguous, Matched }
internal enum LocalAppearanceCommandState { Pending, Cancelled, Expired, CatalogChanged }

// A typed lookup in the existing user-owned catalog; no alias file, parser,
// external action, arbitrary arguments, model or authorization from text.
internal static class AppearanceLocalCommand
{
    internal const int MaximumInput=128;
    internal static LocalAppearanceMatch Match(SequenceCatalogSnapshot snapshot,string? input,out Guid id)
    {
        id=Guid.Empty;
        if(Normalize(input) is not {} key)return LocalAppearanceMatch.Invalid;
        foreach(var entry in snapshot.Entries)
        {
            if(Normalize(entry.Sequence.Name) is not {} name||!StringComparer.OrdinalIgnoreCase.Equals(key,name))continue;
            if(id!=Guid.Empty){id=Guid.Empty;return LocalAppearanceMatch.Ambiguous;}
            id=entry.Id;
        }
        return id==Guid.Empty?LocalAppearanceMatch.Unknown:LocalAppearanceMatch.Matched;
    }

    internal static string? Normalize(string? text)
    {
        if(text is null||text.Length is 0 or >MaximumInput)return null;
        try
        {
            _=AppearanceSequence.StrictUtf8.GetByteCount(text); // reject malformed UTF-16, never replacement-fold
            var buffer=new StringBuilder(text.Length);bool pendingSpace=false;
            foreach(var rune in text.Normalize(NormalizationForm.FormC).EnumerateRunes())
            {
                var category=Rune.GetUnicodeCategory(rune);
                // No multiline text, tabs, zero-width/bidi format tokens or controls.
                if(category is UnicodeCategory.Control or UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
                    return null;
                if(category==UnicodeCategory.SpaceSeparator){pendingSpace=buffer.Length>0;continue;}
                if(pendingSpace){buffer.Append(' ');pendingSpace=false;}
                buffer.Append(rune.ToString());
            }
            return buffer.Length==0?null:buffer.ToString();
        }
        catch(ArgumentException){return null;}
    }
}

// A ticket is just a bound preview source, never permission to commit. A
// replacement prompt consumes the same deadline; no reset at opening Apply.
internal sealed class LocalAppearanceCommandTicket(SequenceCatalogSnapshot snapshot,Guid id,TimeProvider clock,long? requestedAt=null)
{
    internal SequenceCatalogSnapshot Snapshot {get;}=snapshot;
    private readonly long issued=requestedAt??clock.GetTimestamp();
    private long? lastObserved;
    internal LocalAppearanceCommandState State {get;private set;}=LocalAppearanceCommandState.Pending;
    internal void Cancel(){if(State==LocalAppearanceCommandState.Pending)State=LocalAppearanceCommandState.Cancelled;}
    internal void CatalogChanged(){if(State==LocalAppearanceCommandState.Pending)State=LocalAppearanceCommandState.CatalogChanged;}
    internal TimeSpan Remaining(bool permitted)
    {
        if(!permitted)Cancel();
        if(State!=LocalAppearanceCommandState.Pending)return TimeSpan.Zero;
        long now=clock.GetTimestamp();
        if(lastObserved is {} last&&now<last){State=LocalAppearanceCommandState.Expired;return TimeSpan.Zero;}
        lastObserved=now;
        var elapsed=clock.GetElapsedTime(issued,now);
        if(elapsed<TimeSpan.Zero||elapsed>=AppearanceSession.ApprovalTtl){State=LocalAppearanceCommandState.Expired;return TimeSpan.Zero;}
        return AppearanceSession.ApprovalTtl-elapsed;
    }
    internal SavedAppearanceSequence? Read(AppearanceSequenceCatalog catalog,bool permitted)
    {
        if(Remaining(permitted)<=TimeSpan.Zero)return null;
        var read=catalog.Open(Snapshot,id);
        if(read.Outcome==CatalogOutcome.Opened&&read.Snapshot?.Entries.SingleOrDefault(x=>x.Id==id) is {} target)
            return Remaining(permitted)>TimeSpan.Zero?target:null;
        CatalogChanged();return null;
    }
}
