using System;
using System.IO;
using System.Drawing;
using System.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Nexora.App;

internal static class WindowsIntegration
{
    internal const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    internal const string RunName = "NEXORA";
    internal static string StartupCommand => $"\"{Environment.ProcessPath ?? throw new InvalidOperationException()}\" --tray";

    internal static (bool Enabled, bool Conflicting) GetStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunPath);
        object? current = key?.GetValue(RunName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        bool enabled = string.Equals(current as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
        return (enabled, !enabled && current is not null);
    }

    internal static void SetStartup(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunPath);
        var existing = GetStartup();
        if (existing.Conflicting) throw new InvalidOperationException("Another command is registered for NEXORA.");
        if (enabled) key.SetValue(RunName, StartupCommand, RegistryValueKind.String);
        else if (existing.Enabled) key.DeleteValue(RunName, throwOnMissingValue: false);
    }

    internal static bool IsLight()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is not int value || value != 0;
    }
}

internal sealed class Tray : IDisposable
{
    private readonly Forms.NotifyIcon icon;
    private readonly Forms.ContextMenuStrip menu;
    private readonly Icon artwork;

    public Tray(Action show, Action exit)
    {
        var res = System.Windows.Application.GetResourceStream(new Uri("nexora.ico", UriKind.Relative));
        using var stream = res?.Stream ?? throw new FileNotFoundException("Tray icon.");
        using var source = new Icon(stream);
        artwork = (Icon)source.Clone();
        menu = new Forms.ContextMenuStrip();
        menu.Items.Add("Открыть NEXORA", null, (_, _) => show());
        menu.Items.Add("Выйти", null, (_, _) => exit());
        icon = new() { Text = "NEXORA", Icon = artwork, ContextMenuStrip = menu, Visible = true };
        icon.DoubleClick += (_, _) => show();
    }

    public void Dispose()
    {
        icon.Visible = false;
        icon.Dispose();
        menu.Dispose();
        artwork.Dispose();
    }
}
