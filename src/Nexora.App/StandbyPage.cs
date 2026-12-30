using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Nexora.Core;
using Forms=System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private StandbyStore? standbyStore;
    private StandbyLiveLease? standbyLease;
    private StandbySnapshot? standbyBasis;
    private StandbyScreen? standbyDraft;
    private StandbySurface? standbyPreview;
    private readonly List<StandbyWindow> standbyWindows=new();
    private readonly DispatcherTimer standbyTick=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(250)};
    private readonly DispatcherTimer standbyPreviewTick=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(125)};
    private bool standbyInternal,standbyArmed,standbyManual,standbyDirty,standbyPendingManual,standbyRetirePending,standbyClosing;
    private int standbyRetireAttempts;
    private const int StandbyRetireLimit=4;
    private uint standbyInput;
    private uint? standbyLastAttempt;
    private long standbyNextUpdate,standbyPreviewNextUpdate,standbyManualDeadline,standbyProfileCheckAt;
    private string? standbySelected;
    private DesktopEffectDisplayAnchor[] standbyAnchors=[];
    private (string Value,string Detail)? standbyWeather;
    private int standbyWeatherEpoch=-1;
    private DateTime standbyWeatherAt;
    private static readonly string[] StandbyNames=["Часы","Погода","Память","CPU","Календарь","Музыка"];
    private bool StandbyReady=>!standbyClosing&&!standbyRetirePending&&ready&&!safeMode&&!readOnly&&!systemReferencesIsolated&&!gaming&&!desktopSessionLocked&&desktopNotificationsActive&&!SystemParameters.HighContrast;
    private bool StandbyMotionOff=>RenderedStudioAppearance.ReduceMotion||!SystemParameters.ClientAreaAnimation;

    private void InitializeStandby()
    {
        standbyStore=new(store);
        standbyTick.Tick+=StandbyRuntimeTick;
        standbyPreviewTick.Tick+=(_,_)=>{
            if(standbyPreview is null||!StandbyPane.IsVisible||!IsVisible||WindowState==WindowState.Minimized){standbyPreviewTick.Stop();return;}
            standbyPreview.AnimateFrame();
            if(Environment.TickCount64>=standbyPreviewNextUpdate){standbyPreviewNextUpdate=Environment.TickCount64+1000;standbyPreview.Update(DateTime.Now,null);}
        };
        StandbyPane.IsVisibleChanged+=(_,_)=>{
            if(StandbyPane.IsVisible)OpenStandbyEditor();
            else {ReleaseStandbyPreview();if(!standbyArmed&&!standbyPendingManual&&standbyWindows.Count==0)RevokeStandbyNotifications();}
        };
        IsVisibleChanged+=(_,_)=>{if(!IsVisible)ReleaseStandbyPreview();else if(StandbyPane.IsVisible)RenderStandbyPreview();};
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Minimized)ReleaseStandbyPreview();else if(StandbyPane.IsVisible&&IsVisible)RenderStandbyPreview();};
        Closed+=(_,_)=>{standbyClosing=true;StopStandby("StandBy остановлен.");ReleaseStandbyPreview();};
    }
    private void ReleaseStandbyPreview(){standbyPreviewTick.Stop();StandbyPreviewBox.Child=null;standbyPreview=null;}
    private void OpenStandbyEditor()
    {
        if(standbyStore is null||standbyInternal)return;
        // A dirty draft stays local until Apply; switching page does not commit.
        if(standbyDirty&&standbyDraft is not null){RenderStandbyPreview();return;}
        if(standbyArmed||standbyPendingManual||standbyWindows.Count!=0)StopStandby("Открыт редактор StandBy. Включи режим заново.");
        var inspection=safeMode||readOnly||systemReferencesIsolated?null:standbyStore.Inspect();
        standbyBasis=inspection?.Snapshot;
        standbyInternal=true;
        try
        {
            StandbyPreset.ItemsSource=StandbyLayout.Presets;
            StandbyFont.ItemsSource=StandbyLayout.Fonts;
            var displays=StandbyDisplays();
            var items=displays.Select((d,i)=>new ComboBoxItem{Tag=d.Name,Content=$"Экран {i+1} · {d.Bounds.Right-d.Bounds.Left} × {d.Bounds.Bottom-d.Bounds.Top}"+(d.Primary?" · основной":"")}).ToArray();
            StandbyDisplay.ItemsSource=items;
            StandbyDisplay.SelectedItem=items.FirstOrDefault(x=>Equals(x.Tag,standbySelected))??items.FirstOrDefault();
            standbySelected=(StandbyDisplay.SelectedItem as ComboBoxItem)?.Tag as string;
            StandbyIdle.Value=standbyBasis?.Document.IdleMinutes??5;
            standbyDraft=standbySelected is { } display?standbyBasis?.Document.Screens.FirstOrDefault(s=>s.Display==display)??StandbyLayout.Default(display):null;
            LoadStandbyControls();
            StandbyStatus.Text=standbyBasis is null?"Настройки недоступны. Прежние файлы не изменяются.":"Выбери экран, оформи и сохрани.";
        }
        finally{standbyInternal=false;}
        RenderStandbyPreview();
        UpdateStandbyAvailability();
    }
    private void LoadStandbyControls()
    {
        if(standbyDraft is not { } draft)return;
        StandbyPreset.SelectedItem=draft.Preset;
        StandbyFont.SelectedItem=draft.ClockFont;
        StandbyColor.Text=draft.ClockColor;
        StandbySize.Value=draft.ClockSize;
        string? selected=(StandbyResizeTarget.SelectedItem as ComboBoxItem)?.Tag as string;
        StandbyResizeTarget.ItemsSource=draft.Tiles.Where(t=>t.Visible).Select(t=>new ComboBoxItem{Tag=t.Kind,Content=StandbyNames[StandbyLayout.Kinds.IndexOf(t.Kind)]}).ToArray();
        StandbyResizeTarget.SelectedItem=StandbyResizeTarget.Items.OfType<ComboBoxItem>().FirstOrDefault(t=>Equals(t.Tag,selected))??StandbyResizeTarget.Items.OfType<ComboBoxItem>().FirstOrDefault();
        StandbyAnimate.IsChecked=draft.Animate;
        StandbyNotifications.IsChecked=draft.Notifications;
        StandbyTileToggles.Children.Clear();
        for(int i=0;i<StandbyNames.Length;i++)
        {
            var key=StandbyLayout.Kinds[i];var tile=draft.Tiles.Single(t=>t.Kind==key);
            var button=new CheckBox{Content=StandbyNames[i],Tag=key,IsChecked=tile.Visible,Margin=new Thickness(0,0,14,7)};
            button.Click+=ToggleStandbyTile;StandbyTileToggles.Children.Add(button);
        }
    }
    private void StandbyScreenChanged(object sender,SelectionChangedEventArgs e)
    {
        if(standbyInternal||standbyStore is null||StandbyDisplay.SelectedItem is not ComboBoxItem{Tag:string display})return;
        if(standbyDirty){standbyInternal=true;StandbyDisplay.SelectedItem=StandbyDisplay.Items.OfType<ComboBoxItem>().FirstOrDefault(c=>Equals(c.Tag,standbySelected));
            standbyInternal=false;StandbyStatus.Text="Сначала сохрани или отмени изменения текущего экрана.";return;}
        StopStandby("Выбор экрана изменён. Включи режим заново.");
        standbySelected=display;
        standbyDraft=standbyBasis?.Document.Screens.FirstOrDefault(s=>s.Display==display)??StandbyLayout.Default(display);
        standbyInternal=true;try{LoadStandbyControls();}finally{standbyInternal=false;}
        RenderStandbyPreview();UpdateStandbyAvailability();
    }
    private void StandbyStyleChanged(object sender,RoutedEventArgs e)
    {
        if(standbyInternal||standbyDraft is not { } draft||!StandbyReady)return;
        if(StandbyPreset.SelectedItem is not string preset||StandbyFont.SelectedItem is not string font)return;
        // Preset switches palette/motion; preserve all placements.
        var color=StandbyColor.Text.Trim();
        if(sender==StandbyPreset&&preset!=draft.Preset)
        {
            var defaults=StandbyLayout.Default(draft.Display,preset);
            color=defaults.ClockColor;standbyInternal=true;StandbyColor.Text=color;StandbyAnimate.IsChecked=defaults.Animate;standbyInternal=false;
        }
        if(!StandbyLayout.ValidColor(color)){MarkStandbyDirty();StandbyStatus.Text="Цвет: #RRGGBB.";return;}
        var candidate=draft with{Preset=preset,ClockFont=font,ClockColor=color,ClockSize=(int)StandbySize.Value,
            Animate=StandbyAnimate.IsChecked==true,Notifications=StandbyNotifications.IsChecked==true};
        if(!StandbyLayout.ValidScreen(candidate)){standbyInternal=true;StandbyNotifications.IsChecked=draft.Notifications;standbyInternal=false;
            StandbyStatus.Text="Освободи нижний центр для стопки уведомлений.";return;}
        standbyDraft=candidate;MarkStandbyDirty();RenderStandbyPreview();
    }
    private void StandbyColorChanged(object sender,TextChangedEventArgs e)=>StandbyStyleChanged(sender,e);
    private void StandbyIdleChanged(object sender,RoutedPropertyChangedEventArgs<double> e)
    {if(!standbyInternal&&standbyDraft is not null&&StandbyReady)MarkStandbyDirty();}
    private void ToggleStandbyTile(object sender,RoutedEventArgs e)
    {
        if(standbyInternal||!StandbyReady||standbyDraft is not {} draft||sender is not CheckBox{Tag:string kind} box)return;
        var candidate=StandbyLayout.Toggle(draft,kind,box.IsChecked==true);
        if(candidate is null){box.IsChecked=!(box.IsChecked==true);StandbyStatus.Text="Освободи место для виджета.";return;}
        standbyDraft=candidate;
        standbyInternal=true;try{LoadStandbyControls();}finally{standbyInternal=false;}
        MarkStandbyDirty();RenderStandbyPreview();
    }
    private void ResizeStandbyTile(object sender,RoutedEventArgs e)
    {
        if(!StandbyReady||standbyBasis is null||standbyDraft is not {} draft||
            StandbyResizeTarget.SelectedItem is not ComboBoxItem{Tag:string kind}||sender is not Button{Tag:string operation})return;
        var tile=draft.Tiles.Single(t=>t.Kind==kind);
        int dx=operation=="wide"?20:operation=="narrow"?-20:0,dy=operation=="tall"?10:operation=="short"?-10:0;
        var candidate=StandbyLayout.Resize(draft,kind,tile.Width+dx,tile.Height+dy);
        if(candidate is null){StandbyStatus.Text="Размер не изменён: граница или перекрытие.";return;}
        standbyDraft=candidate;MarkStandbyDirty();RenderStandbyPreview();
    }
    private void MarkStandbyDirty()
    {
        standbyDirty=true;StopStandby("Изменения не сохранены.");UpdateStandbyAvailability();
    }
    private void RenderStandbyPreview()
    {
        if(standbyDraft is null||!StandbyPane.IsVisible)return;
        standbyPreview=new(standbyDraft,true,StandbyMotionOff,(basis,kind,x,y)=>{
            if(!StandbyReady||standbyBasis is null||standbyDraft!=basis)return null;
            var candidate=StandbyLayout.Move(basis,kind,x,y);
            if(candidate is null){StandbyStatus.Text="Сохранено прежнее положение: виджеты перекрываются.";return null;}
            standbyDraft=candidate;MarkStandbyDirty();return candidate;
        });
        StandbyPreviewBox.Child=standbyPreview;
        standbyPreviewNextUpdate=0;standbyPreviewTick.Interval=standbyDraft.Animate&&!StandbyMotionOff?TimeSpan.FromMilliseconds(125):TimeSpan.FromSeconds(1);
        if(IsVisible&&WindowState!=WindowState.Minimized&&!SystemParameters.HighContrast)standbyPreviewTick.Start();
    }
    private void UpdateStandbyAvailability()
    {
        bool edit=StandbyReady&&standbyBasis is not null&&standbyDraft is not null;
        StandbyDisplay.IsEnabled=edit;
        StandbyEditorControls.IsEnabled=edit;StandbyIdle.IsEnabled=edit;
        StandbySave.IsEnabled=edit&&standbyDirty&&StandbyLayout.ValidColor(StandbyColor.Text.Trim());
        StandbyDiscard.IsEnabled=standbyDirty;
        StandbyManualButton.IsEnabled=edit&&!standbyDirty&&!standbyPendingManual&&standbyWindows.Count==0;
        StandbyArm.IsEnabled=edit&&!standbyDirty&&!standbyPendingManual&&standbyWindows.Count==0;
        StandbyStop.IsEnabled=standbyArmed||standbyPendingManual||standbyWindows.Count!=0;
        StandbyAllDisplays.IsEnabled=edit&&!standbyArmed&&!standbyPendingManual&&standbyWindows.Count==0;
        UpdateStandbyNotificationControls();
    }
    private void SaveStandby(object sender,RoutedEventArgs e)
    {
        if(!StandbyReady||!standbyDirty||standbyStore is null||standbyBasis is null||standbyDraft is null||
            !StandbyLayout.ValidColor(StandbyColor.Text.Trim()))return;
        if(StandbyLayout.SetScreen(standbyBasis.Document,standbyDraft,(int)StandbyIdle.Value) is not { } next)return;
        var result=standbyStore.Save(standbyBasis,next);
        if((result.Outcome is CatalogOutcome.Saved or CatalogOutcome.Unchanged)&&result.Snapshot is { } latest)
        {
            standbyBasis=latest;standbyDirty=false;StandbyStatus.Text="Композиция сохранена. Автозапуск выключен.";
        }
        else {StandbyStatus.Text="Сохранение не выполнено. Прежняя композиция не перезаписывается вслепую.";standbyBasis=null;}
        UpdateStandbyAvailability();
    }
    private void DiscardStandby(object sender,RoutedEventArgs e){standbyDirty=false;OpenStandbyEditor();}
    private void ResetStandby(object sender,RoutedEventArgs e)
    {
        if(!StandbyReady||standbyDraft is null)return;
        standbyDraft=StandbyLayout.Default(standbyDraft.Display,standbyDraft.Preset);
        standbyInternal=true;try{LoadStandbyControls();}finally{standbyInternal=false;}
        MarkStandbyDirty();RenderStandbyPreview();
    }

    private static DesktopMonitorLayout[] StandbyDisplays()=>Forms.Screen.AllScreens.OrderByDescending(s=>s.Primary).ThenBy(s=>s.DeviceName)
        .Select(s=>new DesktopMonitorLayout(s.DeviceName,new(s.Bounds.Left,s.Bounds.Top,s.Bounds.Right,s.Bounds.Bottom),
            new(s.WorkingArea.Left,s.WorkingArea.Top,s.WorkingArea.Right,s.WorkingArea.Bottom),s.Primary)).ToArray();
    private bool CaptureStandbyTargets()
    {
        standbyAnchors=[];
        if(standbySelected is null)return false;
        var layout=StandbyDisplays();
        if(layout.Length is <1 or >StandbyLayout.MaximumScreens)return false;
        var desired=StandbyAllDisplays.IsChecked==true?layout.Select(s=>s.Name).ToArray():[standbySelected];
        foreach(var display in desired)
        {
            if(DesktopEffectDisplayAnchor.TryCreate(display,layout) is not { } target)return false;
            standbyAnchors=[..standbyAnchors,target];
        }
        return standbyAnchors.Length>0;
    }
    private bool StandbyTargetsCurrent()
    {
        var observation=StandbyDisplays();
        return standbyAnchors.Length>0&&standbyAnchors.All(a=>a.Matches(observation));
    }
    private bool StandbyProfileCurrent()
    {
        if(standbyStore is not null&&standbyBasis is not null&&standbyStore.IsCurrent(standbyBasis))return true;
        standbyBasis=null;
        StopStandby("StandBy отключён: сохранённая композиция изменилась или недоступна.");
        return false;
    }
    private bool StandbyGate(uint? last,bool idle)
    {
        // Both manual and auto require confirmed Explorer desktop foreground.
        // No arbitrary app, full-screen game or movie is covered.
        if(!StandbyReady||standbyBasis is null||standbyDraft is null||standbyDirty)return false;
        bool active=StandbyWindows.LocalActiveDesktop(),notifications=active&&StandbyWindows.AcceptsNotifications();
        bool foreground=notifications&&StandbyWindows.ForegroundSafe();
        bool topology=foreground&&StandbyTargetsCurrent();
        if(topology&&standbyAnchors.Any(a=>FullScreenForeground(a.Selected.Name)))foreground=false;
        return StandbyAdmission.MayShow(true,active,active,notifications,foreground,topology,gaming,idle,last,StandbyWindows.Tick,
            standbyBasis.Document.IdleMinutes);
    }
    private void ManualStandby(object sender,RoutedEventArgs e)
    {
        StopStandby("",preserveNotificationGrant:true);
        try
        {
            if(!StandbyReady||standbyDirty||!StandbyProfileCurrent()||!CaptureStandbyTargets()||!StandbyWindows.LocalActiveDesktop())
            {RevokeStandbyNotifications();StandbyStatus.Text="StandBy не запущен: среда не подтверждена безопасной.";return;}
            // Explicit transition: never put a click-through layer over a
            // hidden active Studio control. User switches to desktop.
            standbyLease=StandbyLiveLease.TryAcquire();
            if(standbyLease is null){RevokeStandbyNotifications();StandbyStatus.Text="StandBy уже используется другим процессом.";return;}
            standbyProfileCheckAt=Environment.TickCount64+2500;standbyManual=true;standbyPendingManual=true;standbyManualDeadline=Environment.TickCount64+30_000;standbyTick.Start();
            StandbyStatus.Text="Перейди на рабочий стол (Win+D). Показ начнётся после короткой паузы, не позднее 30 с.";
            UpdateStandbyAvailability();
        }
        catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {StopStandby("StandBy не запущен: окно недоступно.");}
    }
    private void ArmStandby(object sender,RoutedEventArgs e)
    {
        StopStandby("",preserveNotificationGrant:true);
        try
        {
            if(!StandbyReady||standbyDirty||!StandbyProfileCurrent()||!CaptureStandbyTargets()||
                !StandbyWindows.LocalActiveDesktop())
            {RevokeStandbyNotifications();StandbyStatus.Text="Автоматический режим недоступен.";return;}
            standbyLease=StandbyLiveLease.TryAcquire();
            if(standbyLease is null){RevokeStandbyNotifications();StandbyStatus.Text="StandBy уже используется другим процессом.";return;}
            standbyProfileCheckAt=Environment.TickCount64+2500;standbyArmed=true;standbyLastAttempt=null;standbyTick.Start();
            StandbyStatus.Text=$"Ожидание {standbyBasis!.Document.IdleMinutes} мин. Только на обычном рабочем столе; до закрытия NEXORA.";
            UpdateStandbyAvailability();
        }
        catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {StopStandby("Автоматический режим недоступен.");}
    }
    private void StopStandbyClick(object sender,RoutedEventArgs e){standbyRetireAttempts=0;StopStandby("StandBy отключён.");}
    private void OpenStandbyWindows(uint last)
    {
        standbyPendingManual=false;
        if(!StandbyProfileCurrent())return;
        standbyInput=last;standbyNextUpdate=0;
        foreach(var anchor in standbyAnchors)
        {
            if(!StandbyProfileCurrent())return;
            var profile=standbyBasis!.Document.Screens.FirstOrDefault(s=>s.Display==anchor.Selected.Name)??StandbyLayout.Default(anchor.Selected.Name);
            var window=new StandbyWindow(anchor,profile,StandbyMotionOff);
            standbyWindows.Add(window);
            if(!StandbyGate(last,!standbyManual)||StandbyWindows.LastInput()!=last||!window.TryShowPassThrough()||StandbyWindows.LastInput()!=last||!StandbyGate(last,!standbyManual))
            {StopStandby("Показ отменён: изменился ввод или окно недоступно.");return;}
        }
        standbyTick.Start();UpdateStandbyAvailability();
        StandbyStatus.Text="StandBy открыт. Ввод проходит на рабочий стол Windows и закрывает StandBy.";
    }
    private void StandbyRuntimeTick(object? sender,EventArgs e)
    {
        try
        {
            if(standbyRetirePending)
            {
                if(standbyClosing||Dispatcher.HasShutdownStarted||standbyRetireAttempts>=StandbyRetireLimit)
                {standbyTick.Stop();return;}
                standbyRetireAttempts++;
                if(CloseStandbyWindows())
                {standbyRetirePending=false;standbyRetireAttempts=0;standbyLease?.Dispose();standbyLease=null;standbyTick.Stop();UpdateStandbyAvailability();StandbyStatus.Text="StandBy закрыт после повторной проверки.";}
                else if(standbyRetireAttempts>=StandbyRetireLimit)
                {standbyTick.Stop();StandbyStatus.Text="Закрытие NEXORA StandBy не подтверждено. Повторный запуск заблокирован; выйди из NEXORA через трей.";}
                return;
            }
            if(!StandbyReady||!StandbyTargetsCurrent()||!StandbyWindows.LocalActiveDesktop())
            {StopStandby("StandBy отключён: изменилась сессия или экран.");return;}
            if(Environment.TickCount64>=standbyProfileCheckAt)
            {
                if(!StandbyProfileCurrent())return;
                standbyProfileCheckAt=Environment.TickCount64+2500;
            }
            uint? last=StandbyWindows.LastInput();
            if(last is null){StopStandby("StandBy отключён: ввод недоступен.");return;}
            if(standbyWindows.Count>0)
            {
                if(StandbyAdmission.MustRetire(StandbyGate(last,!standbyManual)&&standbyWindows.All(w=>w.Current()),last,standbyInput))
                {
                    bool keepArmed=standbyArmed&&last!=standbyInput&&StandbyReady&&StandbyTargetsCurrent();
                    if(!CloseStandbyWindows()){standbyRetirePending=true;standbyRetireAttempts=1;StopStandby("Закрытие StandBy не подтверждено.");return;}
                    standbyManual=false;
                    if(!keepArmed)StopStandby("StandBy закрыт.");
                    else{StandbyStatus.Text="StandBy закрыт. Ожидание следующего простоя.";UpdateStandbyAvailability();}
                    return;
                }
                ExpireVisibleStandbyNotifications();
                foreach(var window in standbyWindows)window.Surface.AnimateFrame();
                if(Environment.TickCount64>=standbyNextUpdate)
                {
                    standbyNextUpdate=Environment.TickCount64+2500;
                    var weather=standbyWeatherEpoch==homeWeatherEpoch&&DateTime.UtcNow-standbyWeatherAt is var age&&
                        age>=TimeSpan.Zero&&age<=TimeSpan.FromMinutes(30)?standbyWeather:null;
                    foreach(var window in standbyWindows)window.Surface.Update(DateTime.Now,weather);
                    RefreshVisibleStandbyNotifications();
                }
                return;
            }
            if(standbyPendingManual)
            {
                if(Environment.TickCount64>=standbyManualDeadline){StopStandby("Показ отменён: обычный рабочий стол не подтверждён. "+StandbyWindows.ManualGateSummary());return;}
                if(unchecked(StandbyWindows.Tick-last.Value)>=800&&StandbyGate(last,false))OpenStandbyWindows(last.Value);
                return;
            }
            if(standbyArmed&&last!=standbyLastAttempt&&StandbyGate(last,true))
            {standbyLastAttempt=last;OpenStandbyWindows(last.Value);}
        }
        catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException or NotSupportedException)
        {StopStandby("StandBy отключён: источник недоступен.");}
    }
    private bool CloseStandbyWindows()
    {
        SuspendStandbyNotifications();
        foreach(var window in standbyWindows.ToArray())
        {
            try{if(!window.Retired)window.Close();if(window.NativeRetired)standbyWindows.Remove(window);}
            catch(Exception e)when(e is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException)
            {
                // A failed retirement is never reported as success. Attempt to
                // hide exactly our own surface without interrupting other windows.
                try{if(window.IsVisible)window.Hide();}
                catch(Exception x)when(x is InvalidOperationException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.ExternalException){}
            }
        }
        return standbyWindows.Count==0;
    }
    private void StopStandby(string reason,bool preserveNotificationGrant=false)
    {
        if(!preserveNotificationGrant)RevokeStandbyNotifications();
        standbyArmed=standbyManual=standbyPendingManual=false;standbyTick.Stop();
        if(!standbyRetirePending)standbyRetireAttempts=0;
        if(standbyRetireAttempts<StandbyRetireLimit||standbyClosing||Dispatcher.HasShutdownStarted)
        {
            standbyRetireAttempts++;
            standbyRetirePending=!CloseStandbyWindows();
        }
        standbyAnchors=[];standbyLastAttempt=null;
        if(standbyRetirePending)
        {
            reason="Закрытие NEXORA StandBy не подтверждено. Повторный запуск заблокирован.";
            if(!standbyClosing&&!Dispatcher.HasShutdownStarted&&standbyRetireAttempts<StandbyRetireLimit)standbyTick.Start();
        }
        else {standbyRetireAttempts=0;standbyLease?.Dispose();standbyLease=null;}
        if(StandbyStatus is not null&&reason.Length>0)StandbyStatus.Text=reason;
        if(standbyStore is not null&&!standbyClosing&&!Dispatcher.HasShutdownStarted)UpdateStandbyAvailability();
    }
    // Session/display/power events revoke rather than automatically re-arm.
    private void StandbyBoundary()
    {
        if(standbyStore is null)return;
        StopStandby("StandBy отключён: изменилась среда.");
        ReleaseStandbyPreview();
        if(StandbyReady&&StandbyPane.IsVisible&&IsVisible&&!standbyDirty)OpenStandbyEditor();
    }
}
