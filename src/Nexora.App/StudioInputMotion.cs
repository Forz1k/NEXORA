using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Nexora.App;

public partial class MainWindow
{
    private Button? studioHovered;
    private TranslateTransform? studioHoverOffset;
    private Border? studioActiveChrome;

    private void AttachStudioPointerMotion()
    {
        AddHandler(Mouse.MouseMoveEvent, new MouseEventHandler(OnStudioHover), true);
        AddHandler(Mouse.PreviewMouseDownEvent, new MouseButtonEventHandler(OnStudioPress), true);
        MouseLeave += (_, _) => EndStudioHover();
    }

    private static Button? StudioButtonFor(DependencyObject? source)
    {
        for (int i = 0; source is not null && i < 10; i++)
        {
            if (source is Button button) return button;
            source = source is Visual ? VisualTreeHelper.GetParent(source) :
                source is FrameworkContentElement content ? content.Parent : null;
        }
        return null;
    }

    private void OnStudioHover(object sender, MouseEventArgs e)
    {
        if (!StudioMotionAvailable || studioOptions.Motion == 1 || !ShowActivated) return;
        var button = StudioButtonFor(e.OriginalSource as DependencyObject);
        if (ReferenceEquals(button, studioHovered)) return;
        EndStudioHover();
        if (button is not { IsEnabled: true } || !ReferenceEquals(button.RenderTransform, Transform.Identity)) return;
        studioHovered = button;
        studioHoverOffset = new TranslateTransform();
        button.RenderTransform = studioHoverOffset;
        studioHoverOffset.BeginAnimation(TranslateTransform.YProperty, StudioEase(0, -1.3, 125));
        studioHoverOffset.Y = -1.3;
    }

    private void OnStudioPress(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !StudioMotionAvailable ||
            StudioButtonFor(e.OriginalSource as DependencyObject) != studioHovered || studioHoverOffset is not { } offset) return;
        offset.BeginAnimation(TranslateTransform.YProperty, StudioEase(0.6, -1.3, 100));
    }

    private void EndStudioHover()
    {
        var button = studioHovered;
        var offset = studioHoverOffset;
        studioHovered = null;
        studioHoverOffset = null;
        if (button is null || offset is null || !ReferenceEquals(button.RenderTransform, offset)) return;
        offset.BeginAnimation(TranslateTransform.YProperty, null);
        button.RenderTransform = Transform.Identity;
    }

    private void StopStudioPointerMotion()
    {
        EndStudioHover();
        studioActiveChrome?.BeginAnimation(OpacityProperty, null);
        studioActiveChrome = null;
    }

    private void AnimateStudioSelection(RadioButton item)
    {
        if (!StudioMotionAvailable || !(ShowActivated || studioMotionQa)) return;
        item.ApplyTemplate();
        if (item.Template.FindName("ShellNavChrome", item) is not Border chrome) return;
        studioActiveChrome = chrome;
        chrome.BeginAnimation(OpacityProperty, StudioEase(.68, 1, studioOptions.Motion == 1 ? 130 : 215));
    }

    private void PlayStudioThemeChange()
    {
        if (StudioMotionAvailable && ShowActivated && IsLoaded)
            StudioRoot.BeginAnimation(OpacityProperty, StudioEase(.9, 1, studioOptions.Motion == 1 ? 160 : 300));
    }
}
