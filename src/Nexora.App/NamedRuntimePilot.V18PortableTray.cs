using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Nexora.App;

internal static partial class NamedRuntimePilot
{
    private static readonly string? PortableRuntimeHash = typeof(NamedRuntimePilot).Assembly
        .GetCustomAttributes<AssemblyMetadataAttribute>().SingleOrDefault(x => x.Key == "NexoraPortableRuntimeSha256")?.Value;

    internal static async Task<int> QaV18AppLocalReopen()
    {
        if (!IsPackaged || PortableRuntimeHash is not { Length: 64 }) return 2;
        using var verified = new VerifiedHost();
        using var host = verified.StartExact(Guid.NewGuid().ToString("N"), "--owned-v18-app-local-reopen", CurrentStudioIdentity());
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
            await host.WaitForExitAsync(timeout.Token);
            if (host.ExitCode != 0)
            {
                Console.Error.WriteLine(FormattableString.Invariant($"NEXORA local-tray owned exit: {host.ExitCode}"));
                return 1;
            }
            var observerProof = await QaV19OwnedGameObservation(verified);
            var crashProof = await QaV20OwnedDesktopHostCrash(verified);
            Console.WriteLine("NEXORA V18 proof: native owned launcher reopened the exact local CLR without inherited overrides.");
            if (observerProof is not null) Console.WriteLine(observerProof);
            Console.WriteLine("NEXORA V20 desktop control: ACK 64/128/1000; STOP; EOF; owned worker/job failure; malformed frame rejected.");
            if (crashProof is not null) Console.WriteLine(crashProof);
            return 0;
        }
        finally { StopOwnedFixture(host); }
    }

    internal static int QaV18AppLocalChild()
    {
        if (PortableRuntimeHash is not { Length: 64 }
            || Environment.GetEnvironmentVariables().Keys.Cast<string>().Any(name =>
                new[] { "DOTNET_", "COREHOST_", "COMPLUS_", "CORECLR_", "COR_" }
                    .Any(prefix => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))) return 2;
        var app = Path.GetFullPath(AppContext.BaseDirectory);
        using var self = Process.GetCurrentProcess();
        // Confirm the managed entry point is actually executing through the pinned Windows CLR,
        // not an arbitrary machine installation. No profile, desktop UI or system changes.
        foreach (var name in new[] { "hostfxr.dll", "coreclr.dll" })
        {
            string target = Path.Combine(app, name);
            if (!self.Modules.Cast<ProcessModule>().Any(m =>
                string.Equals(m.FileName, target, StringComparison.OrdinalIgnoreCase))) return 1;
        }
        return 0;
    }
}
