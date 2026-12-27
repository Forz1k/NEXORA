using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

// Distinct data-only profile document; never shares appearance/capability
// schema, authorizations, live execution state, or history.
internal sealed class WorkflowCatalogSnapshot(CatalogVersion version,Guid revision,LocalWorkflow[] entries)
{
    internal CatalogVersion Version {get;}=version;
    internal Guid Revision {get;}=revision;
    internal ReadOnlyCollection<LocalWorkflow> Entries {get;}=Array.AsReadOnly(entries.ToArray());
    internal LocalWorkflow? Match(string? phrase)=>AppearanceLocalCommand.Normalize(phrase) is {} key?
        Entries.SingleOrDefault(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Key,key)):null;
}

internal sealed class WorkflowCatalog
{
    internal const int MaximumEntries=8,MaximumBytes=36*1024;
    internal const string FileName="local-workflows.json",PendingName=".nexora-workflows-pending.tmp",
        BackupName="local-workflows.replace-backup.json",RecoveryName="local-workflows.recovery.json";
    private sealed record Document(int Schema,Guid Revision,JsonElement[] Entries);
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive=false,RespectRequiredConstructorParameters=true,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=8
    };
    private readonly FixedCatalogStore<WorkflowCatalogSnapshot> storage;
    internal WorkflowCatalog(SettingsStore profile,Action<string,string,string?>? testPublication=null)
        => storage=new(profile,CatalogPurpose.Workflow,Decode,s=>s.Version,testPublication);

    internal CatalogStoreResult<WorkflowCatalogSnapshot> Inspect()=>storage.Inspect();
    internal bool IsCurrent(WorkflowCatalogSnapshot basis)=>Inspect().Snapshot is {} live&&storage.Same(basis.Version,live.Version);

    internal CatalogStoreResult<WorkflowCatalogSnapshot> Save(WorkflowCatalogSnapshot expected,LocalWorkflow recipe,LocalWorkflow? replace=null)
        => storage.Change(expected.Version,current=>
        {
            if(replace is not null&&!expected.Entries.Contains(replace))return new(CatalogOutcome.Invalid);
            int index=replace is null?-1:Array.FindIndex(current.Entries.ToArray(),e=>SameKey(e,replace));
            if(replace is not null&&index<0)return new(CatalogOutcome.Invalid);
            if(replace is null&&current.Entries.Count>=MaximumEntries)return new(CatalogOutcome.Full);
            if(current.Entries.Where((_,i)=>i!=index).Any(e=>SameKey(e,recipe)))return new(CatalogOutcome.DuplicateName);
            var next=current.Entries.ToList();
            if(index<0)next.Add(recipe);
            else
            {
                var old=next[index];
                if(old.Phrase==recipe.Phrase&&old.Power==recipe.Power&&old.Steps.SequenceEqual(recipe.Steps))
                    return new(CatalogOutcome.Unchanged);
                next[index]=recipe;
            }
            return new(CatalogOutcome.Saved,Encode(next));
        });

    internal CatalogStoreResult<WorkflowCatalogSnapshot> Remove(WorkflowCatalogSnapshot expected,LocalWorkflow exact)
        => storage.Change(expected.Version,current=>
        {
            if(!expected.Entries.Contains(exact))return new(CatalogOutcome.Invalid);
            var next=current.Entries.Where(e=>!SameKey(e,exact)).ToArray();
            return next.Length==current.Entries.Count?new(CatalogOutcome.Invalid):new(CatalogOutcome.Saved,Encode(next));
        });

    private static bool SameKey(LocalWorkflow a,LocalWorkflow b)=>StringComparer.OrdinalIgnoreCase.Equals(a.Key,b.Key);
    private static WorkflowCatalogSnapshot Decode(CatalogVersion version,byte[]? bytes)
    {
        if(bytes is null)return new(version,Guid.Empty,[]);
        if(bytes.Length is <2 or >MaximumBytes)throw new InvalidDataException("Workflow catalog size.");
        _=AppearanceSequence.StrictUtf8.GetCharCount(bytes);
        var doc=JsonSerializer.Deserialize<Document>(bytes,Json);
        if(doc is not {Schema:1,Entries.Length:<=MaximumEntries}||doc.Revision==Guid.Empty)
            throw new InvalidDataException("Unsupported workflow catalog.");
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var entries=new List<LocalWorkflow>();
        foreach(var element in doc.Entries)
        {
            if(element.ValueKind!=JsonValueKind.Object||LocalWorkflow.ImportText(element.GetRawText()) is not {} recipe||
                !keys.Add(recipe.Key))throw new InvalidDataException("Invalid or duplicate workflow recipe.");
            entries.Add(recipe);
        }
        return new(version,doc.Revision,entries.ToArray());
    }
    private static byte[] Encode(IEnumerable<LocalWorkflow> entries)
    {
        var records=entries.Select(recipe=>
        {
            using var json=JsonDocument.Parse(recipe.ExportText());
            return json.RootElement.Clone();
        }).ToArray();
        return JsonSerializer.SerializeToUtf8Bytes(new Document(1,Guid.NewGuid(),records),Json);
    }
}
