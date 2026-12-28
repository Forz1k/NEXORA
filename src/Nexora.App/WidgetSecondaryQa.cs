using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Nexora.Core;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private Forms.Screen? widgetQaScreen;
    private IntPtr widgetQaGuardForeground;
    internal string WidgetSecondaryQaPhase { get; private set; } = "startup";

    [DllImport("user32.dll", EntryPoint = "GetForegroundWindow")]
    private static extern IntPtr GetWidgetQaForegroundWindow();

    internal bool PrepareSecondaryWidgetQa()
    {
        if (Forms.SystemInformation.TerminalServerSession) return false;
        Forms.Screen[] other = Forms.Screen.AllScreens.Where(x => !x.Primary).ToArray();
        if (other.Length != 1 || other[0].WorkingArea.Width < 680 || other[0].WorkingArea.Height < 500)
            return false;
        widgetQaScreen = other[0];
        widgetQaGuardForeground = GetWidgetQaForegroundWindow();
        ContentRendered -= CenterFirstRender;
        ShowActivated = false;
        ShowInTaskbar = false;
        IsHitTestVisible = false;
        var area = widgetQaScreen.WorkingArea;
        // Move the hidden HWND in native pixels before its first display; never activate it.
        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        int width = Math.Min(1000, area.Width - 48);
        int height = Math.Min(760, area.Height - 48);
        return SetWindowPos(hwnd, IntPtr.Zero, area.Left + (area.Width - width) / 2,
            area.Top + (area.Height - height) / 2, width, height, 0x0014) && OnSecondaryWithoutFocus(hwnd);
    }

    internal async Task RunSecondaryWidgetQa()
    {
        var handle = new WindowInteropHelper(this).Handle;
        WidgetSecondaryQaPhase = "initial-window-guard";
        if (!OnSecondaryWithoutFocus(handle)) throw new InvalidOperationException("The secondary window moved or focus changed.");
        WidgetSecondaryQaPhase = "navigation";
        WidgetsNav.IsChecked = true;SelectWidgetPane(BoardTab,new RoutedEventArgs());
        if (WidgetsPage.Visibility != Visibility.Visible || WidgetClock.Text.Length != 5 || !WidgetNote.IsEnabled)
            throw new InvalidOperationException("Widget page or clock did not open.");
        WidgetSecondaryQaPhase = "physical-memory-counter";
        if (WidgetMemory.Text.Length == 0 || !WidgetMemory.Text.EndsWith(" ГиБ", StringComparison.Ordinal))
            throw new InvalidOperationException("Windows did not return valid physical memory counters.");
        WidgetSecondaryQaPhase = "system-volume-counter";
        if (!WidgetDisk.Text.EndsWith(" ГиБ", StringComparison.Ordinal) ||
            !WidgetDisk.Text.Contains(" / ", StringComparison.Ordinal))
            throw new InvalidOperationException("Windows did not return valid system volume space.");
        WidgetSecondaryQaPhase = "localized-date";
        if (WidgetDate.Text != WidgetClockLabel.Format(DateTime.Now).Date)
            throw new InvalidOperationException("The clock date did not match the Russian label.");
        WidgetSecondaryQaPhase = "system-cpu-counter";
        if (ReadOnlySystemCounters.SupportsWholeSystemCpu)
        {
            for (int i = 0; i < 30 && WidgetCpu.Text == TranslateStudio(CpuUnavailable); i++)
                await Task.Delay(100);
            if (!WidgetCpu.Text.EndsWith(" %", StringComparison.Ordinal) ||
                !int.TryParse(WidgetCpu.Text[..^2], out int usage) || usage is < 0 or > 100)
                throw new InvalidOperationException("The system CPU reading did not update.");
        }
        // Use the actual layout event handlers without injecting input into the foreground app.
        WidgetSecondaryQaPhase = "layout";
        RunWidgetLayoutQa();
        WidgetSecondaryQaPhase = "templates";
        RunWidgetTemplateQa();
        WidgetSecondaryQaPhase = "card-style";
        RunWidgetSurfaceQa();
        if (!OnSecondaryWithoutFocus(handle))
            throw new InvalidOperationException("The layout check moved the window or changed foreground.");
        WidgetSecondaryQaPhase = "note-save-or-window-guard";
        WidgetNote.Text = SecondaryNoteFixture;
        WidgetSave.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        if (WidgetStore.Load().Tiles.Single(tile => tile.Id == NoteTileId).Note != SecondaryNoteFixture ||
            !OnSecondaryWithoutFocus(handle))
            throw new InvalidOperationException("The note did not round-trip or the test window interfered with focus.");
        WidgetSecondaryQaPhase = "note-privacy";
        RunWidgetNotePrivacyQa();
        WidgetSecondaryQaPhase = "floating-clock";
        RunFloatingClockQa(secondary: true);
        WidgetSecondaryQaPhase = "timer";
        RunWidgetTimerQa();
        if (!OnSecondaryWithoutFocus(handle))
            throw new InvalidOperationException("Changing note visibility interfered with focus.");
        WidgetSecondaryQaPhase = "write-evidence";
        File.WriteAllText(Path.Combine(store.DirectoryPath, "widget-secondary-result.txt"),
            SecondaryQaProof);
    }

    private bool OnSecondaryWithoutFocus(IntPtr handle)
    {
        if (widgetQaScreen is null || handle == IntPtr.Zero || !GetWindowRect(handle, out var r)) return Fail("window-unavailable");
        if (IsActive || GetWidgetQaForegroundWindow() != widgetQaGuardForeground) return Fail("foreground-guard");
        var screen = Forms.Screen.FromHandle(handle);
        if (screen.Primary || screen.DeviceName != widgetQaScreen.DeviceName) return Fail("display-guard");
        var area = widgetQaScreen.WorkingArea;
        return (r.Left >= area.Left && r.Top >= area.Top && r.Right <= area.Right && r.Bottom <= area.Bottom)
            || Fail("work-area-guard");

        bool Fail(string code)
        {
            WidgetSecondaryQaPhase = code;
            return false;
        }
    }
}
