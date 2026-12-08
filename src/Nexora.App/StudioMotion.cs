using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Nexora.App;

public partial class MainWindow
{
    private FrameworkElement? studioMovingPage;
    private TranslateTransform? studioPageOffset;
    private TranslateTransform? studioArtOffset;
    private int studioMotionGeneration;
    private bool studioMotionQa;

    private bool StudioMotionAvailable => !safeMode && !readOnly && !prefs.ReduceMotion &&
        !SystemParameters.HighContrast && (SystemParameters.ClientAreaAnimation || studioMotionQa);

    private void UpdateStudioLayout()
    {
        bool wide = ActualWidth >= 790 && !SystemParameters.HighContrast;
        StudioArt.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        StudioArtColumn.Width = wide ? new GridLength(2, GridUnitType.Star) : new GridLength(0);
        bool ample = ActualWidth >= 900;
        StudioHeroCopy.Margin = ample ? new Thickness(25, 20, wide ? 13 : 25, 19) : new Thickness(16, 15, 16, 14);
        StudioHeroTitle.FontSize = ample ? 30 : ActualWidth >= 630 ? 26 : 23;
        PageTitle.FontSize = ample ? 35 : ActualWidth >= 630 ? 30 : 26;
        if (!wide && studioArtOffset is not null) StopStudioMotion();
    }

    private void RevealStudioOnFirstRender(object? sender, EventArgs e)
    {
        ContentRendered -= RevealStudioOnFirstRender;
        if (HomeNav.IsChecked == true) PlayStudioTransition(OverviewPage);
    }

    private void PlayStudioTransition(FrameworkElement page)
    {
        StopStudioMotion();
        if (!IsLoaded || !IsVisible || WindowState == WindowState.Minimized ||
            !(ShowActivated || studioMotionQa) || !StudioMotionAvailable) return;

        int generation = studioMotionGeneration;
        studioMovingPage = page;
        studioPageOffset = new TranslateTransform();
        page.RenderTransform = studioPageOffset;
        studioPageOffset.BeginAnimation(TranslateTransform.YProperty, StudioEase(10, 0, 245));
        page.BeginAnimation(OpacityProperty, StudioEase(0.78, 1, 200));
        PageTitle.BeginAnimation(OpacityProperty, StudioEase(0.75, 1, 180));

        bool art = ReferenceEquals(page, OverviewPage) && StudioArt.Visibility == Visibility.Visible;
        if (art)
        {
            studioArtOffset = new TranslateTransform();
            StudioArt.RenderTransform = studioArtOffset;
            var drift = StudioEase(16, 0, 440);
            drift.Completed += (_, _) => { if (studioMotionGeneration == generation) StopStudioMotion(); };
            studioArtOffset.BeginAnimation(TranslateTransform.XProperty, drift);
        }
        else
        {
            // This clock also owns the others and is replaced on rapid navigation.
            var settle = StudioEase(10, 0, 245);
            settle.Completed += (_, _) => { if (studioMotionGeneration == generation) StopStudioMotion(); };
            studioPageOffset.BeginAnimation(TranslateTransform.YProperty, settle);
        }
    }

    private void StopStudioMotion()
    {
        studioMotionGeneration++;
        studioMovingPage?.BeginAnimation(OpacityProperty, null);
        studioPageOffset?.BeginAnimation(TranslateTransform.YProperty, null);
        studioArtOffset?.BeginAnimation(TranslateTransform.XProperty, null);
        PageTitle.BeginAnimation(OpacityProperty, null);
        studioMovingPage = null;
        studioPageOffset = studioArtOffset = null;
    }

    private static DoubleAnimation StudioEase(double from, double to, int milliseconds) =>
        new(from, to, new Duration(TimeSpan.FromMilliseconds(milliseconds)))
        {
            FillBehavior = FillBehavior.Stop,
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };

    private static double StudioContrast(Color first, Color second)
    {
        static double Linear(byte channel)
        {
            double value = channel / 255d;
            return value <= 0.04045 ? value / 12.92 : Math.Pow((value + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color color) => 0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }
}
