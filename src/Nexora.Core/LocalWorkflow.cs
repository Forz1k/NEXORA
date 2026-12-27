using System.Collections.ObjectModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Nexora.Core;

// Closed local UI actions. Fixed identifiers have no text arguments, paths,
// command interpreter, external caller, settings write or remote transport.
internal enum WorkflowStep
{
    Overview, Appearance, Profiles, Effects, Workshop, Diagnostics,
    Notepad, Wait1, Wait3, Wait5,
    PreviewGames, PreviewWork, PreviewStream, PreviewNight, PreviewMusic
}
internal enum WorkflowPower { Any, Ac, Battery }
internal enum WorkflowState { Review, Running, Completed, Cancelled, Expired, Conflict, Unavailable, ConditionBlocked, Failed }
internal enum WorkflowStepResult { Completed, LaunchRequested, Failed }
internal readonly record struct WorkflowObservation(bool Permitted, Guid Revision, Preferences Current, bool ProfileUnchanged, bool? OnBattery);

internal sealed class LocalWorkflow
{
    internal const int MaximumSteps=8,MaximumPhrase=48,MaximumWaitSeconds=15,MaximumExchangeBytes=4096;
    private sealed record Exchange(int Schema,string Phrase,string Power,string[] Steps);
    private static readonly JsonSerializerOptions ExchangeJson=new(JsonSerializerDefaults.Web)
    {PropertyNameCaseInsensitive=false,RespectRequiredConstructorParameters=true,AllowDuplicateProperties=false,
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,MaxDepth=4,WriteIndented=true};
    public string Phrase {get;}
    internal string Key {get;}
    internal WorkflowPower Power {get;}
    internal ReadOnlyCollection<WorkflowStep> Steps {get;}
    private LocalWorkflow(string phrase,string key,WorkflowPower power,WorkflowStep[] steps)
        => (Phrase,Key,Power,Steps)=(phrase,key,power,Array.AsReadOnly(steps));

    internal static LocalWorkflow? Create(string? phrase,WorkflowPower power,IEnumerable<WorkflowStep> source)
    {
        if(phrase is null||phrase.Length>MaximumPhrase||AppearanceLocalCommand.Normalize(phrase) is not {} key||key.Length>MaximumPhrase||
            !Enum.IsDefined(power))return null;
        var steps=source.Take(MaximumSteps+1).ToArray();
        if(steps.Length is <1 or >MaximumSteps||steps.Any(s=>!Enum.IsDefined(s))||steps.Sum(WaitSeconds)>MaximumWaitSeconds||
            steps.Count(s=>s==WorkflowStep.Notepad)>1||steps.Take(steps.Length-1).Any(IsPreview))return null;
        // Waiting alone is not a useful command; every recipe has an effect.
        if(steps.All(s=>WaitSeconds(s)>0))return null;
        return new(key,key,power,steps);
    }
    // Explicit copy/paste of closed data into an editor draft, never consent.
    // Strict keys, exact enum spellings (not numeric tokens), no arbitrary arguments.
    internal string ExportText()=>JsonSerializer.Serialize(new Exchange(1,Phrase,Power.ToString(),Steps.Select(x=>x.ToString()).ToArray()),ExchangeJson);
    internal static LocalWorkflow? ImportText(string? text)
    {
        if(text is null||text.Length is <2 or >MaximumExchangeBytes)return null;
        try
        {
            if(AppearanceSequence.StrictUtf8.GetByteCount(text)>MaximumExchangeBytes)return null;
            var doc=JsonSerializer.Deserialize<Exchange>(text,ExchangeJson);
            if(doc is not {Schema:1,Steps.Length:>=1 and <=MaximumSteps}||!ExactEnum<WorkflowPower>(doc.Power,out var power))return null;
            var steps=new WorkflowStep[doc.Steps.Length];
            for(int i=0;i<steps.Length;i++)if(!ExactEnum(doc.Steps[i],out steps[i]))return null;
            return Create(doc.Phrase,power,steps);
        }
        catch(Exception ex) when(ex is JsonException or EncoderFallbackException){return null;}
    }
    private static bool ExactEnum<T>(string? value,out T parsed) where T:struct,Enum=>
        Enum.TryParse(value,ignoreCase:false,out parsed)&&Enum.IsDefined(parsed)&&string.Equals(Enum.GetName(parsed),value,StringComparison.Ordinal);
    internal static int WaitSeconds(WorkflowStep step)=>step switch{WorkflowStep.Wait1=>1,WorkflowStep.Wait3=>3,WorkflowStep.Wait5=>5,_=>0};
    internal static bool IsPreview(WorkflowStep step)=>step is WorkflowStep.PreviewGames or WorkflowStep.PreviewWork or WorkflowStep.PreviewStream or WorkflowStep.PreviewNight or WorkflowStep.PreviewMusic;
    internal static string? PreviewPreset(WorkflowStep step)=>step switch
    {
        WorkflowStep.PreviewGames=>"games",WorkflowStep.PreviewWork=>"work",WorkflowStep.PreviewStream=>"stream",
        WorkflowStep.PreviewNight=>"night",WorkflowStep.PreviewMusic=>"music",_=>null
    };
}

