using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private bool planUnavailable;
    private WallpaperAssignment[] cachedPlan = [];
    private WallpaperAssignmentStore PlanStore => new(Path.Combine(store.DirectoryPath, "wallpaper-plans"));
    private WallpaperTarget? SelectedPlanDisplay =>
        WallpaperTargetList.SelectedItem is WallpaperTarget target && target.Id.Length > 0 && !target.Id.StartsWith('@') &&
        wallpaperActiveTargets.Any(t => t.Id == target.Id) ? target : null;

    private void UpdateWallpaperPlanControls()
    {
        if (WallpaperPlanAssign is null || WallpaperPlanClear is null || WallpaperPlanDetached is null ||
            WallpaperPlanStatus is null || WallpaperPlanSummary is null || WallpaperList is null) return;
        try
        {
            cachedPlan = safeMode ? [] : PlanStore.Load();
            planUnavailable = false;
            var members = ToCurrentDisplayLines();
            int detached = cachedPlan.Count(a => wallpaperActiveTargets.All(t => t.Id != a.DisplayId));
            WallpaperPlanSummary.Text = members.Count == 0 ? "Назначений на подключённых экранах пока нет." : string.Join(Environment.NewLine, members);
            WallpaperPlanStatus.Text = detached == 0 ? "Это сохранённый план. Он не меняет обои Windows." :
                $"Назначений на отключённых экранах: {detached}. Они останутся в плане до явного удаления.";
            var target = safeMode ? null : SelectedPlanDisplay;
            WallpaperPlanAssign.IsEnabled = target is not null && !batchBusy && !importInProgress && WallpaperList.SelectedItem is WallpaperEntry;
            WallpaperPlanClear.IsEnabled = target is not null && !batchBusy && cachedPlan.Any(a => a.DisplayId == target.Id);
            WallpaperPlanDetached.IsEnabled = !safeMode && !batchBusy && wallpaperActiveTargets.Length > 0 && detached > 0;
            if (WallpaperList.SelectedItem is WallpaperEntry entry && cachedPlan.Any(a => a.FileName == entry.FileName))
                WallpaperRemove.IsEnabled = false;
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            planUnavailable = true;
            WallpaperPlanAssign.IsEnabled = WallpaperPlanClear.IsEnabled = WallpaperPlanDetached.IsEnabled = false;
            WallpaperRemove.IsEnabled = false;
            WallpaperPlanSummary.Text = "";
            WallpaperPlanStatus.Text = "Не удалось прочитать назначения. План и изображения не изменены.";
            log.Write("wallpaper_plan_unavailable");
        }
    }

    private List<string> ToCurrentDisplayLines()
    {
        var lines = new List<string>();
        WallpaperEntry[] library = cachedPlan.Length == 0 ? [] : WallLibrary.List();
        foreach (var target in wallpaperActiveTargets)
        {
            var assignment = cachedPlan.FirstOrDefault(e => e.DisplayId == target.Id);
            if (assignment is null) continue;
            var entry = library.FirstOrDefault(e => e.FileName == assignment.FileName);
            lines.Add($"{target.Label}: {entry?.Title ?? "копия недоступна"}");
        }
        return lines;
    }

    private void AssignWallpaperPlan(object sender, RoutedEventArgs e)
    {
        if (safeMode || batchBusy || planUnavailable || importInProgress || SelectedPlanDisplay is not { } target ||
            WallpaperList.SelectedItem is not WallpaperEntry entry) return;
        EditWallpaperPlan(() => { _ = WallLibrary.Read(entry); PlanStore.Set(target.Id, entry.FileName); });
    }

    private void ClearWallpaperPlan(object sender, RoutedEventArgs e)
    {
        if (safeMode || batchBusy || planUnavailable || SelectedPlanDisplay is not { } target) return;
        EditWallpaperPlan(() => PlanStore.Set(target.Id, null));
    }

    private void ClearDetachedWallpaperPlan(object sender, RoutedEventArgs e)
    {
        if (safeMode || batchBusy || planUnavailable || wallpaperActiveTargets.Length == 0) return;
        if (MessageBox.Show(this, "Удалить из плана назначения для отключённых экранов? Копии изображений останутся.",
                "План обоев", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        EditWallpaperPlan(() => PlanStore.RemoveDetached(wallpaperActiveTargets.Select(t => t.Id).ToArray()));
    }

    private void EditWallpaperPlan(Action action)
    {
        try
        {
            action();
            UpdateWallpaperActionButtons();
        }
        catch (Exception ex) when (IsWallpaperError(ex) || ex is System.Text.Json.JsonException)
        {
            WallpaperPlanStatus.Text = "Не удалось сохранить назначение. Прежний план не изменён.";
            log.Write("wallpaper_plan_save_failed");
        }
    }
}
