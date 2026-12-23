namespace Nexora.Core;

// A bounded caller may time out without cancelling this drain: the pins must
// remain held until both the opening continuation and the decoder are terminal.
internal static class DesktopSessionRetirement
{
    internal static async Task Drain(Task startup, Task decoder, CancellationToken stop, Action releasePins)
    {
        try
        {
            try { await Task.WhenAll(startup, decoder).ConfigureAwait(false); }
            catch (OperationCanceledException) when (startup.IsCompletedSuccessfully && decoder.IsCanceled && stop.IsCancellationRequested) { }
        }
        finally { releasePins(); }
    }
}