// Session-local recipe book. No persistent authorization or file format.
// A revision invalidates every pending review, even if a change is reverted.
internal sealed class WorkflowBook
{
    internal const int MaximumEntries=8;
    private readonly List<LocalWorkflow> entries=[];
    internal IReadOnlyList<LocalWorkflow> Entries=>entries.AsReadOnly();
    internal Guid Revision {get;private set;}=Guid.NewGuid();
    internal bool Save(LocalWorkflow recipe,LocalWorkflow? replace=null)
    {
        int index=replace is null?-1:entries.IndexOf(replace);
        if(replace is not null&&index<0||replace is null&&entries.Count>=MaximumEntries||
            entries.Where(e=>!ReferenceEquals(e,replace)).Any(e=>StringComparer.OrdinalIgnoreCase.Equals(e.Key,recipe.Key)))return false;
        if(replace is null)entries.Add(recipe);else entries[index]=recipe;
        Revision=Guid.NewGuid();return true;
    }
    internal bool Remove(LocalWorkflow exact)
    {
        if(!entries.Remove(exact))return false;
        Revision=Guid.NewGuid();return true;
    }
    internal LocalWorkflow? Match(string? phrase)
    {
        if(AppearanceLocalCommand.Normalize(phrase) is not {} key)return null;
        return entries.SingleOrDefault(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Key,key));
    }
}

// One local owner review, immutable exact recipe, single consumption. The
// UI supplies permission/profile/clock/power observations at each boundary.
// No task/dispatcher, side effect, file operation or implicit retry here.
internal sealed class WorkflowRun(LocalWorkflow recipe,Guid revision,Preferences baseline,TimeProvider clock)
{
    internal static readonly TimeSpan ReviewLifetime=TimeSpan.FromSeconds(60),RunLifetime=TimeSpan.FromSeconds(30);
    private readonly long issued=clock.GetTimestamp();
    private long? last;
    private long started;
    internal LocalWorkflow Recipe {get;}=recipe;
    internal WorkflowState State {get;private set;}=WorkflowState.Review;
    internal int NextIndex {get;private set;}
    internal void Cancel(WorkflowState reason=WorkflowState.Cancelled)
    {
        if(State is WorkflowState.Review or WorkflowState.Running)
            State=reason is WorkflowState.Review or WorkflowState.Running or WorkflowState.Completed?WorkflowState.Cancelled:reason;
    }
    private bool Observe(WorkflowObservation observation,bool checkPower)
    {
        long now=clock.GetTimestamp();
        long origin=State==WorkflowState.Review?issued:started;
        TimeSpan limit=State==WorkflowState.Review?ReviewLifetime:RunLifetime;
        if(now<origin||last is {} seen&&now<seen||clock.GetElapsedTime(origin,now)>=limit)
        {Cancel(WorkflowState.Expired);return false;}
        last=now;
        if(!observation.Permitted){Cancel(WorkflowState.Cancelled);return false;}
        if(!Preferences.IsValid(baseline)||!Preferences.IsValid(observation.Current)||observation.Revision!=revision||observation.Current!=baseline||!observation.ProfileUnchanged)
        {Cancel(WorkflowState.Conflict);return false;}
        if(checkPower&&Recipe.Power!=WorkflowPower.Any)
        {
            if(observation.OnBattery is null){Cancel(WorkflowState.Unavailable);return false;}
            if(observation.OnBattery!=(Recipe.Power==WorkflowPower.Battery)){Cancel(WorkflowState.ConditionBlocked);return false;}
        }
        return true;
    }
    internal bool ReviewValid(WorkflowObservation observation)=>State==WorkflowState.Review&&Observe(observation,false);
    internal bool Begin(bool confirmed,WorkflowObservation observation)
    {
        if(State!=WorkflowState.Review)return false;
        if(!confirmed){Cancel();return false;}
        if(!Observe(observation,true))return false;
        started=last!.Value;State=WorkflowState.Running;return true;
    }
    internal bool CanStep(WorkflowObservation observation)=>State==WorkflowState.Running&&NextIndex<Recipe.Steps.Count&&Observe(observation,true);
    internal bool Advance(int index,WorkflowStepResult result)
    {
        if(State!=WorkflowState.Running||index!=NextIndex||index>=Recipe.Steps.Count)return false;
        if(result==WorkflowStepResult.Failed||result!= (Recipe.Steps[index]==WorkflowStep.Notepad?WorkflowStepResult.LaunchRequested:WorkflowStepResult.Completed))
        {Cancel(WorkflowState.Failed);return false;}
        ++NextIndex;
        if(NextIndex==Recipe.Steps.Count)State=WorkflowState.Completed;
        return true;
    }
}
