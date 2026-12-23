using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

// Called only after TryBind verified/held the entire unique, marked, disposable QA profile.
// This stage does not prepare Explorer, set a wallpaper, launch a player, or inspect a screen.
internal static class DesktopWallpaperFixtureV19
{
    internal const string FixtureHash = "9FF82C912B22F7C610061ED32C5FA0DE33E993EB30DA6654A8FD13675348148F";
    internal static int Prepare(string profileRoot, Func<string, string, bool> prepareWidgets)
    {
        try
        {
            var screens = Forms.Screen.AllScreens;
            if (screens.Count(s => s.Primary) != 1 || screens.Count(s => !s.Primary) != 1) return 3;
            var secondary = screens.Single(s => !s.Primary);
            string? token = DesktopWorkerWallpaper.DisplayToken(secondary.DeviceName);
            if (token is null) return 3;
            string source = Path.Combine(profileRoot, "v19-synthetic.mp4");
            using var guard = Mp4PreviewProbe.OpenVerified(source, requireFinalPath: true);
            if (guard.Length != 2787255 || Convert.ToHexString(SHA256.HashData(guard)) != FixtureHash) return 4;
            var media = Mp4PreviewProbe.Inspect(guard);
            if (media.Width != 1280 || media.Height != 720 || media.Seconds is < 7.95 or > 8.05) return 4;
            var store = new DesktopWallpaperSelectionStore(profileRoot);
            var choice = new DesktopWallpaperSelection(secondary.DeviceName, token, FixtureHash, true, 30, Quality: WallpaperQuality.Balanced);
            if (File.Exists(Path.Combine(profileRoot, DesktopWallpaperSelectionStore.FileName)) ||
                Directory.Exists(Path.Combine(profileRoot, "video-library-v1"))) return 5;
            // Do not deploy a preconstructed library. The normal user import verifies structure and
            // creates a content-addressed, local copy. Reopening also verifies actual copy contents.
            _ = new WallpaperProjects(profileRoot).ImportVideo(source, CancellationToken.None);
            using var verified = store.OpenImportedAsync(choice, default).GetAwaiter().GetResult();
            if (verified.Length != guard.Length || DesktopWorkerWallpaper.DisplayToken(secondary.DeviceName) != token ||
                !Forms.Screen.AllScreens.Any(s => !s.Primary && s.DeviceName == secondary.DeviceName)) return 3;
            store.SaveNew(choice);
            if (store.Load() != choice || !prepareWidgets(profileRoot, secondary.DeviceName)) return 5;
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException or
            InvalidDataException or ArgumentException or NotSupportedException or System.Text.Json.JsonException or
            System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException) { return 6; }
    }
}
