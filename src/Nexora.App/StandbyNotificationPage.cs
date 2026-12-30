using System;
using System.Linq;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly StandbyNotificationSession standbyNotificationSession=new(new StandbyWindowsNotificationSource());

    private bool StandbyNotificationUiCurrent()=>StandbyReady&&StandbyPane.IsVisible&&IsVisible&&
        standbyWindows.Count==0&&!standbyPendingManual&&!standbyArmed&&StandbyWindows.LocalActiveDesktop();

    private void UpdateStandbyNotificationControls()
    {
        if(StandbyNotificationStatus is null)return;
        bool available=StandbyWindowsNotificationSource.Supported;
        StandbyNotificationAllowlist.IsEnabled=available&&StandbyReady&&!standbyArmed&&!standbyPendingManual&&standbyWindows.Count==0;
        StandbyNotificationEnable.IsEnabled=available&&StandbyNotificationAllowlist.IsEnabled&&!standbyNotificationSession.Busy;
        StandbyNotificationExpanded.IsEnabled=StandbyNotificationAllowlist.IsEnabled;
        StandbyNotificationDisable.IsEnabled=standbyNotificationSession.Permitted||standbyNotificationSession.Busy;
        StandbyNotificationStatus.Text=!available?"Источник недоступен: требуется отдельный проверенный пакет Windows с поддержкой уведомлений.":
            standbyNotificationSession.Permitted?"Разрешено на эту сессию Studio. Показываются только выбранные приложения и количество.":
            NotificationStatusText(standbyNotificationSession.Snapshot.State);
    }
    private static string NotificationStatusText(StandbyNotificationState state)=>state switch {
        StandbyNotificationState.Denied=>"Доступ Windows отклонён. Изменить разрешение можно в параметрах Windows.",
        StandbyNotificationState.PermissionRequired=>"Доступ Windows не предоставлен.",
        StandbyNotificationState.EmptyAllowlist=>"Укажи до трёх точных AUMID: подпись|идентификатор.",
        StandbyNotificationState.Unavailable=>"Источник недоступен.",
        StandbyNotificationState.Error=>"Источник не подтверждён. Повтори явное подключение.",
        _=>"Не подключено. Включение только по явной команде."};
    private void StandbyNotificationSelectionChanged(object sender,RoutedEventArgs e)
    {
        RevokeStandbyNotifications();
    }
    private async void EnableStandbyNotifications(object sender,RoutedEventArgs e)
    {
        // This is the only permission request entry. The ordinary build and
        // synthetic safe mode cannot reach RequestAccessAsync.
        if(!StandbyWindowsNotificationSource.Supported||!IsActive||!StandbyNotificationUiCurrent())return;
        var task=standbyNotificationSession.EnableAsync(StandbyNotificationAllowlist.Text,StandbyNotificationUiCurrent);
        UpdateStandbyNotificationControls();
        await task;
        if(!standbyClosing)UpdateStandbyNotificationControls();
    }
    private void DisableStandbyNotifications(object sender,RoutedEventArgs e)=>RevokeStandbyNotifications();
    private void RevokeStandbyNotifications()
    {
        standbyNotificationSession.Revoke();
        RenderStandbyNotificationSnapshot();
        UpdateStandbyNotificationControls();
    }
    private void SuspendStandbyNotifications()
    {
        standbyNotificationSession.Suspend();
        RenderStandbyNotificationSnapshot();
    }
    private bool StandbyNotificationSurfaceCurrent()
    {
        return standbyWindows.Count>0&&StandbyReady&&standbyStore is not null&&standbyBasis is not null&&
            standbyStore.IsCurrent(standbyBasis)&&StandbyWindows.LastInput()==standbyInput&&
            StandbyGate(standbyInput,!standbyManual)&&standbyWindows.All(w=>w.Current())&&standbyWindows.Any(w=>w.Surface.HasNotificationSlot);
    }
    private async void RefreshVisibleStandbyNotifications()
    {
        if(!standbyNotificationSession.Permitted)return;
        var task=standbyNotificationSession.RefreshAsync(StandbyNotificationSurfaceCurrent);
        RenderStandbyNotificationSnapshot();
        await task;
        if(!standbyClosing){RenderStandbyNotificationSnapshot();UpdateStandbyNotificationControls();}
    }
    private void ExpireVisibleStandbyNotifications()
    {
        if(standbyNotificationSession.ExpireFreshness())RenderStandbyNotificationSnapshot();
    }
    private void RenderStandbyNotificationSnapshot()
    {
        standbyNotificationSession.ExpireFreshness();
        foreach(var window in standbyWindows)
            window.Surface.SetLiveNotifications(standbyNotificationSession.Snapshot,standbyNotificationSession.Label,StandbyNotificationExpanded.IsChecked==true);
    }
}
