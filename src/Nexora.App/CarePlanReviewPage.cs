using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly TextBlock careReviewSummary = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,8,0,6) };
    private readonly Button careExcludeAll = new() { Content = "Исключить всё", Margin = new(0,0,6,6) };
    private readonly Button careClearExclusions = new() { Content = "Снять все исключения", Margin = new(0,0,0,6) };
    private readonly DispatcherTimer careReviewClock = new() { Interval = TimeSpan.FromSeconds(1) };
    private CareReviewApproval? careApproval;
    private bool careReviewInstalled, careReviewUpdating;

    private bool MayReviewCare => careReviewInstalled && CareFilesPane.IsVisible && IsVisible &&
        WindowState != WindowState.Minimized && !desktopSessionLocked && !cacheCareBusy &&
        diskScan == null && !binActive && !safeMode && !readOnly && !gaming;

    private void InstallCarePlanReview()
    {
        var host = (StackPanel)PermitCache.Parent;
        int index = host.Children.IndexOf(PermitCache);
        var actions = new WrapPanel();
        actions.Children.Add(careExcludeAll); actions.Children.Add(careClearExclusions);
        host.Children.Insert(index, actions); host.Children.Insert(index + 1, careReviewSummary);
        System.Windows.Automation.AutomationProperties.SetName(careReviewSummary,"Точный состав оставшихся файлов");
        careReviewInstalled = true;
        careExcludeAll.Click += (_, _) => { if (MayReviewCare && cachePlan != null) CachePlanItems.SelectAll(); };
        careClearExclusions.Click += (_, _) => { if (MayReviewCare) CachePlanItems.UnselectAll(); };
        PermitCache.Checked += (_, _) => ApproveCareReview();
        PermitCache.Unchecked += (_, _) => RevokeCareReview();
        CareFilesPane.IsVisibleChanged += (_, _) => RefreshCarePlanReview();
        IsVisibleChanged += (_, _) => RefreshCarePlanReview();
        StateChanged += (_, _) => RefreshCarePlanReview();
        careReviewClock.Tick += (_, _) => RefreshCarePlanReview();
        Closed += (_, _) => { careReviewInstalled = false; RevokeCareReview(); };
        RefreshCarePlanReview();
    }

    private void RevokeCareReview()
    {
        careApproval = null;
        careReviewClock.Stop();
    }

    private CareReviewSummary? DescribeCareReview(CareRegistry.Batch plan, out HashSet<string> excluded)
    {
        excluded = new(StringComparer.Ordinal);
        var files = plan.Files.ToArray();
        // Ensure all rows actually presented for exclusion still correspond to this exact plan.
        var shown = CachePlanItems.Items.OfType<PlanRow>().ToArray();
        if (shown.Length != CachePlanItems.Items.Count || shown.Length != files.Length ||
            !shown.Select(x => (x.Name,x.Bytes)).SequenceEqual(files.Select(x => (x.Id,x.LogicalBytes)))) return null;
        var selected = CachePlanItems.SelectedItems.OfType<PlanRow>().ToArray();
        if (selected.Length != CachePlanItems.SelectedItems.Count) return null;
        foreach (var row in selected)
            if (!excluded.Add(row.Name)) return null;
        return CarePlanReview.Evaluate(files,plan.Count,plan.LogicalBytes,excluded);
    }

    private void RefreshCarePlanReview()
    {
        if (!careReviewInstalled || careReviewUpdating) return;
        careReviewUpdating = true;
        try
        {
            var plan = cachePlan;
            bool allowed = MayReviewCare && plan != null;
            HashSet<string> selected = new(StringComparer.Ordinal);
            var view = allowed && plan != null ? DescribeCareReview(plan,out selected) : null;
            bool canApprove = view is { Remaining: > 0 };
            careExcludeAll.IsEnabled = view is { Remaining: > 0 };
            careClearExclusions.IsEnabled = view is { Excluded: > 0 };
            PermitCache.IsEnabled = canApprove;
            if (!canApprove || plan == null || careApproval == null ||
                !careApproval.Matches(plan,selected,Stopwatch.GetElapsedTime(0)))
            {
                RevokeCareReview();
                if (PermitCache.IsChecked == true) PermitCache.IsChecked = false;
            }
            if (!allowed) careReviewSummary.Text = "";
            else if (view is not { } review)
                careReviewSummary.Text = "Состав плана неоднозначен или список не совпадает. Удаление заблокировано; подготовь новый план.";
            else
                careReviewSummary.Text = $"Всего в плане: {review.Total:N0} · {CareVolume(review.TotalBytes)}\n" +
                    $"Исключено: {review.Excluded:N0} · {CareVolume(review.ExcludedBytes)}\n" +
                    $"Осталось для проверки и удаления: {review.Remaining:N0} · {CareVolume(review.RemainingBytes)}\n" +
                    (review.Remaining == 0 ? "Удалять нечего." : "Логический размер, не обещание освобождённого места. Каждый файл будет повторно проверен. Согласие действует 5 минут и только для этого состава.");
        }
        finally { careReviewUpdating = false; }
    }

    private void ApproveCareReview()
    {
        if (!careReviewInstalled || careReviewUpdating) return;
        if (MayReviewCare && cachePlan is { } plan &&
            DescribeCareReview(plan,out var excluded) is { Remaining: > 0 })
        {
            careApproval = new(plan,excluded,Stopwatch.GetElapsedTime(0));
            careReviewClock.Start();
        }
        else { RevokeCareReview(); PermitCache.IsChecked = false; }
    }

    private bool TryTakeCareReviewApproval(CareRegistry.Batch plan, out HashSet<string> excluded)
    {
        excluded = new(StringComparer.Ordinal);
        var approval = careApproval;
        RevokeCareReview();
        return MayReviewCare && ReferenceEquals(cachePlan,plan) && approval != null &&
            DescribeCareReview(plan,out excluded) is { Remaining: > 0 } &&
            approval.TryTake(plan,excluded,Stopwatch.GetElapsedTime(0));
    }
}
