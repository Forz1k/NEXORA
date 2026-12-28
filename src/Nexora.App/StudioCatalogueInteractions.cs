using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace Nexora.App;

public partial class MainWindow
{
    private bool CanAnimateStudioDetail =>
        ready && IsLoaded && IsVisible && ShowActivated && WindowState == WindowState.Normal &&
        !safeMode && !readOnly && !RenderedStudioAppearance.ReduceMotion &&
        SystemParameters.ClientAreaAnimation && !SystemParameters.HighContrast;

    private void StudioModeCardChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, StudioModeCards) || ModePresetSelect == null) return;
        // The extra creation tile is an action, never a selectable saved preset.
        // Keep the original selector as the single source of truth for actual profiles.
        int index=StudioModeCards.SelectedIndex;
        if(index<0||index>=ModePresetSelect.Items.Count||
            ModePresetSelect.Items[index] is not ComboBoxItem {Visibility:Visibility.Visible})
        {
            if(ModePresetSelect.SelectedIndex>=0&&ModePresetSelect.SelectedIndex!=index)
                StudioModeCards.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedIndexProperty,ModePresetSelect.SelectedIndex);
            return;
        }
        if(ModePresetSelect.SelectedIndex!=index)ModePresetSelect.SelectedIndex=index;
        if (StudioProfilePreview is not { } preview) return;
        PlayStudioDetailReveal(preview, ModesPage.IsVisible, 210);
    }

    private void StudioWorkshopExpansionChanged(object sender, RoutedEventArgs e)
    {
        if (sender is not Expander expander ||
            expander.Template?.FindName("WorkshopDetailsPresenter", expander) is not FrameworkElement details) return;
        PlayStudioDetailReveal(details, WorkshopPage.IsVisible && expander.IsExpanded, 250);
    }

    private void PlayStudioDetailReveal(FrameworkElement element, bool show, int milliseconds)
    {
        element.BeginAnimation(OpacityProperty, null);
        if (!show || !CanAnimateStudioDetail) return;

        var reveal = new DoubleAnimation(0.68, 1, new Duration(TimeSpan.FromMilliseconds(milliseconds)))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        element.BeginAnimation(OpacityProperty, reveal, HandoffBehavior.SnapshotAndReplace);
    }
}

