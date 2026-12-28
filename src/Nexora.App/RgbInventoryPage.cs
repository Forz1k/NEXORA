using System;
using System.Threading;
using System.Linq;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private CancellationTokenSource? rgbRequest;
    private bool MayInspectRgb=>ready&&RgbPage.IsVisible&&IsVisible&&!safeMode&&!readOnly&&!desktopSessionLocked&&!gaming&&WindowState!=WindowState.Minimized;
    private void RefreshRgbAccess()
    {
        if(!ready||RgbRefresh is null||!RgbPage.IsVisible)return;
        if(!MayInspectRgb)LeaveRgbPage();
        else RgbRefresh.IsEnabled=rgbRequest==null;
    }

    private void LeaveRgbPage()
    {
        rgbRequest?.Cancel();
        rgbRequest = null;
        if (ready)
        {
            RgbRefresh.IsEnabled = !safeMode && !readOnly && !desktopSessionLocked && !gaming && WindowState != WindowState.Minimized;
            RgbDevices.ItemsSource = null;
            RgbStatus.Text = safeMode || readOnly ? "Проверка отключена в защищённом режиме." :
                "Не проверено. Подключение только по кнопке.";
        }
    }

    private async void CheckRgbControllers(object sender, RoutedEventArgs e)
    {
        if (!MayInspectRgb || sender!=RgbRefresh || !RgbRefresh.IsVisible || rgbRequest is not null) return;
        using var request = new CancellationTokenSource();
        rgbRequest = request;
        RgbRefresh.IsEnabled = false;
        RgbDevices.ItemsSource = null;
        RgbStatus.Text = "Проверяю локальный OpenRGB…";
        try
        {
            var result = await OpenRgbLocalProbe.CheckAsync(request.Token);
            if (rgbRequest != request || !MayInspectRgb) return;
            RgbStatus.Text = result.Status switch
            {
                OpenRgbCheckStatus.Connected => FormatRgbStatus(result),
                OpenRgbCheckStatus.TimedOut => "Локальный OpenRGB не ответил вовремя. Подсветку не меняли.",
                OpenRgbCheckStatus.InvalidReply => "Локальный сервис ответил в неожиданном формате. Подсветку не меняли.",
                OpenRgbCheckStatus.Interrupted => "Проверка остановлена.",
                _ => "Локальный OpenRGB недоступен. Если он установлен, запусти его SDK-сервер вручную."
            };
            RgbDevices.ItemsSource = result.Summaries?.Select(x => string.IsNullOrEmpty(x.Vendor) ? x.Name : $"{x.Name} · {x.Vendor}");
        }
        finally
        {
            if (rgbRequest == request)
            {
                rgbRequest = null;
                RgbRefresh.IsEnabled = !safeMode && !readOnly && !desktopSessionLocked && !gaming && WindowState != WindowState.Minimized;
            }
        }
    }

    private static string FormatRgbStatus(OpenRgbCheckResult result)
    {
        string count = $"Контроллеров в SDK: {result.ControllerCount}.";
        if (!result.ServerProtocol.HasValue) return count + " Версия SDK не подтверждена; доступно только количество.";
        string protocol = $" {count} Протокол SDK: {result.ServerProtocol}.";
        if (result.Summaries is null) return protocol.TrimStart() + " Список имён недоступен.";
        if (!result.SummariesComplete) return protocol.TrimStart() + $" Показано: {result.Summaries.Count}.";
        return protocol.TrimStart();
    }
}
