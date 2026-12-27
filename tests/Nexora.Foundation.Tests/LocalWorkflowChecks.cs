using Nexora.Core;

internal static class LocalWorkflowChecks
{
    private static readonly Preferences Before=new(){Theme="Dark",Accent="#7755AA",ReduceMotion=true};
    private sealed class Clock:TimeProvider
    {
        internal long Now;
        public override long TimestampFrequency=>TimeSpan.TicksPerSecond;
        public override long GetTimestamp()=>Now;
        internal void Step(int seconds)=>Now+=TimeSpan.FromSeconds(seconds).Ticks;
    }
    internal static readonly (string Name,Action<string> Run)[] All=[
        ("Local workflows closed typed recipes, bounded waits and single fixed launch",_=>Recipes()),
        ("Local workflow phrase book exact normalized lookup and revision invalidation",_=>Book()),
        ("Local workflow manual JSON exchange rejects unknown actions, arguments, duplicate keys and bounds",_=>Exchange()),
        ("Local workflow one-shot review expiry and conflicts fail closed",_=>Review()),
        ("Local workflows check condition, cancellation and time at each step",_=>Boundaries()),
        ("Local workflows preserve truthful step results and cannot replay",_=>Results())
    ];
    private static void Check(bool ok,string detail){if(!ok)throw new InvalidOperationException(detail);}
    private static LocalWorkflow Make(params WorkflowStep[] steps)=>LocalWorkflow.Create("Утро",WorkflowPower.Any,steps)!;
    private static void Recipes()
    {
        Check(Make(WorkflowStep.Appearance,WorkflowStep.Wait1,WorkflowStep.Notepad,WorkflowStep.PreviewNight).Steps.Count==4,"valid local workflow");
        Check(LocalWorkflow.Create("",WorkflowPower.Any,[WorkflowStep.Overview]) is null&&LocalWorkflow.Create("bad\u202e",WorkflowPower.Any,[WorkflowStep.Overview]) is null&&
            LocalWorkflow.Create("x",(WorkflowPower)123,[WorkflowStep.Overview]) is null&&LocalWorkflow.Create(new string('x',49),WorkflowPower.Any,[WorkflowStep.Overview]) is null,"invalid phrase/condition");
        foreach(var bad in new WorkflowStep[][]{[],[(WorkflowStep)99],[WorkflowStep.Wait1],Enumerable.Repeat(WorkflowStep.Overview,9).ToArray(),
            [WorkflowStep.Notepad,WorkflowStep.Notepad],[WorkflowStep.PreviewNight,WorkflowStep.Wait1],[WorkflowStep.PreviewGames,WorkflowStep.PreviewWork],
            [WorkflowStep.Wait5,WorkflowStep.Wait5,WorkflowStep.Wait5,WorkflowStep.Wait1,WorkflowStep.Overview]})
            Check(LocalWorkflow.Create("test",WorkflowPower.Any,bad) is null,"invalid workflow accepted");
        Check(Make(WorkflowStep.Wait5,WorkflowStep.Wait5,WorkflowStep.Wait5,WorkflowStep.Overview).Steps.Count==4,"exact wait bound");
        Check(LocalWorkflow.PreviewPreset(WorkflowStep.PreviewMusic)=="music"&&LocalWorkflow.PreviewPreset(WorkflowStep.Notepad) is null,"closed preview mapping");
    }
    private static void Book()
    {
        var book=new WorkflowBook();var stamp=book.Revision;var start=LocalWorkflow.Create("  Мой\u00a0  УтрО ",WorkflowPower.Any,[WorkflowStep.Overview])!;
        Check(book.Save(start)&&book.Revision!=stamp&&ReferenceEquals(book.Match("мой утро"),start),"exact folded phrase");
        Check(book.Match("мой утро!") is null&&book.Match("мой\tутро") is null&&book.Match("мой \u200bутро") is null,"prefix/fuzzy/control incorrectly matched");
        Check(!book.Save(LocalWorkflow.Create("МОЙ УТРО",WorkflowPower.Any,[WorkflowStep.Notepad])!),"normalized duplicate admitted");
        var replaced=LocalWorkflow.Create("Мой Утро",WorkflowPower.Any,[WorkflowStep.Appearance])!;stamp=book.Revision;
        Check(book.Save(replaced,start)&&book.Revision!=stamp&&!book.Remove(start)&&ReferenceEquals(book.Match("мой утро"),replaced),"replace exact and stale reject");
        stamp=book.Revision;Check(book.Remove(replaced)&&book.Save(start)&&book.Revision!=stamp,"in-memory catalog ABA did not change revision");
        for(int i=1;i<WorkflowBook.MaximumEntries;i++)Check(book.Save(LocalWorkflow.Create("recipe"+i,WorkflowPower.Any,[WorkflowStep.Overview])!),"bounded book fill");
        Check(!book.Save(Make(WorkflowStep.Profiles)),"book exceeded bound");
    }
    private static void Exchange()
    {
        var original=LocalWorkflow.Create("Сценарий",WorkflowPower.Battery,[WorkflowStep.Notepad,WorkflowStep.Wait3,WorkflowStep.PreviewWork])!;
        string data=original.ExportText();var imported=LocalWorkflow.ImportText(data);
        Check(imported is not null&&imported.Phrase==original.Phrase&&imported.Power==original.Power&&imported.Steps.SequenceEqual(original.Steps),"roundtrip strict text");
        foreach(string bad in new[]{data.Replace("\"Notepad\"","\"shell.exe\""),data.Replace("\"Notepad\"","\"6\""),data.Replace("\"Notepad\"","6"),
            data.Replace("\"Battery\"","\"battery\""),data.Replace("\"schema\": 1","\"schema\": 1,\"schema\": 1"),data.Replace("\"schema\": 1","\"schema\": 2"),
            data.Replace("\"schema\": 1","\"schema\": 1,\"path\":\"C:/bad.exe\""),data.Replace("\"schema\": 1","\"schema\": 1,\"execute\":true"),
            data.Replace("\"schema\": 1","\"schema\": 1,\"url\":\"https://example.invalid\""),data.Replace("\"schema\": 1","\"schema\": 1,\"consent\":true"),
            data.Replace("\"Notepad\"","{\"action\":\"Notepad\",\"args\":\"bad\"}"),data.Replace("\"Notepad\"","null"),new string('x',4097),"{}","null","\ud800"})
            Check(LocalWorkflow.ImportText(bad) is null,"invalid exchange accepted");
    }
    private static WorkflowObservation Ok(Guid revision,bool? power=null)=>new(true,revision,Before,true,power);
    private static void Review()
    {
        var clock=new Clock();var rev=Guid.NewGuid();var recipe=Make(WorkflowStep.Notepad);var run=new WorkflowRun(recipe,rev,Before,clock);
        Check(run.ReviewValid(Ok(rev))&&!run.Begin(false,Ok(rev))&&run.State==WorkflowState.Cancelled&&!run.Begin(true,Ok(rev)),"decline/replay");
        run=new(recipe,rev,Before,clock);clock.Step(60);Check(!run.Begin(true,Ok(rev))&&run.State==WorkflowState.Expired,"review TTL exclusive");
        run=new(recipe,rev,Before,clock);Check(run.ReviewValid(Ok(rev)),"valid review");clock.Step(-1);Check(!run.Begin(true,Ok(rev))&&run.State==WorkflowState.Expired,"monotonic reversal");
        run=new(recipe,rev,Before,clock);Check(!run.Begin(true,Ok(Guid.NewGuid()))&&run.State==WorkflowState.Conflict,"catalog revision drift");
        run=new(recipe,rev,Before,clock);Check(!run.Begin(true,Ok(rev) with {Current=Before with {Accent="#123456"}})&&run.State==WorkflowState.Conflict,"baseline drift");
        run=new(recipe,rev,Before,clock);Check(!run.Begin(true,Ok(rev) with {ProfileUnchanged=false})&&run.State==WorkflowState.Conflict,"external profile drift");
        run=new(recipe,rev,Before,clock);Check(!run.Begin(true,Ok(rev) with {Permitted=false})&&run.State==WorkflowState.Cancelled,"lifecycle drift");
    }
    private static void Boundaries()
    {
        var clock=new Clock();var rev=Guid.NewGuid();var recipe=LocalWorkflow.Create("Work",WorkflowPower.Ac,[WorkflowStep.Wait3,WorkflowStep.Notepad])!;
        var run=new WorkflowRun(recipe,rev,Before,clock);Check(!run.Begin(true,Ok(rev,null))&&run.State==WorkflowState.Unavailable,"unknown battery is not AC");
        run=new(recipe,rev,Before,clock);Check(!run.Begin(true,Ok(rev,true))&&run.State==WorkflowState.ConditionBlocked,"condition mismatch");
        foreach(var observed in new[]{Ok(rev,true),Ok(rev,null),Ok(rev,false) with {Permitted=false},Ok(rev,false) with {ProfileUnchanged=false},Ok(Guid.NewGuid(),false)})
        {
            run=new(recipe,rev,Before,clock);Check(run.Begin(true,Ok(rev,false))&&run.CanStep(Ok(rev,false)),"start condition");
            clock.Step(3);Check(!run.CanStep(observed)&&run.NextIndex==0&&!run.Advance(0,WorkflowStepResult.Completed),"boundary after wait did not revoke");
        }
        run=new(recipe,rev,Before,clock);Check(run.Begin(true,Ok(rev,false)),"valid run");clock.Step(30);
        Check(!run.CanStep(Ok(rev,false))&&run.State==WorkflowState.Expired,"run TTL exclusive");
        run=new(recipe,rev,Before,clock);Check(run.Begin(true,Ok(rev,false)),"valid cancellable run");run.Cancel();
        Check(!run.CanStep(Ok(rev,false))&&!run.Begin(true,Ok(rev,false)),"cancel retried");
    }
    private static void Results()
    {
        var rev=Guid.NewGuid();var clock=new Clock();var run=new WorkflowRun(Make(WorkflowStep.Notepad,WorkflowStep.PreviewNight),rev,Before,clock);
        Check(run.Begin(true,Ok(rev))&&run.CanStep(Ok(rev))&&!run.Begin(true,Ok(rev)),"only one consumption");
        Check(!run.Advance(1,WorkflowStepResult.Completed)&&run.NextIndex==0,"skipped step");
        Check(run.Advance(0,WorkflowStepResult.LaunchRequested)&&run.NextIndex==1&&!run.Advance(0,WorkflowStepResult.LaunchRequested),"launch request not replayed");
        Check(run.CanStep(Ok(rev))&&run.Advance(1,WorkflowStepResult.Completed)&&run.State==WorkflowState.Completed&&!run.CanStep(Ok(rev)),"actual bounded completion");
        run=new(Make(WorkflowStep.Notepad),rev,Before,clock);Check(run.Begin(true,Ok(rev))&&!run.Advance(0,WorkflowStepResult.Completed)&&run.State==WorkflowState.Failed,"launch falsely reported completed");
        run=new(Make(WorkflowStep.Overview),rev,Before,clock);Check(run.Begin(true,Ok(rev))&&!run.Advance(0,WorkflowStepResult.LaunchRequested)&&run.State==WorkflowState.Failed,"wrong step receipt accepted");
    }
}
