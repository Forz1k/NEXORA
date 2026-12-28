using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using Nexora.Core;
using Forms = System.Windows.Forms;

namespace Nexora.App;

public partial class MainWindow
{
    private enum SmartPower { NotRequested, Ac, Battery, NoBattery, Unavailable }
    private readonly List<ModePreviewRule> smartDraft = [new("night", ModeTrigger.LocalTime, 50, new(22,0), new(6,0))];
    private readonly DispatcherTimer smartMinute = new(DispatcherPriority.Background);
    private SmartModeSession? smartSession;
    private ModePreviewRule? smartWinner;
    private Preferences? smartWindowAppearance;
    private ResourceDictionary? smartWindowResources;
    private TimeProvider smartClock = TimeProvider.System;
    private Func<SmartPower>? smartHostedPower; // compiled private owned QA seam only
    private bool smartInitialized, smartEditing, smartTimeSubscribed, smartEvaluating, smartClosing, smartTimeCleanupFailed;
    private string smartStatus = "Выключено. Правила действуют только после явного включения в текущей Studio.";
    private string smartSources = "Источники не запрашиваются, пока автоматическое оформление выключено.";

    // Separate effective values and window-local resources. The saved prefs,
    // base accent input, Application.Resources and every other window/worker
    // remain the ordinary, independent profile. Never call Change to render.
    private Preferences RenderedStudioAppearance => smartWindowAppearance ?? prefs;
    private string RenderedStudioAccentChoice => smartWindowAppearance?.Accent ?? StudioAccentChoice;
    private ResourceDictionary StudioThemeResources => smartWindowResources ?? System.Windows.Application.Current.Resources;
    private bool CanRunSmartModes => smartInitialized && ready && !smartClosing && !smartTimeCleanupFailed && !safeMode && !readOnly && !gaming &&
        desktopNotificationsActive && !desktopSessionLocked && IsVisible && WindowState != WindowState.Minimized && !SystemParameters.HighContrast;
    private bool CanEditSmartModes => CanRunSmartModes && ModesPage.IsVisible && smartSession is null;

    private void InitializeSmartModes()
    {
        smartInitialized = true;
        smartMinute.Tick += SmartMinuteElapsed;
        Closing += (_,_) => StopSmartModes("Автоматическое оформление остановлено при закрытии окна.");
        Closed += (_,_) => { smartClosing = true; StopSmartModes("Автоматическое оформление остановлено при закрытии окна."); smartMinute.Tick -= SmartMinuteElapsed; };
        RefreshSmartRuleList(0);
        RefreshSmartModesAvailability();
    }

    private void RefreshSmartModesAvailability()
    {
        if (!smartInitialized || smartClosing) return;
        if (smartSession is not null && !CanRunSmartModes)
            StopSmartModes("Автоматическое оформление остановлено: окно скрыто, система заблокирована или режим недоступен.");
        else RenderSmartModes();
    }

