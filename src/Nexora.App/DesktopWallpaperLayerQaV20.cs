using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

// Explicit operator-only isolated QA entrypoint. Default and hosted smoke routes do not
// call this. No window/desktop capture, script execution or access to a caller-supplied path.
internal static class DesktopWallpaperLayerQaV20
{
    internal static int Run(bool prepare)
    {
        if (DesktopQaProfileV19.Profile is not { } profile) return 2;
        try
        {
            using var receipt = new FileStream(Path.Combine(profile, prepare ? "v20-wallpaper-layer-prepare.json" :
                "v20-wallpaper-layer-readonly.json"), FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            string mode = prepare ? "consented_classic_explorer_request" : "read_only";
            var before = default(DesktopWallpaperLayer.Observation?);
            var after = default(DesktopWallpaperLayer.Observation?);
            bool requestSent = false;
            int win32Error = 0;
            bool? initialBackdropUnchanged = null;
            int Finish(string result, int exit)
            {
                JsonSerializer.Serialize(receipt, new
                {
                    schema = 1, mode, result, requestSent, win32Error, windowsBuild = Environment.OSVersion.Version.Build,
                    targetScope = "sole_verified_nonprimary", before = before?.Evidence, after = after?.Evidence,
                    initialBackdropUnchanged, playerStarted = false, windowPixelsCaptured = false, windowsWallpaperWritten = false
                });
                receipt.Flush(true);
                return exit;
            }

            try
            {
                var screen = Secondary();
                if (screen is null) return Finish("secondary_unavailable", prepare ? 3 : 0);
                before = DesktopWallpaperLayer.Observe(IntPtr.Zero, screen.DeviceName);
                if (!prepare) return Finish("observed", 0);
                if (before.Value.State == WallpaperLayerState.Ready)
                { after = before; return Finish("ready_existing", 0); }
                var expected = DesktopLayerPreparation.ConfirmableShell(screen.DeviceName, before.Value);
                if (expected is null) return Finish("request_refused", 3);

                // Do not request session-wide shell work for arbitrary or changed media.
                var store = new DesktopWallpaperSelectionStore(profile);
                var choice = store.Load();
                if (!SameSelection(choice) || choice is null) return Finish("synthetic_fixture_not_bound", 3);
                using var pins = DesktopVideoDirectoryPins.Acquire(profile, choice.VideoHash);
                using var video = store.OpenImportedAsync(choice, default).GetAwaiter().GetResult();
                if (video.Length != 2787255) return Finish("synthetic_fixture_not_bound", 3);

                // Preflight both static assignments because the shell request concerns
                // the session. Paths/identities/metadata are never serialized or exported.
                var reader = new WallpaperTargetReader(allowMultiple:true);
                var primary = Forms.Screen.PrimaryScreen;
                if (primary is null) return Finish("original_backdrop_unavailable", 3);
                var originalPrimary = reader.CaptureLiveBackdrop(primary.Bounds);
                var originalSecondary = reader.CaptureLiveBackdrop(screen.Bounds);
                if (originalPrimary is null || originalSecondary is null)
                    return Finish("original_backdrop_unavailable", 3);

                bool SameSelection(DesktopWallpaperSelection? current) =>
                    current is { VideoHash: DesktopWallpaperFixtureV19.FixtureHash } &&
                    current.Display == screen.DeviceName && current.TargetToken == expected.DisplayToken;
                bool Bound()
                {
                    var current = Secondary();
                    return current?.DeviceName == expected.Display && current.Bounds == expected.Bounds &&
                        Forms.Screen.PrimaryScreen?.Bounds == primary.Bounds && store.Load() == choice;
                }

                using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(6));
                var outcome = DesktopLayerPreparation.RequestOnce(expected, budget.Token, Bound);
                before = outcome.Before;
                after = outcome.After;
                requestSent = outcome.RequestSent;
                win32Error = outcome.Win32Error;
                if (requestSent)
                {
                    // A change never gets overwritten by QA; stop rather than "restore"
                    // another user's concurrent assignment. Unsure is not success.
                    try
                    {
                        initialBackdropUnchanged = SameBackdrop(originalPrimary, reader.CaptureLiveBackdrop(primary.Bounds)) &&
                            SameBackdrop(originalSecondary, reader.CaptureLiveBackdrop(screen.Bounds));
                    }
                    catch (Exception ex) when (DesktopLayerPreparation.Expected(ex)) { initialBackdropUnchanged = null; }
                    if (initialBackdropUnchanged != true) return Finish("backdrop_not_verified_after_request", 3);
                }
                return Finish(outcome.Result, outcome.Ready ? 0 : 3);
            }
            catch (Exception ex) when (DesktopLayerPreparation.Expected(ex) || ex is OperationCanceledException or JsonException)
            { return Finish("operation_blocked", 3); }
        }
        catch (Exception ex) when (DesktopLayerPreparation.Expected(ex)) { return 2; }
    }

    private static Forms.Screen? Secondary()
    {
        var screens = Forms.Screen.AllScreens;
        return screens.Count(x => x.Primary) == 1 && screens.Count(x => !x.Primary) == 1
            ? screens.Single(x => !x.Primary) : null;
    }

    private static bool SameBackdrop(WallpaperTargetReader.LiveBackdrop before, WallpaperTargetReader.LiveBackdrop? after) =>
        after is not null && before.Topology.SequenceEqual(after.Topology) && before.Image.SameSnapshot(after.Image);
}
