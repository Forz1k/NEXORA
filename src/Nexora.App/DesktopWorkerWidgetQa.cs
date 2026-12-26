using System;
using Nexora.Core;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Nexora.App;

internal static class DesktopWorkerWidgetQa
{
    internal static void Verify(Window surface, string qaRoot)
    {
        string root = Path.Combine(qaRoot, "v19-owned-widget-fixture");
        if (Directory.Exists(root)) throw new InvalidOperationException("Fixture directory already exists.");
        Directory.CreateDirectory(root);
        var display = Forms.Screen.FromHandle(new WindowInteropHelper(surface).Handle).DeviceName;
        DesktopWidgetPlacement[] rows = [new("clock", display, 0, 0, 80, true),
            new("cpu", display, 25, 30), new("ram", display, 50, 0), new("gpu", display, 75, 0),
            new("vram", display, 25, 60), new("network", display, 50, 60)];
        string layout = Path.Combine(root, DesktopWorkerWidgetSettings.Layout);
        string marker = Path.Combine(root, DesktopWorkerWidgetSettings.Marker);
        int creates = 0;
        DesktopWidgetHost? lastHost = null;
        try
        {
            using var worker = new DesktopWorkerWidgets(root, (positions, retired) =>
            {
                creates++;
                return lastHost = DesktopWidgetHost.CreateOwnedQaHost(surface, positions, retired);
            });
            if (!DesktopWidgetHost.QaLayoutKinds(rows) ||
                DesktopWidgetHost.QaLayoutKinds([.. rows.Take(4)]) ||
                DesktopWidgetHost.QaLayoutKinds([.. rows.Take(5), new("notes", display, 50, 60)]) ||
                DesktopWidgetHost.QaLayoutKinds([.. rows.Take(5), new("network", "other", 50, 60)]))
                throw new InvalidOperationException("Physical scope incorrectly accepted a private or mixed board.");
            var bytes = JsonSerializer.SerializeToUtf8Bytes(rows);
            File.WriteAllBytes(layout, bytes);
            if (worker.ApplyConfigured() || creates != 0) throw new InvalidOperationException("Legacy layout auto-enabled.");
            DesktopWorkerWidgetSettings.Save(root, bytes);
            if (!DesktopWorkerWidgetSettings.TryRead(root).SequenceEqual(rows) || !worker.ApplyConfigured() ||
                lastHost?.VerifiedChildren() != 6 || creates != 1 || worker.Count != 6)
                throw new InvalidOperationException("Six owned children or configuration did not verify.");
            if (!worker.ApplyConfigured() || creates != 1) throw new InvalidOperationException("Reload duplicated windows.");
            worker.SetGaming(true); worker.SetHeld(true); worker.SetGaming(false);
            if (worker.Count != 0 || !worker.HasConfiguration || worker.ApplyConfigured() || !worker.HasConfiguration || lastHost?.VerifiedChildren() != 0 || creates != 1)
                throw new InvalidOperationException("A still-held app kept a child or resumed it early.");
            worker.SetHeld(false);
            if (!worker.Attached || lastHost?.VerifiedChildren() != 6 || creates != 2)
                throw new InvalidOperationException("Final release did not restore the board.");
            var combined = new DesktopRuntimeHoldsV20(worker.SetHeld);
            combined.SetSuspended(true);
            combined.Batch(() => { combined.SetSuspended(false); combined.SetGaming(true); });
            if (worker.Attached || lastHost?.VerifiedChildren() != 0 || !worker.HasConfiguration || creates != 2)
                throw new InvalidOperationException("Trading suspension for gaming flashed a real widget renderer.");
            combined.SetGaming(false);
            if (!worker.Attached || lastHost?.VerifiedChildren() != 6 || creates != 3)
                throw new InvalidOperationException("Final combined release did not restore exactly one widget board.");
            File.WriteAllText(layout, "[]");
            if (worker.ApplyConfigured() || lastHost?.VerifiedChildren() != 0 || creates != 3)
                throw new InvalidOperationException("Altered layout accepted or old children retained.");
            File.WriteAllBytes(layout, bytes);
            File.WriteAllText(marker, new string('x', 300));
            if (worker.ApplyConfigured() || creates != 3) throw new InvalidOperationException("Oversized marker accepted.");
            DesktopWorkerWidgetSettings.Save(root, bytes);
            worker.SetGaming(true);
            DesktopWorkerWidgetSettings.Save(root, null);
            worker.SetGaming(false);
            if (worker.Attached || creates != 3 || !File.ReadAllBytes(layout).SequenceEqual(bytes))
                throw new InvalidOperationException("Revoked board resumed or lost settings.");
            // New kind is admitted by the normal declarative board, but the prior physical
            // QA allowlist remains unchanged. This test has its own synthetic parent only.
            DesktopWidgetPlacement[] powerRows = [.. rows.Take(5), new("power", display, 50, 60)];
            if (DesktopWidgetHost.QaLayoutKinds(powerRows))
                throw new InvalidOperationException("Existing physical consent unexpectedly widened to power widgets.");
            var powerBytes = JsonSerializer.SerializeToUtf8Bytes(powerRows);
            File.WriteAllBytes(layout, powerBytes);
            if (worker.ApplyConfigured() || creates != 3)
                throw new InvalidOperationException("New kind auto-enabled without the exact layout marker.");
            DesktopWorkerWidgetSettings.Save(root, powerBytes);
            if (!DesktopWorkerWidgetSettings.TryRead(root).SequenceEqual(powerRows) || !worker.ApplyConfigured() ||
                lastHost?.VerifiedChildren() != powerRows.Length || creates != 4)
                throw new InvalidOperationException("Power card did not reach the shared independent worker renderer.");
            worker.SetGaming(true);
            if (worker.Attached || lastHost?.VerifiedChildren() != 0)
                throw new InvalidOperationException("Gaming hold retained power widgets.");
            worker.SetGaming(false);
            if (!worker.Attached || lastHost?.VerifiedChildren() != powerRows.Length || creates != 5)
                throw new InvalidOperationException("Gaming release did not recover exactly the power board.");
        }
        finally
        {
            // Fixed new fixture only, no recursive deletion.
            File.Delete(marker); File.Delete(layout); Directory.Delete(root);
        }
        var (before,after) = DesktopWidgetHost.VerifyStableCost(surface,display);
        using var output = new FileStream(Path.Combine(qaRoot,"v20-widget-cost-hosted.json"),FileMode.CreateNew,FileAccess.Write);
        JsonSerializer.Serialize(output,new { schema="nexora.widget-cost.v20", mode="hosted-owned-hwnd",
            measuredUtc=DateTime.UtcNow, before, after, physical=false, details="25 explicit stable observations; not a duration/power benchmark" });
    }
}
