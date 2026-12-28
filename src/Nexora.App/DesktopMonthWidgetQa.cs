using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

// Owned synthetic surfaces only. The product worker/configuration/scheduler and WPF
// elements are real; the wall clock and monotonic clock are explicit test fixtures.
internal static class DesktopMonthWidgetQa
{
    internal static async Task VerifyWorker(Window surface, string qaRoot)
    {
        string root = Path.Combine(qaRoot, "v28-month-worker-fixture");
        if (Directory.Exists(root)) throw new InvalidOperationException("Fixture directory already exists.");
        Directory.CreateDirectory(root);
        var display = Forms.Screen.FromHandle(new WindowInteropHelper(surface).Handle).DeviceName;
        DesktopWidgetPlacement[] rows = [new("month", display, 0, 0, 80),
            new("month", display, 100, 100, 125, Slot: 1, Panel: 1, Font: 2)];
        string layout = Path.Combine(root, DesktopWorkerWidgetSettings.Layout);
        string marker = Path.Combine(root, DesktopWorkerWidgetSettings.Marker);
        DateTime wall = new(2024, 2, 29, 23, 59, 59);
        long tick = 1000;
        int creates = 0;
        DesktopWidgetHost? renderer = null;
        DesktopWidgetCostSnapshot before, stable, rollover;
        double midnightDelay, quietDelay;
        IntPtr[] finalHandles;
        try
        {
            using (var worker = new DesktopWorkerWidgets(root, (positions, retired) =>
            {
                creates++;
                return renderer = DesktopWidgetHost.CreateOwnedQaHost(surface, positions, retired, () => wall, () => tick);
            }))
            {
                // A five-card valid mixed board still cannot widen the older physical scope.
                DesktopWidgetPlacement[] mixed = [new("clock", display, 0, 0), new("cpu", display, 0, 20),
                    new("ram", display, 0, 40), new("gpu", display, 0, 60), new("month", display, 0, 80)];
                if (!DesktopWidgetLayout.IsValid(mixed) || DesktopWidgetHost.QaLayoutKinds(mixed))
                    throw new InvalidOperationException("New month kind widened the existing physical QA allowlist.");
                var bytes = JsonSerializer.SerializeToUtf8Bytes(rows);
                File.WriteAllBytes(layout, bytes);
                if (worker.ApplyConfigured() || creates != 0) throw new InvalidOperationException("Layout was enabled without consent marker.");
                DesktopWorkerWidgetSettings.Save(root, bytes);
                var markerBytes = File.ReadAllBytes(marker);
                if (!DesktopWorkerWidgetSettings.TryRead(root).SequenceEqual(rows) || !worker.ApplyConfigured() ||
                    renderer is null || creates != 1 || worker.Count != 2)
                    throw new InvalidOperationException("Exact saved month configuration did not reach owned worker.");
                await surface.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                midnightDelay = renderer.VerifyOwnedMonthCards(surface, DateOnly.FromDateTime(wall), 2);
                if (midnightDelay != 1000) throw new InvalidOperationException("Month-only board missed its midnight boundary.");
                if (!worker.ApplyConfigured() || creates != 1) throw new InvalidOperationException("Reload duplicated month windows.");
                before = renderer.ReadCost();
                for (int i = 0; i < 5; i++) renderer.TickOwnedMonthQa(surface);
                stable = renderer.ReadCost();
                if (stable.LabelWrites != before.LabelWrites || stable.WorkAreaReads != before.WorkAreaReads ||
                    stable.Ticks - before.Ticks != 5 || stable.SharedSystemRequests != 0 ||
                    stable.GpuRequests != 0 || stable.NetworkRequests != 0)
                    throw new InvalidOperationException("Unchanged month generated extra writes, geometry or sensors.");
                wall = new DateTime(2024, 3, 1, 0, 0, 0); tick += 1000;
                renderer.TickOwnedMonthQa(surface);
                quietDelay = renderer.VerifyOwnedMonthCards(surface, DateOnly.FromDateTime(wall), 2);
                rollover = renderer.ReadCost();
                if (quietDelay <= 1000 || quietDelay > DesktopWidgetTickPolicy.QuietMs ||
                    rollover.LabelWrites <= stable.LabelWrites || rollover.SharedSystemRequests != 0 ||
                    rollover.GpuRequests != 0 || rollover.NetworkRequests != 0)
                    throw new InvalidOperationException("Date rollover or quiet month-only cadence failed.");
                // A manual clock jump should replace the displayed date at the normal check.
                wall = new DateTime(2024, 12, 31, 10, 0, 0); tick += 5000;
                renderer.TickOwnedMonthQa(surface);
                renderer.VerifyOwnedMonthCards(surface, DateOnly.FromDateTime(wall), 2);
                var previous = renderer;
                var oldHandles = previous.ReadOwnedMonthHandles(surface);
                worker.SetGaming(true); worker.SetHeld(true); worker.SetGaming(false);
                if (worker.Attached || !worker.HasConfiguration || previous.VerifiedChildren() != 0 ||
                    !DesktopWidgetHost.OwnedMonthHandlesGone(oldHandles) || creates != 1 ||
                    worker.ApplyConfigured())
                    throw new InvalidOperationException("Held board resumed or leaked month children.");
                wall = new DateTime(2025, 1, 1, 0, 1, 0);
                worker.SetHeld(false);
                if (!worker.Attached || renderer is null || ReferenceEquals(renderer, previous) || creates != 2)
                    throw new InvalidOperationException("Final release did not restore exactly one month board.");
                await surface.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                renderer.VerifyOwnedMonthCards(surface, DateOnly.FromDateTime(wall), 2);
                finalHandles = renderer.ReadOwnedMonthHandles(surface);
                if (!File.ReadAllBytes(layout).SequenceEqual(bytes) || !File.ReadAllBytes(marker).SequenceEqual(markerBytes))
                    throw new InvalidOperationException("Runtime or holds changed the opt-in configuration.");
            }
            if (renderer?.VerifiedChildren() != 0 || !DesktopWidgetHost.OwnedMonthHandlesGone(finalHandles) || !surface.IsVisible)
                throw new InvalidOperationException("Worker disposal retained children or changed the owned QA surface.");
        }
        finally
        {
            File.Delete(marker); File.Delete(layout); Directory.Delete(root);
        }
        string output = Path.Combine(qaRoot, "month-widget-result.json");
        using var report = new FileStream(output, FileMode.CreateNew, FileAccess.Write);
        JsonSerializer.Serialize(report, new
        {
            schema = "nexora.month-widget.v28", buildCommit = Environment.GetEnvironmentVariable("GITHUB_SHA"),
            physical = false, editor = true, actualOwnedWorkerChildren = 2, leap = true, dateRollover = true,
            clockJump = true, midnightDelayMs = midnightDelay, quietDelayMs = quietDelay,
            stableWrites = stable.LabelWrites - before.LabelWrites,
            sensorRequests = rollover.SharedSystemRequests + rollover.GpuRequests + rollover.NetworkRequests,
            gamingHold = true, restored = true, removedChildren = true, exactOptInMarker = true,
            oldPhysicalGateUnchanged = true, before, stable, rollover
        });
    }
}