    private string DescribeSmartRule(ModePreviewRule rule)
    {
        string name = TranslateStudio(ModePresetCatalog.Find(rule.ProfileId)!.Name);
        string condition = rule.Trigger == ModeTrigger.LocalTime
            ? $"{rule.StartsAt!.Value.ToString("HH:mm",CultureInfo.InvariantCulture)}–{rule.EndsAt!.Value.ToString("HH:mm",CultureInfo.InvariantCulture)}"
            : TranslateStudio("От батареи");
        return $"{name} · {condition} · {TranslateStudio("Приоритет")} {rule.Priority}";
    }
    private void RenderSmartModes()
    {
        if (!smartInitialized || smartClosing) return;
        bool editable = CanEditSmartModes;
        SmartModeList.IsEnabled = SmartModePreset.IsEnabled = SmartModeTrigger.IsEnabled = SmartModePriority.IsEnabled = editable;
        bool time = (SmartModeTrigger.SelectedItem as ComboBoxItem)?.Tag as string == "time";
        SmartModeStart.IsEnabled = SmartModeEnd.IsEnabled = editable && time;
        SmartModeAdd.IsEnabled = editable && smartDraft.Count < SmartModeSession.MaximumRules;
        SmartModeUpdate.IsEnabled = SmartModeRemove.IsEnabled = editable && SmartModeList.SelectedIndex >= 0;
        SmartModeEnable.IsEnabled = editable && smartDraft.Count > 0;
        SmartModeStop.IsEnabled = smartSession is not null;
        SmartModesBanner.Visibility = smartSession is null ? Visibility.Collapsed : Visibility.Visible;
        SmartModesGlobalStatus.Text = smartWinner is {} winner
            ? TranslateStudio("Smart Modes · временно:") + " " + DescribeSmartRule(winner)
            : TranslateStudio("Smart Modes · включено, нет совпавшего правила");
        SmartModeStatus.Text = TranslateStudio(smartStatus);
        SmartModeSources.Text = TranslateStudio(smartSources);
    }
    private void RefreshSmartRuleList(int index)
    {
        smartEditing=true;
        try
        {
            SmartModeList.ItemsSource=smartDraft.Select(DescribeSmartRule).ToArray();
            SmartModeList.SelectedIndex=Math.Clamp(index,-1,smartDraft.Count-1);
        }
        finally {smartEditing=false;}
        LoadSmartRuleSelection();
        RenderSmartModes();
    }
    private void LoadSmartRuleSelection()
    {
        if (SmartModeList.SelectedIndex is var index && index>=0 && index<smartDraft.Count)
        {
            var rule=smartDraft[index];
            smartEditing=true;
            try
            {
                SmartModePreset.SelectedItem=SmartModePreset.Items.OfType<ComboBoxItem>().Single(x=>Equals(x.Tag,rule.ProfileId));
                SmartModeTrigger.SelectedIndex=rule.Trigger==ModeTrigger.LocalTime?0:1;
                SmartModePriority.Text=rule.Priority.ToString(CultureInfo.InvariantCulture);
                SmartModeStart.Text=rule.StartsAt?.ToString("HH:mm",CultureInfo.InvariantCulture)??"22:00";
                SmartModeEnd.Text=rule.EndsAt?.ToString("HH:mm",CultureInfo.InvariantCulture)??"06:00";
            }
            finally {smartEditing=false;}
        }
    }
    private void SmartModeSelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if (!smartInitialized || smartEditing) return;
        LoadSmartRuleSelection();RenderSmartModes();
    }
    private void SmartModeTriggerChanged(object sender,SelectionChangedEventArgs e)
    { if (smartInitialized && !smartEditing) RenderSmartModes(); }
    private static TimeOnly? ParseSmartMinute(string text)
    {
        if (text.Length!=5 || text[2]!=':' || !char.IsAsciiDigit(text[0]) || !char.IsAsciiDigit(text[1]) ||
            !char.IsAsciiDigit(text[3]) || !char.IsAsciiDigit(text[4])) return null;
        return TimeOnly.TryParseExact(text,"HH:mm",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)?time:null;
    }
    private ModePreviewRule? SmartRuleFromEditor()
    {
        if (!CanEditSmartModes || (SmartModePreset.SelectedItem as ComboBoxItem)?.Tag is not string profile ||
            !int.TryParse(SmartModePriority.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int priority)) return null;
        string? kind=(SmartModeTrigger.SelectedItem as ComboBoxItem)?.Tag as string;
        ModePreviewRule? rule=kind switch
        {
            "time"=>new ModePreviewRule(profile,ModeTrigger.LocalTime,priority,ParseSmartMinute(SmartModeStart.Text),ParseSmartMinute(SmartModeEnd.Text)),
            "battery"=>new ModePreviewRule(profile,ModeTrigger.OnBattery,priority),
            _=>null
        };
        return rule is {} candidate && SmartModeSession.ValidRule(candidate)?candidate:null;
    }
    private void EditSmartRule(object sender,RoutedEventArgs e)
    {
        if (!CanEditSmartModes) return;
        bool add=ReferenceEquals(sender,SmartModeAdd);
        int index=add?smartDraft.Count:SmartModeList.SelectedIndex;
        if (add?index>=SmartModeSession.MaximumRules:index<0||index>=smartDraft.Count) return;
        if (SmartRuleFromEditor() is not {} rule || smartDraft.Where((_,i)=>add||i!=index).Contains(rule))
        {smartStatus="Проверь время ЧЧ:ММ (разные границы), приоритет 0–100 и отсутствие дубликатов.";RenderSmartModes();return;}
        if (add) smartDraft.Add(rule);else smartDraft[index]=rule;
        smartStatus="Черновик правил изменён только для текущей Studio.";
        RefreshSmartRuleList(index);
    }
    private void RemoveSmartRule(object sender,RoutedEventArgs e)
    {
        int index=SmartModeList.SelectedIndex;
        if (!CanEditSmartModes||index<0||index>=smartDraft.Count)return;
        smartDraft.RemoveAt(index);smartStatus="Правило убрано только из текущего черновика.";RefreshSmartRuleList(Math.Min(index,smartDraft.Count-1));
    }

    private void EnableSmartModes(object sender,RoutedEventArgs e)
    {
        if (!CanEditSmartModes||SmartModeSession.Create(smartDraft,prefs) is not {} candidate)return;
        CancelWorkflowForManualChange();
        smartSession=candidate;
        RefreshWorkflowAvailability();
        if(candidate.HasTime)
        {
            try{SystemEvents.TimeChanged+=SmartSystemTimeChanged;smartTimeSubscribed=true;}
            catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException or NotSupportedException)
            {StopSmartModes("Автоматическое оформление недоступно: уведомления об изменении времени.");return;}
        }
        EvaluateSmartModes();
    }
    private void StopSmartModesClicked(object sender,RoutedEventArgs e)=>StopSmartModes("Автоматическое оформление отключено. Возвращён сохранённый вид.");
    private void SmartSystemTimeChanged(object? sender,EventArgs e)
    {
        if(Dispatcher.HasShutdownStarted)return;
        _=Dispatcher.BeginInvoke((Action)(()=>{if(smartSession?.HasTime==true)EvaluateSmartModes();}));
    }
    private void SmartMinuteElapsed(object? sender,EventArgs e)
    {smartMinute.Stop();if(smartSession?.HasTime==true)EvaluateSmartModes();}
    private void RefreshSmartModesPower()
    {if(smartSession?.HasBattery==true)EvaluateSmartModes();}
    private SmartPower ReadSmartPower()
    {
        if(smartHostedPower is not null)return smartHostedPower();
        try
        {
            var status=Forms.SystemInformation.PowerStatus;
            var battery=status.BatteryChargeStatus;
            if(battery==Forms.BatteryChargeStatus.Unknown)return SmartPower.Unavailable;
            if(battery==Forms.BatteryChargeStatus.NoSystemBattery)return SmartPower.NoBattery;
            if((battery&Forms.BatteryChargeStatus.NoSystemBattery)!=0)return SmartPower.Unavailable;
            return status.PowerLineStatus switch
            {
                Forms.PowerLineStatus.Online=>SmartPower.Ac,
                Forms.PowerLineStatus.Offline=>SmartPower.Battery,
                _=>SmartPower.Unavailable
            };
        }
        catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or UnauthorizedAccessException or System.Security.SecurityException)
        {return SmartPower.Unavailable;}
    }
    private DateTimeOffset? ReadSmartTime()
    {
        try{return smartClock.GetLocalNow();}
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or InvalidTimeZoneException or TimeZoneNotFoundException){return null;}
    }
    private bool SmartStoredProfileMatches()
    {
        try
        {
            // Only the existing local profile and its known backup. No
            // redirected/remote profile observation or new arbitrary path.
            if(new DriveInfo(Path.GetPathRoot(store.FilePath)!).DriveType!=DriveType.Fixed)return false;
            WallpaperLibrary.RequireLocal(store.FilePath,false);
            WallpaperLibrary.RequireLocal(store.FilePath+".bak",false);
            var current=store.Load();
            return current.Status is (SettingsStatus.Loaded or SettingsStatus.Default)&&current.Value==prefs;
        }
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException or NotSupportedException){return false;}
    }
    private void EvaluateSmartModes()
    {
        if(smartSession is not {} session||smartEvaluating)return;
        smartEvaluating=true;smartMinute.Stop();
        try
        {
            if(!CanRunSmartModes){StopSmartModes("Автоматическое оформление остановлено: окно скрыто, система заблокирована или режим недоступен.");return;}
            DateTimeOffset? local=session.HasTime?ReadSmartTime():null;
            SmartPower power=session.HasBattery?ReadSmartPower():SmartPower.NotRequested;
            string localStatus=local is {} stamp?stamp.ToString("HH:mm",CultureInfo.InvariantCulture):
                TranslateStudio(session.HasTime?"недоступно":"не запрошено");
            string powerStatus=TranslateStudio(power switch {SmartPower.Ac=>"сеть AC",SmartPower.Battery=>"от батареи",SmartPower.NoBattery=>"батарея не обнаружена",SmartPower.NotRequested=>"не запрошено",_=>"недоступно"});
            smartSources=TranslateStudio("Местное время:")+" "+localStatus+" · "+TranslateStudio("Питание:")+" "+powerStatus;
            var input=new ModePreviewInputs(null,power switch{SmartPower.Ac or SmartPower.NoBattery=>false,SmartPower.Battery=>true,_=>null},
                local is {} time?TimeOnly.FromDateTime(time.DateTime):null);
            var decision=session.Evaluate(input,prefs,SmartStoredProfileMatches(),CanRunSmartModes);
            if(decision.State is SmartModeState.Conflict or SmartModeState.Unavailable or SmartModeState.Stopped)
            {StopSmartModes(decision.State==SmartModeState.Conflict?"Автоматическое оформление остановлено: сохранённый профиль изменился или недоступен.":
                "Автоматическое оформление остановлено: источник условия недоступен.",keepSources:true);return;}
            smartWinner=decision.Winner;
            if(!ApplySmartWindowAppearance(decision.Appearance)){StopSmartModes("Автоматическое оформление остановлено: не удалось отобразить временную тему.");return;}
            smartStatus=decision.State==SmartModeState.Overlay?"Временное оформление активно. Сохранённые настройки не менялись.":
                "Включено. Пока ни одно правило не совпало; используется сохранённый вид.";
            if(session.HasTime&&local is {} now&&ReferenceEquals(session,smartSession))
            {
                // Exactly one next-minute wake; a time-only rule does not
                // trigger per-frame work, and a battery-only session has no timer.
                long remaining=TimeSpan.TicksPerMinute-now.Ticks%TimeSpan.TicksPerMinute;
                smartMinute.Interval=TimeSpan.FromTicks(Math.Max(TimeSpan.TicksPerMillisecond*50,remaining));smartMinute.Start();
            }
            RenderSmartModes();
        }
        finally{smartEvaluating=false;}
    }
    private void RemoveSmartWindowResources()
    {
        var own=smartWindowResources;smartWindowResources=null;smartWindowAppearance=null;
        if(own is not null)Resources.MergedDictionaries.Remove(own);
    }
    private void RestoreSmartWindowVisuals()
    {
        // Dynamic resources fall back to the untouched App dictionary. Only
        // existing window-specific caption/motion controls need refresh.
        UpdateNativeCaption();
        RenderedThemeLabel.Text = StudioThemeLabel();
        if(!StudioMotionAvailable)StopStudioMotion();
        RefreshEffects();
    }
    private bool ApplySmartWindowAppearance(Preferences? next)
    {
        if(smartWindowAppearance==next)return true;
        RemoveSmartWindowResources();
        if(next is null){RestoreSmartWindowVisuals();return true;}
        smartWindowAppearance=next;
        var local=new ResourceDictionary();smartWindowResources=local;Resources.MergedDictionaries.Add(local);
        try{ApplyTheme();return true;}
        catch(Exception ex) when(ex is InvalidOperationException or ArgumentException or IOException or NotSupportedException)
        {RemoveSmartWindowResources();RestoreSmartWindowVisuals();return false;}
    }
    private void StopSmartModes(string reason,bool keepSources=false)
    {
        if(smartSession is null&&smartWindowResources is null&&!smartTimeSubscribed)return;
        smartSession?.Stop();smartSession=null;smartWinner=null;smartMinute.Stop();
        bool rendered=smartWindowResources is not null;RemoveSmartWindowResources();
        if(smartTimeSubscribed)
        {
            try{SystemEvents.TimeChanged-=SmartSystemTimeChanged;smartTimeSubscribed=false;smartTimeCleanupFailed=false;}
            catch(Exception ex) when(ex is InvalidOperationException or System.Runtime.InteropServices.ExternalException or NotSupportedException)
            {smartTimeCleanupFailed=true;}
        }
        if(rendered&&!smartClosing)RestoreSmartWindowVisuals();
        smartStatus=smartTimeCleanupFailed?"Оформление остановлено; отключение уведомлений не подтверждено. Закрой Studio.":reason;
        if(!keepSources)smartSources=TranslateStudio("Источники не запрашиваются, пока автоматическое оформление выключено.");
        RenderSmartModes();
        RefreshWorkflowAvailability();
    }
}
