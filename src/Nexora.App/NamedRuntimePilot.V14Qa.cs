using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Nexora.App;

// Explicit staged QA only. Neither this lifecycle nor its transcript is a
// normal Studio/profile launch, a tray test, or a startup-registration path.
internal static partial class NamedRuntimePilot
{
    internal static async Task<int> QaV14HeadlessPhase(string[] args)
    {
        if (!IsPackaged || args.Length < 3 || !ValidTicket(args[2]) || args[2] == StudioTicket) return 2;
        string phase = args[1];
        bool starts = args is [_, "start", _];
        uint expectedPid = 0;
        long expectedCreation = 0;
        if (!starts && (args.Length != 5 || phase is not ("observe" or "stop") ||
            !uint.TryParse(args[3], NumberStyles.None, CultureInfo.InvariantCulture, out expectedPid) || expectedPid == 0 ||
            !long.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out expectedCreation) || expectedCreation <= 0))
            return 2;

        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(22));
        using var scoped = new VerifiedHost();
        using var self = Process.GetCurrentProcess();
        string ticket = args[2];
        if (starts)
        {
            using var unexpected = Channel.Open(scoped, ticket);
            if (unexpected is not null) throw new InvalidDataException("Owned V14 fixture endpoint already exists.");
            using var child = scoped.Start(ticket, v14Headless: true);
            bool retainForObserve = false;
            try
            {
                long creation = child.StartTime.ToUniversalTime().ToFileTimeUtc();
                using (var pipe = await WaitConnect(scoped, ticket, limit.Token).ConfigureAwait(false))
                {
                    if (pipe.Pid != (uint)child.Id || pipe.CreationFileTime() != creation)
                        throw new InvalidDataException("V14 fixture was not connected to its owned Host generation.");
                    var snapshot = await Snapshot(pipe, limit.Token).ConfigureAwait(false);
                    RequireMeasuredHost(snapshot);
                    PrintV14HeadlessPhase(phase, self, pipe.Pid, creation, snapshot, false);
                }
                retainForObserve = true;
                return 0;
            }
            finally { if (!retainForObserve) StopOwnedFixture(child); }
        }

        bool stops = phase == "stop";
        using (var pipe = await WaitConnect(scoped, ticket, limit.Token, waitable: stops).ConfigureAwait(false))
        {
            if (pipe.Pid != expectedPid || pipe.CreationFileTime() != expectedCreation)
                throw new InvalidDataException("V14 fixture refused another Host generation.");
            var snapshot = await Snapshot(pipe, limit.Token).ConfigureAwait(false);
            RequireMeasuredHost(snapshot);
            if (stops) await pipe.ShutdownAndWait(limit.Token).ConfigureAwait(false);
            PrintV14HeadlessPhase(phase, self, expectedPid, expectedCreation, snapshot, stops);
            return 0;
        }
    }

    private static void PrintV14HeadlessPhase(string phase, Process self, uint pid, long creation, ulong[] sample, bool exitVerified)
    {
        Console.WriteLine(JsonSerializer.Serialize(new
        {
            schema = "nexora.named-v14-headless-phase.v1",
            phase, wpf_pid = self.Id,
            wpf_created_filetime = self.StartTime.ToUniversalTime().ToFileTimeUtc().ToString(CultureInfo.InvariantCulture),
            host_pid = pid,
            host_created_filetime = creation.ToString(CultureInfo.InvariantCulture),
            monotonic_100ns = sample[1].ToString(CultureInfo.InvariantCulture),
            host_working_set_bytes = sample[9],
            host_exit_verified = exitVerified
        }));
    }
}
