#if NEXORA_PM_WATCH_QA
using System;
using System.Threading;
using System.Threading.Tasks;
using Nexora.Core;
namespace Nexora.App;
internal static partial class PresentMonGameCapture
{
    internal static async Task<(string Status,StreamFrameTotals? Totals)> StreamHostedLease(string executable,GameProcessGeneration gen,
        Action<StreamFrameView?> publish,CancellationToken cancel,Action<string,int>? acquired=null){
        var r=await ProfileStream(executable,gen,null,publish,cancel,acquired:acquired).ConfigureAwait(false);return(r.Status,r.Totals);
    }
}
#endif
