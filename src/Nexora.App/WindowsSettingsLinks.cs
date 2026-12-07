using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

internal sealed class WindowsSettingsLinks : WrapPanel
{
    internal WindowsSettingsLinks(Action<WindowsAppearanceLink> open)
    {
        foreach (var item in WindowsAppearanceLinks.All)
        {
            var button = new Button { Content = item.Title, Tag = item.Id, Margin = new(0, 0, 8, 8) };
            System.Windows.Automation.AutomationProperties.SetName(button, $"Открыть в параметрах Windows: {item.Title}");
            button.Click += (_, _) =>
            {
                if (button.IsEnabled && WindowsAppearanceLinks.Find(button.Tag as string) is { } target) open(target);
            };
            Children.Add(button);
        }
    }

    internal static void VerifyButtonRouting()
    {
        WindowsAppearanceLink? captured = null;
        var control = new WindowsSettingsLinks(target => captured = target);
        foreach (var button in control.Children.OfType<Button>())
        {
            captured = null;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (captured is null || captured.Id != button.Tag as string)
                throw new InvalidOperationException("The Windows Settings button did not dispatch its exact route.");

            var savedTag = button.Tag;
            captured = null;
            button.Tag = "ms-settings:windowsupdate";
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            button.Tag = savedTag;
            if (captured is not null)
                throw new InvalidOperationException("An arbitrary route was dispatched.");
        }
    }
}

public partial class MainWindow
{
    private void SetupWindowsSettingsLinks()
    {
        WindowsSettingsLinksHost.Content ??= new WindowsSettingsLinks(OpenWindowsAppearance);
        WindowsSettingsLinksHost.IsEnabled = !safeMode && !readOnly;
    }

    private void OpenWindowsAppearance(WindowsAppearanceLink target)
    {
        if (safeMode || readOnly || WindowsAppearanceLinks.Find(target.Id) != target) return;
        try
        {
            using var request = Process.Start(new ProcessStartInfo(target.Uri) { UseShellExecute = true });
            WindowsSettingsStatus.Text = $"Передано в «Параметры»: {target.Title}.";
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or UnauthorizedAccessException)
        { WindowsSettingsStatus.Text = "Не удалось открыть этот раздел. Открой «Параметры» через меню «Пуск»."; }
    }
}
