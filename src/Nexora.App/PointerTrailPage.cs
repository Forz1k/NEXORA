using System;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private PointerPreviewTimer? pointerTimer;
    private PointerRestoreRetry? pointerRestoreRetry;
    private PointerTrailPreview PointerPreview => PointerTrailNative.Open(store.DirectoryPath);

    private void OpenPointerControls()
    {
        bool enabled = !safeMode && !readOnly && PointerTrailNative.Read() is not null;
        PreviewTrailButton.IsEnabled = enabled && pointerTimer?.IsActive != true && pointerRestoreRetry?.IsPending != true;
        RestoreTrailButton.IsEnabled = enabled;
        if (!enabled) TrailStatus.Text = "Предпросмотр недоступен в этом сеансе Windows.";
    }

    private void PreviewPointerTrail(object sender, RoutedEventArgs e)
    {
        if (safeMode || readOnly || pointerTimer?.IsActive == true || pointerRestoreRetry?.IsPending == true) return;
        var result = PointerPreview.Begin();
        TrailStatus.Text = result switch
        {
            PointerTrailResult.Active => "Через 10 секунд NEXORA начнёт восстановление исходного значения.",
            PointerTrailResult.AlreadyActive => "Такой след уже включён в Windows. Ничего не изменилось.",
            PointerTrailResult.ExternalChange => "Параметр изменился в Windows. Предпросмотр отменён.",
            _ => "Предпросмотр не включён. Если остался след, нажми «Восстановить»."
        };
        if (result != PointerTrailResult.Active) return;
        PreviewTrailButton.IsEnabled = false;
        (pointerTimer ??= new PointerPreviewTimer(EndPointerTrail)).Start();
    }

    private void RestorePointerTrail(object sender, RoutedEventArgs e)
    {
        if (!safeMode && !readOnly) EndPointerTrail();
    }

    private void EndPointerTrail()
    {
        pointerTimer?.Stop();
        PreviewTrailButton.IsEnabled = false;
        if (pointerRestoreRetry is null)
        {
            pointerRestoreRetry = new PointerRestoreRetry(() => PointerPreview.Restore(),
                () => TrailStatus.Text = "Windows пока не ответила. Повторяю восстановление…",
                ShowPointerRestoreResult);
            Closed += (_, _) => pointerRestoreRetry?.Cancel();
        }
        pointerRestoreRetry.Start();
    }

    private void ShowPointerRestoreResult(PointerTrailResult result)
    {
        switch (result)
        {
            case PointerTrailResult.Restored: TrailStatus.Text = "Исходное значение восстановлено."; break;
            case PointerTrailResult.ExternalChange: TrailStatus.Text = "Изменение из Windows оставлено как есть."; break;
            case PointerTrailResult.Unavailable: TrailStatus.Text = "Не удалось восстановить автоматически. Нажми «Восстановить» или проверь параметры мыши."; break;
            default: TrailStatus.Text = "Нет активного предпросмотра."; break;
        }
        PreviewTrailButton.IsEnabled = !safeMode && !readOnly && PointerTrailNative.Read() is not null;
    }
}
