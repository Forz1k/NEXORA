using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly List<AppearanceStep> sequenceDraft = [];
    private readonly Queue<string> sequenceHistory = new();
    private AppearanceSession? sequenceSession;
    private AppearancePreview? sequenceOffer;
    private (AppearanceSession Session, AppearancePreview Preview)? sequenceUndo;
    private bool syncingSequence;
    private bool? sequenceChoiceLanguage;
    private string? sequenceChoiceKind;
    // Set only by the existing isolated hosted QA scenario; no command-line or
    // configuration path can replace the production modal owner confirmation.
    private Func<string,bool>? sequenceHostedConsent;
    private bool CanEditSequence => ready && !safeMode && !readOnly && !gaming && desktopNotificationsActive && !desktopSessionLocked &&
        IsVisible && WindowState != WindowState.Minimized && ModesPage.IsVisible;
    private sealed record SequenceChoice(string Value,string Label);
    private string? SequenceKindValue => (SequenceKind.SelectedItem as ComboBoxItem)?.Tag as string;
    private AppearanceSequence? DraftSequence() => AppearanceSequence.Create(SequenceName.Text,sequenceDraft);

    private void RenderAppearanceSequence()
    {
        if (SequenceCard is null) return;
        bool can = CanEditSequence;
        if (sequenceOffer is not null && (!can || sequenceOffer.Before != prefs)) ClearSequenceOffer();
        if (sequenceUndo is { } undo && undo.Preview.After != prefs) sequenceUndo = null;
        if (SequenceValue.ItemsSource is null || sequenceChoiceLanguage!=studioOptions.English)
        {
            PopulateSequenceChoices();
            int selected=SequenceSteps.SelectedIndex;
            syncingSequence=true;
            try { SequenceSteps.ItemsSource=sequenceDraft.Select((step,i)=>$"{i+1}. {StepLabel(step)}").ToArray(); SequenceSteps.SelectedIndex=selected; }
            finally {syncingSequence=false;}
        }
        SequenceCard.IsEnabled = can;
        int index=SequenceSteps.SelectedIndex;
        SequenceAdd.IsEnabled = can && sequenceDraft.Count < AppearanceSequence.MaximumSteps;
        SequenceUp.IsEnabled = can && index>0;
        SequenceDown.IsEnabled = can && index>=0 && index<sequenceDraft.Count-1;
        SequenceRemove.IsEnabled = can && index>=0 && index<sequenceDraft.Count;
        SequenceNew.IsEnabled = can;
        SequenceImport.IsEnabled = can;
        SequencePreview.IsEnabled = SequenceExport.IsEnabled = can && DraftSequence() is not null;
        SequenceApply.IsEnabled = can && sequenceSession is not null && sequenceOffer is not null;
        SequenceUndo.IsEnabled = can && sequenceUndo is not null;
        RenderSequenceCatalog();
        UpdateReminderPreviewPresentation();
    }

    private void PopulateSequenceChoices()
    {
        if (SequenceValue is null || SequenceAccent is null) return;
        var kind=SequenceKindValue;
        string? selected=sequenceChoiceKind==kind?(SequenceValue.SelectedItem as SequenceChoice)?.Value:null;
        sequenceChoiceLanguage=studioOptions.English;sequenceChoiceKind=kind;
        (string Value,string Text)[] choices = kind switch {
            "preset"=>[("games","Игра"),("work","Работа"),("stream","Стрим"),("night","Ночь"),("music","Музыка")],
            "theme"=>[("Dark","Тёмная"),("Light","Светлая"),("System","Как в Windows")],
            "motion"=>[("reduce","Уменьшить движение"),("normal","Обычное движение")],
            _=>[]
        };
        var items=choices.Select(x=>new SequenceChoice(x.Value,TranslateStudio(x.Text))).ToArray();
        SequenceValue.ItemsSource=items;
        SequenceValue.DisplayMemberPath=nameof(SequenceChoice.Label);
        SequenceValue.SelectedItem=items.FirstOrDefault(x=>x.Value==selected)??items.FirstOrDefault();
        bool accent=SequenceKindValue=="accent";
        SequenceAccent.Visibility=accent?Visibility.Visible:Visibility.Collapsed;
        SequenceValue.Visibility=accent?Visibility.Collapsed:Visibility.Visible;
    }
    private void SequenceKindChanged(object sender,RoutedEventArgs e) { if (ready) PopulateSequenceChoices(); }
    private void SequenceNameChanged(object sender,RoutedEventArgs e) { if (ready && !syncingSequence) ClearSequenceOfferAndRefresh(); }
    private void SequenceStepSelected(object sender,RoutedEventArgs e) { if (ready && !syncingSequence) RenderAppearanceSequence(); }

    private string StepLabel(AppearanceStep step) => step.Kind switch {
        StepKind.Preset=>TranslateStudio("Готовый профиль")+": "+TranslateStudio(ModePresetCatalog.Find(step.Value)!.Name),
        StepKind.Theme=>TranslateStudio("Тема приложения")+": "+TranslateStudio(step.Value switch {"Dark"=>"Тёмная","Light"=>"Светлая",_=>"Как в Windows"}),
        StepKind.Accent=>TranslateStudio("Акцент")+": "+step.Value,
        _=>TranslateStudio(step.Value=="reduce"?"Уменьшить движение":"Обычное движение")
    };
    private string DescribeSequencePrefs(Preferences value) => TranslateStudio(value.Theme switch { "Dark"=>"Тёмная","Light"=>"Светлая",_=>"Как в Windows" })+
        " · "+value.Accent+" · "+TranslateStudio(value.ReduceMotion?"Уменьшить движение":"Обычное движение");
    private void SetSequenceSteps(int index)
    {
        syncingSequence=true;
        try {
            SequenceSteps.ItemsSource=sequenceDraft.Select((step,i)=>$"{i+1}. {StepLabel(step)}").ToArray();
            SequenceSteps.SelectedIndex=Math.Clamp(index,-1,sequenceDraft.Count-1);
        }
        finally {syncingSequence=false;}
        ClearSequenceOfferAndRefresh();
    }
    private void ClearSequenceOffer()
    {
        DropLocalCommandPreview();
        DropDailyPreview();
        if(reminderPreviewOrigin is {} reminder)
        {
            if(reminder.State==ReminderState.Reviewed)reminder.Cancel();
            reminderPreviewOrigin=null;reminderWake.Stop();UpdateReminderStatus();RenderReminderSchedules();
        }
        sequenceSession=null; sequenceOffer=null;
        if (SequencePreviewText is not null) SequencePreviewText.Text=TranslateStudio("Добавь шаги и открой предпросмотр.");
        UpdateReminderPreviewPresentation();
    }
    private void ClearSequenceOfferAndRefresh() { ClearSequenceOffer(); RenderAppearanceSequence(); }
    private void InvalidateAppearanceSequenceState()
    {
        sequenceUndo=null;
        ClearSequenceOffer();
        if (SequenceApply is not null) SequenceApply.IsEnabled=SequenceUndo.IsEnabled=false;
    }
    private void SequenceAddStep(object sender,RoutedEventArgs e)
    {
        if (!CanEditSequence || sequenceDraft.Count>=AppearanceSequence.MaximumSteps) return;
        string? value=SequenceKindValue=="accent"?SequenceAccent.Text:(SequenceValue.SelectedItem as SequenceChoice)?.Value;
        if (AppearanceStep.Parse(SequenceKindValue,value) is not { } step)
        {SequenceStatus.Text=TranslateStudio("Некорректное значение шага.");return;}
        sequenceDraft.Add(step); SetSequenceSteps(sequenceDraft.Count-1);
        SequenceStatus.Text=TranslateStudio("Черновик изменён; открой новый предпросмотр.");
    }
    private void SequenceMoveStep(object sender,RoutedEventArgs e)
    {
        int current=SequenceSteps.SelectedIndex;
        int offset=sender is Button {Tag:"up"}?-1:sender is Button {Tag:"down"}?1:0;
        int next=current+offset;
        if (!CanEditSequence || offset==0 || current<0 || current>=sequenceDraft.Count || next<0 || next>=sequenceDraft.Count) return;
        (sequenceDraft[current],sequenceDraft[next])=(sequenceDraft[next],sequenceDraft[current]);
        SetSequenceSteps(next);
    }
    private void SequenceRemoveStep(object sender,RoutedEventArgs e)
    {
        int selected=SequenceSteps.SelectedIndex;
        if (!CanEditSequence || selected<0 || selected>=sequenceDraft.Count) return;
        sequenceDraft.RemoveAt(selected); SetSequenceSteps(Math.Min(selected,sequenceDraft.Count-1));
    }
    private void SequenceNewDraft(object sender,RoutedEventArgs e)
    {
        if (!CanEditSequence) return;
        sequenceDraft.Clear(); SequenceName.Text=string.Empty; SetSequenceSteps(-1);
        SequenceStatus.Text=TranslateStudio("Новый черновик. Настройки не изменены.");
    }
    private bool LoadSequenceFile(string path)
    {
        if (!CanEditSequence || AppearanceSequenceFiles.Import(path) is not { } imported) return false;
        syncingSequence=true;
        try { SequenceName.Text=imported.Name; sequenceDraft.Clear(); sequenceDraft.AddRange(imported.Steps); }
        finally {syncingSequence=false;}
        SetSequenceSteps(0); return true;
    }
    private bool SaveSequenceFile(string path) => CanEditSequence && DraftSequence() is { } sequence && AppearanceSequenceFiles.ExportNew(path,sequence);
    private void SequenceImportClicked(object sender,RoutedEventArgs e)
    {
        if (!CanEditSequence) return;
        var dialog=new OpenFileDialog { Filter="NEXORA sequence|*.nexora-sequence.json", CheckFileExists=true,CheckPathExists=true,Multiselect=false };
        if (dialog.ShowDialog(this)!=true) return;
        SequenceStatus.Text=TranslateStudio(LoadSequenceFile(dialog.FileName)?"Сценарий открыт в черновике. Настройки не изменены.":"Не удалось открыть сценарий. Нужен локальный файл NEXORA до 4 КБ.");
    }
    private void SequenceExportClicked(object sender,RoutedEventArgs e)
    {
        if (!CanEditSequence || DraftSequence() is null) return;
        var dialog=new SaveFileDialog {Filter="NEXORA sequence|*.nexora-sequence.json",FileName="appearance.nexora-sequence.json",DefaultExt=AppearanceSequenceFiles.Extension,AddExtension=true,CheckPathExists=true,OverwritePrompt=false};
        if (dialog.ShowDialog(this)!=true) return;
        SequenceStatus.Text=TranslateStudio(SaveSequenceFile(dialog.FileName)?"Сценарий сохранён в новом файле.":"Файл сценария не сохранён. Выбери новое локальное имя.");
    }
    private void SequencePreviewClicked(object sender,RoutedEventArgs e)
    {
        if (!CanEditSequence || DraftSequence() is not { } draft) return;
        ClearSequenceOffer();
        var session=new AppearanceSession(store,TimeProvider.System,permitInitialDefault:true);
        var result=session.Preview(draft,out var preview);
        if (result!=SessionOutcome.Previewed || preview is null || preview.Before!=prefs)
        { RecordSequenceResult(result==SessionOutcome.Previewed?SessionOutcome.Conflict:result); RenderAppearanceSequence();return; }
        sequenceSession=session;sequenceOffer=preview;
        SequencePreviewText.Text=TranslateStudio("До:")+" "+DescribeSequencePrefs(preview.Before)+"\n"+
            string.Join("\n",preview.Stages.Select((stage,i)=>$"{i+1}. {StepLabel(stage.Step)} → {DescribeSequencePrefs(stage.Result)}"))+"\n"+
            TranslateStudio("Итог:")+" "+DescribeSequencePrefs(preview.After);
        RecordSequenceResult(SessionOutcome.Previewed); RenderAppearanceSequence();
    }
    private bool ConfirmAppearanceSequence(string text) => sequenceHostedConsent?.Invoke(text) ??
        MessageBox.Show(this,text,TranslateStudio("Сценарии оформления"),MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)==MessageBoxResult.Yes;
    private void SequenceApplyClicked(object sender,RoutedEventArgs e)
    {
        if (!CanEditSequence || sequenceSession is not { } session || sequenceOffer is not { } offer || prefs!=offer.Before || !CheckReminderPreview() || !CheckLocalCommandPreview() || !CheckDailyPreview()) return;
        CancelWorkflowForManualChange();
        StopSmartModes("Автоматическое оформление остановлено ручным изменением.");
        bool confirmed=ConfirmAppearanceSequence(TranslateStudio("Применить только итоговое оформление NEXORA? Настройки Windows не меняются.")+"\n\n"+DescribeSequencePrefs(offer.After));
        if (!CanEditSequence || !ReferenceEquals(sequenceSession,session) || !ReferenceEquals(sequenceOffer,offer) || prefs!=offer.Before || !CheckReminderPreview() || !CheckLocalCommandPreview() || !CheckDailyPreview()) confirmed=false;
        var result=session.Commit(offer,confirmed,default);
        if(result is SessionOutcome.Saved or SessionOutcome.Unchanged){reminderPreviewOrigin?.Finish();dailyPreviewOrigin?.Finish();}
        bool commandApplied=localCommandPreview is not null && result is (SessionOutcome.Saved or SessionOutcome.Unchanged);
        bool auroraApplied=commandApplied&&localCommandFromAurora;
        ClearSequenceOffer();
        if(auroraApplied)AuroraAppearanceStatus.Text=TranslateStudio(result==SessionOutcome.Saved?"Оформление из Aurora применено после подтверждения.":"Оформление из Aurora подтверждено; изменений не потребовалось.");
        if(commandApplied)SequenceCommandStatus.Text=TranslateStudio("Команда подтверждена. Итоговое оформление проверено.");
        if (result==SessionOutcome.Saved)
        {
            modeUndo=null;sequenceUndo=(session,offer);ShowModePreferences(offer.After);
        }
        RecordSequenceResult(result);RenderAppearanceSequence();
    }
    private void SequenceUndoClicked(object sender,RoutedEventArgs e)
    {
        if (!CanEditSequence || sequenceUndo is not { } undo || prefs!=undo.Preview.After) return;
        CancelWorkflowForManualChange();
        StopSmartModes("Автоматическое оформление остановлено ручным изменением.");
        bool confirmed=ConfirmAppearanceSequence(TranslateStudio("Вернуть предыдущее оформление NEXORA?")+"\n\n"+DescribeSequencePrefs(undo.Preview.Before));
        if (!CanEditSequence || sequenceUndo is not { } current || !ReferenceEquals(current.Session,undo.Session) || prefs!=undo.Preview.After) confirmed=false;
        if (!confirmed) {RecordSequenceResult(SessionOutcome.Cancelled);return;} // a declined prompt has not attempted the undo
        sequenceUndo=null;
        var result=undo.Session.Restore(true,default);
        if (result==SessionOutcome.Restored) {modeUndo=null;ShowModePreferences(undo.Preview.Before);}
        RecordSequenceResult(result);RenderAppearanceSequence();
    }
    // Existing hosted-only isolated profile entrypoint, no external test mode or real modal bypass.
    internal void VerifyAppearanceSequenceHosted(string fixtureRoot,Func<bool> guard)
    {
        if (Environment.GetEnvironmentVariable("GITHUB_ACTIONS")!="true" ||
            Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted" ||
            Environment.GetEnvironmentVariable("RUNNER_OS")!="Windows" ||
            safeMode || readOnly || desktopAllowed || !guard() ||
            !string.Equals(Path.GetFullPath(fixtureRoot),store.DirectoryPath,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Sequence QA requires the existing isolated hosted profile.");
        void Require(bool ok) { if (!ok || !guard()) throw new InvalidOperationException("Appearance sequence hosted QA failed."); }
        void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        var before=prefs; var beforeBytes=File.ReadAllBytes(store.FilePath);
        ModesNav.IsChecked=true; UpdateLayout(); SequenceCard.BringIntoView(); UpdateLayout();
        Require(SequenceCard.IsEnabled && !SequenceApply.IsEnabled && !SequenceUndo.IsEnabled);
        SequenceName.Text="Сценарий QA";
        SequenceKind.SelectedIndex=0; SequenceValue.SelectedIndex=0; Click(SequenceAdd);
        SequenceKind.SelectedIndex=2; SequenceAccent.Text="#1188AA"; Click(SequenceAdd);
        SequenceKind.SelectedIndex=3; SequenceValue.SelectedIndex=1; Click(SequenceAdd);
        Require(sequenceDraft.Count==3 && SequencePreview.IsEnabled && SequenceExport.IsEnabled);
        Click(SequenceUp); Require(sequenceDraft[1].Kind==StepKind.Motion);
        Click(SequenceDown); Require(sequenceDraft[2].Kind==StepKind.Motion);
        SequenceKind.SelectedIndex=1; SequenceValue.SelectedIndex=2; Click(SequenceAdd); Click(SequenceRemove);
        Require(sequenceDraft.Count==3);
        string file=Path.Combine(fixtureRoot,"synthetic"+AppearanceSequenceFiles.Extension);
        Require(SaveSequenceFile(file) && !SaveSequenceFile(file));
        Click(SequenceNew); Require(sequenceDraft.Count==0 && !SequencePreview.IsEnabled);
        Require(LoadSequenceFile(file) && SequenceName.Text=="Сценарий QA" && sequenceDraft.Count==3);
        Click(SequencePreview);
        var expected=before with {Theme="Dark",Accent="#1188AA",ReduceMotion=false};
        Require(sequenceOffer?.After==expected && SequenceApply.IsEnabled && prefs==before &&
            File.ReadAllBytes(store.FilePath).SequenceEqual(beforeBytes));
        SequencePreviewText.BringIntoView(); UpdateLayout(); CaptureWindow(Path.Combine(fixtureRoot,"studio-appearance-sequence.png"));
        try
        {
            sequenceHostedConsent=_=>false;
            Click(SequenceApply);
            Require(!SequenceApply.IsEnabled && !SequenceUndo.IsEnabled && prefs==before && File.ReadAllBytes(store.FilePath).SequenceEqual(beforeBytes));
            sequenceHostedConsent=_=>true;
            Click(SequencePreview); Click(SequenceApply);
            Require(prefs==expected && store.Load().Value==expected && SequenceUndo.IsEnabled && !SequenceApply.IsEnabled && DarkTheme.IsChecked==true);
            Click(SequenceUndo);
            Require(prefs==before && store.Load().Value==before && !SequenceUndo.IsEnabled && File.ReadAllBytes(store.FilePath).SequenceEqual(beforeBytes));
            Click(SequencePreview); Click(SequenceApply);
            var external=expected with {Accent="#443322"}; store.Save(external); var externalBytes=File.ReadAllBytes(store.FilePath);
            Click(SequenceUndo);
            Require(prefs==expected && store.Load().Value==external && !SequenceUndo.IsEnabled && File.ReadAllBytes(store.FilePath).SequenceEqual(externalBytes));
            // Restore only the known synthetic fixture after deliberately testing the conflict.
            store.Save(before); ShowModePreferences(before);
            Click(SequencePreview); store.Save(external); externalBytes=File.ReadAllBytes(store.FilePath);
            Click(SequenceApply);
            Require(prefs==before && store.Load().Value==external && File.ReadAllBytes(store.FilePath).SequenceEqual(externalBytes));
            store.Save(before); ShowModePreferences(before);
            Click(SequencePreview); SequenceName.Text="Изменённый черновик";
            Require(!SequenceApply.IsEnabled && prefs==before && store.Load().Value==before);
            Click(SequenceNew);
            Require(sequenceHistory.Count>0 && File.ReadAllBytes(store.FilePath).SequenceEqual(beforeBytes));
            VerifyAppearanceSequenceCatalogHosted(fixtureRoot,guard,beforeBytes);
            log.Write("appearance_catalog_hosted_verified");
            VerifyAppearanceReminderHosted(fixtureRoot,guard,beforeBytes);
            log.Write("appearance_reminder_hosted_verified");
            try{VerifyLocalAppearanceCommandHosted(fixtureRoot,guard,beforeBytes);}
            catch(Exception ex){File.WriteAllText(Path.Combine(fixtureRoot,"local-command-error.txt"),ex.ToString());throw;}
            log.Write("appearance_local_command_hosted_verified");
            try{VerifyAppearanceDailyReminderHosted(fixtureRoot,guard,beforeBytes);}
            catch(Exception ex){File.WriteAllText(Path.Combine(fixtureRoot,"daily-reminder-error.txt"),ex.ToString());throw;}
            log.Write("appearance_daily_reminder_hosted_verified");
        }
        finally { sequenceHostedConsent=null; InvalidateAppearanceSequenceState(); }
    }

    private void RecordSequenceResult(SessionOutcome result)
    {
        string text=TranslateStudio(result switch {
            SessionOutcome.Previewed=>"Предпросмотр готов на 60 секунд. Настройки не изменены.",
            SessionOutcome.Saved=>"Итоговое оформление применено. Можно вернуть предыдущий вид.",
            SessionOutcome.Restored=>"Предыдущее оформление восстановлено.",
            SessionOutcome.Unchanged=>"Итог уже соответствует текущему оформлению.",
            SessionOutcome.Cancelled=>"Операция отменена.",
            SessionOutcome.Expired=>"Предпросмотр устарел. Открой его заново.",
            SessionOutcome.Conflict=>"Оформление изменилось. Ничего не перезаписано.",
            _=>"Настройки недоступны; изменения не выполнялись."
        });
        SequenceStatus.Text=text;
        if (sequenceHistory.Count==8) sequenceHistory.Dequeue();
        sequenceHistory.Enqueue($"{DateTime.Now:HH:mm} · {text}");
        SequenceHistory.Text=string.Join("\n",sequenceHistory.Reverse());
        RefreshAutomationHistoryPresentation();
    }
}
