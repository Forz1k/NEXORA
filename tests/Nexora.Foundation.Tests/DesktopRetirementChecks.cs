using Nexora.Core;

internal static class DesktopRetirementChecks
{
    internal static async Task Verify()
    {
        foreach (bool openingFirst in new[] {true, false})
        {
            var a = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var b = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int releases = 0;
            var drain = DesktopSessionRetirement.Drain(a.Task,b.Task,default,()=>Interlocked.Increment(ref releases));
            (openingFirst ? a : b).SetResult();
            try { await drain.WaitAsync(TimeSpan.Zero); throw new Exception("Premature stop ACK."); }
            catch (TimeoutException) { }
            if (Volatile.Read(ref releases) != 0) throw new Exception("Released in-use file pins.");
            (openingFirst ? b : a).SetResult();
            await drain.WaitAsync(TimeSpan.FromSeconds(2));
            if (releases != 1) throw new Exception("File pins not released once.");
        }
        var stop = new CancellationToken(true);
        await DesktopSessionRetirement.Drain(Task.CompletedTask,Task.FromCanceled(stop),stop,()=>{});
        foreach (bool failedOpening in new[]{true,false})
        {
            int releases=0;
            var failure = Task.FromException(new IOException("fixture"));
            try
            {
                await DesktopSessionRetirement.Drain(failedOpening ? failure : Task.CompletedTask,
                    failedOpening ? Task.CompletedTask : failure,stop,()=>releases++);
                throw new Exception("Fault was accepted as stop.");
            } catch(IOException) when(releases==1) { }
        }
        try
        {
            await DesktopSessionRetirement.Drain(Task.CompletedTask,Task.FromCanceled(stop),default,()=>{});
            throw new Exception("Unexpected decoder cancellation accepted.");
        } catch(OperationCanceledException) { }
        try
        {
            await DesktopSessionRetirement.Drain(Task.CompletedTask,Task.CompletedTask,default,()=>throw new IOException("fixture"));
            throw new Exception("Failed resource release accepted.");
        } catch(IOException) { }
    }
}
