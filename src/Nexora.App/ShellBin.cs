using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Nexora.Core;

namespace Nexora.App;

internal static class ShellBin
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHQueryRecycleBinW(string root, ref RecycleBinNativeInfo info);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHEmptyRecycleBinW(IntPtr parent, string root, uint flags);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetVolumeNameForVolumeMountPointW(string root, StringBuilder name, uint capacity);

    private static string? VolumeId(string root)
    {
        var name = new StringBuilder(50);
        return GetVolumeNameForVolumeMountPointW(root, name, (uint)name.Capacity) ? name.ToString() : null;
    }

    internal static RecycleBinSnapshot? Read(string root)
    {
        if (!RecycleBinSnapshot.IsDriveRoot(root) || new DriveInfo(root) is not { DriveType: DriveType.Fixed, IsReady: true })
            return null;
        var volume = VolumeId(root);
        if (volume is null || IntPtr.Size != 8 || Marshal.SizeOf<RecycleBinNativeInfo>() != 24) return null;
        var info = new RecycleBinNativeInfo { Size = 24 };
        if (SHQueryRecycleBinW(root, ref info) != 0 || info.Count < 0 || info.Bytes < 0 || VolumeId(root) != volume)
            return null;
        return new(root, volume, info.Count, info.Bytes);
    }

    internal static RecycleBinSnapshot[] Scan() => DriveInfo.GetDrives().Take(26)
        .Select(d => Read(d.Name)).OfType<RecycleBinSnapshot>().OrderBy(x => x.Root, StringComparer.OrdinalIgnoreCase).ToArray();

    internal static RecycleBinResult Execute(RecycleBinSnapshot snapshot, IntPtr owner,
        Func<RecycleBinSnapshot, bool> confirm, Func<bool> enabled) =>
        RecycleBinPlan.Execute(snapshot, () => owner != default && enabled(), Read, confirm,
            root => SHEmptyRecycleBinW(owner, root, 0));
}

public partial class MainWindow
{
    private bool binActive;

    private void AddBin(Panel parent)
    {
        var eligible = !safeMode && !readOnly;
        var scan = new Button { Content = "Проверить корзины локальных дисков", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = eligible };
        var volume = new ComboBox { MinWidth = 210, HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0, 6, 0, 4) };
        var clean = new Button { Content = "Очистить корзину выбранного диска…", HorizontalAlignment = HorizontalAlignment.Left, IsEnabled = false };
        var result = new TextBlock { Text = "Высокий риск: Windows удалит всю корзину выбранного диска.", TextWrapping = TextWrapping.Wrap, Margin = new(0, 4, 0, 10) };
        parent.Children.Add(scan);
        parent.Children.Add(volume);
        parent.Children.Add(clean);
        parent.Children.Add(result);

        bool Ready() => !safeMode && !gaming && !readOnly && !cacheCareBusy && diskScan == null && IsVisible && SystemCarePage.IsVisible;
        void Sync() => clean.IsEnabled = eligible && !binActive &&
            (volume.SelectedItem as ComboBoxItem)?.Tag is RecycleBinSnapshot { Count: > 0 };
        void Reload()
        {
            volume.Items.Clear();
            foreach (var item in ShellBin.Scan())
                volume.Items.Add(new ComboBoxItem { Tag = item, Content = $"{item.Root} · объектов: {item.Count:N0} · {item.Bytes:N0} байт" });
            // No implicit selection of an irreversible scope.
            Sync();
        }
        volume.SelectionChanged += (_, _) => Sync();
        scan.Click += (_, _) =>
        {
            if (binActive || !Ready()) return;
            try
            {
                Reload();
                result.Text = volume.Items.Count == 0 ? "Корзины поддерживаемых локальных дисков недоступны." :
                    "Выбери диск. Отдельные элементы исключить нельзя.";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or InvalidOperationException)
            { volume.Items.Clear(); result.Text = "Не удалось получить сведения о корзинах."; }
        };
        clean.Click += (_, _) =>
        {
            if (binActive || !Ready() || (volume.SelectedItem as ComboBoxItem)?.Tag is not RecycleBinSnapshot selected) return;
            binActive = true;
            Sync();
            try
            {
                var response = ShellBin.Execute(selected, new WindowInteropHelper(this).Handle, item =>
                    MessageBox.Show(this, $"Диск {item.Root}: {item.Count:N0} объектов, {item.Bytes:N0} байт.\n\nWindows безвозвратно очищает всю корзину этого диска, в том числе файлы, добавленные до выполнения операции. Продолжить?",
                        "Очистка корзины", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes, Ready);
                result.Text = response.Outcome switch
                {
                    RecycleBinOutcome.Empty => "Корзина пуста.",
                    RecycleBinOutcome.Declined or RecycleBinOutcome.Cancelled => "Очистка отменена.",
                    RecycleBinOutcome.Changed => "Диск или содержимое изменились. Проверь корзину ещё раз.",
                    RecycleBinOutcome.Emptied => "Windows подтвердила пустую корзину выбранного диска.",
                    RecycleBinOutcome.PartialOrChanged => $"Полная очистка не подтверждена. Сейчас объектов: {response.Remaining:N0}.",
                    _ => $"Очистка не подтверждена (код Windows: 0x{response.HResult:X8})."
                };
                log.Write("system_bin_" + response.Outcome);
                Reload();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ExternalException or InvalidOperationException)
            { volume.Items.Clear(); result.Text = "Не удалось проверить результат Windows."; }
            finally { binActive = false; Sync(); }
        };
    }
}
