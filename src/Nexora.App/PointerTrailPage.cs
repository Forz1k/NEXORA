using System;
using System.Windows;
using System.Windows.Threading;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private DispatcherTimer? pointerTimer;
    private PointerTrailPreview PointerPreview => PointerTrailNative.Open(store.DirectoryPath);

    private void OpenPointerControls()
    {
        bool enabled = !safeMode && !readOnly && PointerTrailNative.Read() is not null;
        PreviewTrailButton.IsEnabled = RestoreTrailButton.IsEnabled = enabled;
        if (!enabled) TrailStatus.Text = "Предпросмотр недоступен в этом сеансе Windows.";
    }

    private void PreviewPointerTrail(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || pointerTimer?.IsEnabled == true) return;
        var result = PointerPreview.Begin();
        TrailStatus.Text = result switch
        {
            PointerTrailResult.Active => "След виден 10 секунд. Затем вернётся исходное значение.",
            PointerTrailResult.AlreadyActive => "Такой след уже включён в Windows. Ничего не изменилось.",
            PointerTrailResult.ExternalChange => "Параметр изменился в Windows. Предпросмотр отменён.",
            _ => "Предпросмотр не включён. Если остался след, нажми «Восстановить»."
        };
        if (result != PointerTrailResult.Active) return;
        PreviewTrailButton.IsEnabled = false;
        if (pointerTimer is null)
        {
            pointerTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(10) };
            pointerTimer.Tick += (_, _) => EndPointerTrail();
        }
        pointerTimer.Start();
    }

    private void RestorePointerTrail(object sender, RoutedEventArgs e)
    {
        if (!safeMode && !readOnly) EndPointerTrail();
    }

    private void EndPointerTrail()
    {
        pointerTimer?.Stop();
        switch (PointerPreview.Restore())
        {
            case PointerTrailResult.Restored: TrailStatus.Text = "Исходное значение восстановлено."; break;
            case PointerTrailResult.ExternalChange: TrailStatus.Text = "Изменение из Windows оставлено как есть."; break;
            case PointerTrailResult.Unavailable: TrailStatus.Text = "Не удалось восстановить автоматически. Проверь параметры мыши."; break;
            default: TrailStatus.Text = "Нет активного предпросмотра."; break;
        }
        PreviewTrailButton.IsEnabled = !safeMode && !readOnly && PointerTrailNative.Read() is not null;
    }
}
