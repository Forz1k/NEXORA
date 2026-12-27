using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private ConnectOwnedProcess? connectWindow;
    private bool connectReady, connectOpening, connectClosed;
    private long connectGeneration;
    private int? connectLastExit;
    private bool connectLastLaunchConfirmed;
    private static readonly string? ConnectDigest = ConnectPackagePin.EmbeddedDigest(typeof(MainWindow).Assembly);
    private bool ConnectAllowed => connectReady && !connectClosed && !safeMode && !readOnly && !gaming &&
        desktopNotificationsActive && !desktopSessionLocked &&
        ConnectPackagePin.IsPackaged(ConnectDigest);
    private bool ConnectCanStart => ConnectAllowed && IsVisible && WindowState != WindowState.Minimized &&
        SettingsPage.IsVisible && ConnectPanel.IsExpanded && connectWindow is null && !connectOpening;

    private void InitializeConnectLaunch()
    {
        connectReady = true;
        ConnectPanel.Expanded += (_,_) => RefreshConnectLaunch();
        ConnectPanel.Collapsed += (_,_) => { ++connectGeneration; RefreshConnectLaunch(); };
        SettingsPage.IsVisibleChanged += (_,_) => { ++connectGeneration; RefreshConnectLaunch(); };
        IsVisibleChanged += (_,_) => { ++connectGeneration; RefreshConnectLaunch(); };
        StateChanged += (_,_) => { ++connectGeneration; RefreshConnectLaunch(); };
        Closing += (_,_) => StopConnectOwned();
        Closed += (_,_) =>
        {
            connectClosed = true; StopConnectOwned();
            if (connectWindow is {} owned)
            {
                owned.Dispose();
                if (owned.ExitVerified) connectWindow = null;
            }
        };
        ConnectStatus.Text = TranslateStudio("Connect открывается только по твоей команде. Сеть не запускается автоматически.");
        RefreshConnectLaunch();
    }

    // Reuse existing WTS/power/Gaming availability notifications; no new
    // polling timer or service. An already authorized console may stay open
    // when navigating/minimizing Studio; actual lock/suspend/exit stops own job.
    private void RefreshConnectLaunch()
    {
        if (!connectReady || connectClosed) return;
        if (!ConnectAllowed && (connectOpening || connectWindow is not null)) StopConnectOwned();
        ConnectStart.IsEnabled = ConnectCanStart;
        ConnectMonitorStart.IsEnabled = ConnectCanStart;
        ConnectStop.IsEnabled = connectWindow is { StopRequested: false } || connectOpening;
        ConnectAvailability.Text = TranslateStudio(!ConnectPackagePin.IsPackaged(ConnectDigest)
            ? "Connect недоступен: нужен проверенный комплект установки."
            : !ConnectAllowed ? "Connect недоступен в текущем состоянии."
            : "Комплект Connect доступен; целостность проверяется перед запуском.");
    }

    private async void OpenConnectClicked(object sender, RoutedEventArgs e)
    {
        if (!ConnectCanStart || sender is not System.Windows.Controls.Button button || (button!=ConnectStart&&button!=ConnectMonitorStart)) return;
        bool windowed=button==ConnectMonitorStart;
        connectOpening = true;
        connectLastExit = null; connectLastLaunchConfirmed = false;
        long generation = ++connectGeneration;
        ConnectStatus.Text = TranslateStudio("Проверяется целостность Connect…");
        RefreshConnectLaunch();
        ConnectPackagePin? prepared = null;
        try
        {
            prepared = await Task.Run(() => ConnectPackagePin.Open(typeof(MainWindow).Assembly));
            if (generation != connectGeneration || !ConnectAllowed || !IsVisible || WindowState == WindowState.Minimized ||
                !SettingsPage.IsVisible || !ConnectPanel.IsExpanded || connectWindow is not null)
            { ConnectStatus.Text = TranslateStudio("Открытие Connect отменено."); return; }
            var owned = new ConnectOwnedProcess(prepared,()=>generation==connectGeneration && ConnectAllowed && IsVisible &&
                WindowState!=WindowState.Minimized && SettingsPage.IsVisible && ConnectPanel.IsExpanded && connectWindow is null,windowed);
            connectLastLaunchConfirmed = owned.LaunchConfirmed;
            prepared = null; // child owns exact file/directory pins
            connectWindow = owned;
            ConnectStatus.Text = TranslateStudio(owned.LaunchConfirmed
                ? (windowed?"Запрошен пульт с мониторингом. Отдельное окно появится только после проверки защищённого запуска.":"Открыт Connect. Выбери параметры в его отдельном окне; Studio должна оставаться запущенной.")
                : "Запуск Connect не подтверждён. Ожидается завершение собственного процесса.");
            _ = ObserveConnectExit(owned);
            // Launch itself does NOT establish any listener or pairing. The
            // pre-existing normal owner setup performs all network/cert gates.
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or Win32Exception or InvalidOperationException or ArgumentException or NotSupportedException or System.Security.Cryptography.CryptographicException)
        {
            ConnectStatus.Text = TranslateStudio("Не удалось открыть проверенный Connect. Ничего не запущено автоматически.");
        }
        finally { prepared?.Dispose(); connectOpening = false; RefreshConnectLaunch(); }
    }

    private async Task ObserveConnectExit(ConnectOwnedProcess owned)
    {
        int? receipt = await owned.Exit;
        if (!ReferenceEquals(connectWindow, owned)) return;
        bool stopped = owned.StopRequested;
        if (receipt is null || !owned.TryGetExit(out int code) || code != receipt || !owned.FinishAfterExit())
        {
            owned.RequestStop();
            ConnectStatus.Text = TranslateStudio("Завершение Connect не подтверждено. Повторный запуск заблокирован.");
            RefreshConnectLaunch(); return;
        }
        connectLastExit = code;
        connectWindow = null;
        ConnectStatus.Text = TranslateStudio(!owned.LaunchConfirmed ? "Запуск Connect не подтверждён; собственный процесс завершён." :
            stopped ? "Connect остановлен." :
            connectLastExit == 0 ? "Connect закрыт." : "Connect завершился без подтверждённого запуска. Проверь его окно.");
        RefreshConnectLaunch();
    }

    private void StopConnectOwned()
    {
        ++connectGeneration;
        if (connectWindow is { StopRequested: false } owned)
        {
            owned.RequestStop();
            ConnectStatus.Text = TranslateStudio("Connect останавливается…");
        }
        else if (connectOpening) ConnectStatus.Text = TranslateStudio("Открытие Connect отменено.");
    }

    private void StopConnectClicked(object sender, RoutedEventArgs e) { StopConnectOwned(); RefreshConnectLaunch(); }
}
