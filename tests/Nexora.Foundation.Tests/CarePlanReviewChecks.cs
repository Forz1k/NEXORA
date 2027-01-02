using Nexora.Core;

internal static class CarePlanReviewChecks
{
    private static void Require(bool ok,string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Run(string _)
    {
        PreviewCleanup.PreviewItem[] files = [new("A / item",10),new("B / item",20),new("C / zero",0)];
        var full=CarePlanReview.Evaluate(files,3,30,[]);
        Require(full is {Total:3,TotalBytes:30,Remaining:3,RemainingBytes:30},"whole plan");
        Require(CarePlanReview.Evaluate(files,3,30,["B / item","C / zero"]) is
            {Excluded:2,ExcludedBytes:20,Remaining:1,RemainingBytes:10},"exact exclusion count/bytes including zero");
        Require(CarePlanReview.Evaluate(files,3,30,files.Select(x=>x.Id).ToArray()) is
            {Remaining:0,RemainingBytes:0},"all excluded");
        Require(CarePlanReview.Evaluate([],0,0,[]) is {Remaining:0},"empty plan");
        Require(CarePlanReview.Evaluate(files,3,30,["b / item"])==null,"case mismatch exclusion");
        Require(CarePlanReview.Evaluate(files,3,30,["B / item","B / item"])==null,"duplicate exclusion");
        Require(CarePlanReview.Evaluate(files,3,30,["other"])==null,"unknown exclusion");
        Require(CarePlanReview.Evaluate(files,2,30,[])==null &&
            CarePlanReview.Evaluate(files,3,31,[])==null,"mismatched plan metadata");
        Require(CarePlanReview.Evaluate([new("A",1),new("a",2)],2,3,[])==null,"ambiguous case-insensitive key");
        Require(CarePlanReview.Evaluate([new("A",1),new("A",2)],2,3,[])==null,"duplicate key");
        Require(CarePlanReview.Evaluate([new("A",-1)],1,0,[])==null,"negative size");
        Require(CarePlanReview.Evaluate([new("A",long.MaxValue),new("B",1)],2,long.MaxValue,[])==null,"overflow");
        Require(CarePlanReview.Evaluate([new("",0)],1,0,[])==null,"empty identity");
        Require(CarePlanReview.Evaluate([],CarePlanReview.Limit+1,0,[])==null,"bound");
    }

    internal static void RunApproval(string _)
    {
        object first=new(), second=new();
        var issued=TimeSpan.FromSeconds(10);
        var grant=new CareReviewApproval(first,["A","B"],issued);
        Require(grant.Matches(first,["B","A"],issued),"exact order-independent keys");
        Require(!grant.Matches(second,["A","B"],issued),"different plan even with same keys");
        Require(!grant.Matches(first,["A","C"],issued),"changed exclusions even with same count");
        Require(!grant.Matches(first,["A","A"],issued),"duplicate keys");
        Require(!grant.Matches(first,["a","B"],issued),"case exact");
        Require(!grant.Matches(first,["A","B"],issued-TimeSpan.FromTicks(1)),"clock reversal");
        Require(grant.Matches(first,["A","B"],issued+CarePlanReview.ApprovalLifetime-TimeSpan.FromTicks(1)) &&
            !grant.Matches(first,["A","B"],issued+CarePlanReview.ApprovalLifetime),"expiry boundary");
        Require(grant.TryTake(first,["A","B"],issued) && !grant.TryTake(first,["A","B"],issued),"one-shot");
        var wrong=new CareReviewApproval(first,[],issued);
        Require(!wrong.TryTake(second,[],issued) && !wrong.TryTake(first,[],issued),"failed attempt consumed");
    }
}