public partial class MainWindow
{
    internal void VerifyMonthWidgetEditor()
    {
        if (safeMode || readOnly || desktopWidgetsReady || desktopWidgets != null || File.Exists(DesktopWidgetFile))
            throw new InvalidOperationException("Month widget QA requires an isolated, inactive layout.");
        WidgetsNav.IsChecked = true;SelectWidgetPane(EditorTab,new RoutedEventArgs());
        WidgetMapEditor.IsExpanded = true;
        WidgetMapEditor.BringIntoView();
        UpdateLayout();
        var month = mapRows.Single(r => r.Key == "month");
        var button = WidgetStripItems.Children.OfType<Button>().Single(b => b.Content is MapRow { Kind: "month" });
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!ReferenceEquals(WidgetMapTarget.SelectedItem, month)) throw new InvalidOperationException("Month palette button did not select the actual draft.");
        month.Enabled.IsChecked = true;
        WidgetMapScale.SelectedIndex = 2;
        WidgetMapPanel.SelectedIndex = 1;
        WidgetMapFont.SelectedIndex = 2;
        month.X.Value = 35; month.Y.Value = 65;
        RenderWidgetMap(); UpdateLayout();
        var saved = DesktopWidgetDraft().Single();
        if (saved is not { Kind: "month", Scale: 125, Panel: 1, Font: 2, X: 35, Y: 65 } ||
            WidgetMap.Children.OfType<Border>().Single().Child is not Viewbox { Child: DesktopMonthCard card } ||
            card.Width != 240 || card.Height != 218 || card.DayText.Length != 42 ||
            card.Reading is not { } reading || reading.Date != DateOnly.FromDateTime(DateTime.Now) ||
            reading.Days[reading.TodayIndex] != reading.Date.Day || reading.Weekdays[0] != "Пн" ||
            card.MonthText.Text != reading.Month || card.TodayText.Text != reading.Today ||
            !card.WeekText.Select(t => t.Text).SequenceEqual(reading.Weekdays) || card.DayTiles.Count(x => x.Background != null) != 1 ||
            card.DayTiles[reading.TodayIndex].Background == null || card.DayTiles.Any(x => x.ActualWidth <= 0 || x.ActualHeight <= 0) ||
            DesktopWidgetApply.IsEnabled || DesktopWidgetHide.IsEnabled || desktopWidgets != null)
            throw new InvalidOperationException("Month preview is absent, clipped, incorrectly configured or applied.");
        WidgetMapClone.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (WidgetMapTarget.SelectedItem is not MapRow { Kind: "month", Slot: 1 } ||
            DesktopWidgetLayout.Import(DesktopWidgetLayout.Export(DesktopWidgetDraft())).Count(x => x.Kind == "month") != 2)
            throw new InvalidOperationException("Month copy or exchange workflow lost the new kind.");
        WidgetMapRemove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (!DesktopWidgetDraft().SequenceEqual(new[] { saved }))
            throw new InvalidOperationException("Removing a copy changed the base month configuration.");
        month.Enabled.IsChecked = false;
        if (DesktopWidgetDraft().Length != 0 || DesktopWidgetApply.IsEnabled || DesktopWidgetHide.IsEnabled ||
            File.Exists(DesktopWidgetFile) || DesktopWorkerWidgetSettings.HasMarker(store.DirectoryPath) || desktopWidgets != null)
            throw new InvalidOperationException("Month editor unexpectedly enabled desktop surfaces.");
    }
}
