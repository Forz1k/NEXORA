using System;
using System.Threading;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private CancellationTokenSource? rgbRequest;

    private void LeaveRgbPage()
    {
        rgbRequest?.Cancel();
        rgbRequest = null;
        if (ready)
        {
            RgbRefresh.IsEnabled = !safeMode && !readOnly;
            RgbStatus.Text = safeMode || readOnly ? "Проверка отключена в защищённом режиме." :
                "Не проверено. Подключение только по кнопке.";
        }
    }

    private async void CheckRgbControllers(object sender, RoutedEventArgs e)
    {
        if (!IsVisible || !RgbPage.IsVisible || safeMode || readOnly || rgbRequest is not null) return;
        using var request = new CancellationTokenSource();
        rgbRequest = request;
        RgbRefresh.IsEnabled = false;
        RgbStatus.Text = "Проверяю локальный OpenRGB…";
        try
        {
            var result = await OpenRgbLocalProbe.CheckAsync(request.Token);
            if (rgbRequest != request || !IsVisible || !RgbPage.IsVisible) return;
            RgbStatus.Text = result.Status switch
            {
                OpenRgbCheckStatus.Connected => $"OpenRGB ответил. Контроллеров в SDK: {result.ControllerCount}. Подсветка не изменена.",
                OpenRgbCheckStatus.TimedOut => "Локальный OpenRGB не ответил вовремя. Подсветку не меняли.",
                OpenRgbCheckStatus.InvalidReply => "Локальный сервис ответил в неожиданном формате. Подсветку не меняли.",
                OpenRgbCheckStatus.Interrupted => "Проверка остановлена.",
                _ => "Локальный OpenRGB недоступен. Если он установлен, запусти его SDK-сервер вручную."
            };
        }
        finally
        {
            if (rgbRequest == request)
            {
                rgbRequest = null;
                RgbRefresh.IsEnabled = !safeMode && !readOnly;
            }
        }
    }
}
