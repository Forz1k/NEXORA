using System;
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
            File.WriteAllText(layout, "[]");
            if (worker.ApplyConfigured() || lastHost?.VerifiedChildren() != 0 || creates != 2)
                throw new InvalidOperationException("Altered layout accepted or old children retained.");
            File.WriteAllBytes(layout, bytes);
            File.WriteAllText(marker, new string('x', 300));
            if (worker.ApplyConfigured() || creates != 2) throw new InvalidOperationException("Oversized marker accepted.");
            DesktopWorkerWidgetSettings.Save(root, bytes);
            worker.SetGaming(true);
            DesktopWorkerWidgetSettings.Save(root, null);
            worker.SetGaming(false);
            if (worker.Attached || creates != 2 || !File.ReadAllBytes(layout).SequenceEqual(bytes))
                throw new InvalidOperationException("Revoked board resumed or lost settings.");
        }
        finally
        {
            // Fixed new fixture only, no recursive deletion.
            File.Delete(marker); File.Delete(layout); Directory.Delete(root);
        }
    }
}
