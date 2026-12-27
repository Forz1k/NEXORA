using System.Reflection;

namespace Nexora.Connect;

// Normal Connect builds contain no WPF preview implementation. This narrow
// factory authorizes only the separately marked hosted synthetic package.
internal abstract class HostedPreviewPresenter
{
#if NEXORA_CONNECT_HOSTED_PREVIEW
    internal static bool IsLabBuild=>true;
#else
    internal static bool IsLabBuild=>false;
#endif
    internal static HostedPreviewPresenter? CreateHosted(string[] args,bool hosted)
    {
#if NEXORA_CONNECT_HOSTED_PREVIEW
        if(!hosted||!OperatingSystem.IsWindowsVersionAtLeast(10,0,19045)||
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture!=System.Runtime.InteropServices.Architecture.X64||
            Environment.GetEnvironmentVariable("NEXORA_CONNECT_PREVIEW_HOSTED")!="1"||
            !Console.IsInputRedirected||!Console.IsOutputRedirected||!Console.IsErrorRedirected||
            args is not ["--tls-loopback",_,_,_,_,"--synthetic-fixture-stdin","--synthetic-preview-lab"]||
            Assembly.GetEntryAssembly() is not {} entry||entry.GetName().Name!="Nexora.Connect"||
            entry.GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(x=>x.Key=="NexoraConnectHostedPreview")?.Value!="v49")
            return null;
        return new WpfPreviewPresenter();
#else
        return null;
#endif
    }
    internal abstract Task<bool> OpenAsync(Pairing state,PreviewRequests.Permit permit,Func<bool> eligible,CancellationToken token);
    internal abstract Task<bool> StopAsync();
}
