using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly bool systemReferencesIsolated;
    private bool MayUseExternalStudioReference=>MayUseAppearancePanel&&!systemReferencesIsolated&&!gaming&&WindowState!=WindowState.Minimized;
    private void RefreshSystemReferenceAccess()
    {
        if(WindowsReferenceRows==null||SoundReferenceRows==null)return;
        foreach(var b in SystemReferenceButtons(WindowsReferenceRows).Concat(SystemReferenceButtons(SoundReferenceRows)))b.IsEnabled=MayUseExternalStudioReference;
    }
    private static IEnumerable<Button> SystemReferenceButtons(Panel rows)=>rows.Children.OfType<Border>().Select(x=>x.Child).OfType<DockPanel>().SelectMany(x=>x.Children.OfType<Button>());
    private static System.Media.SystemSound? ReferenceSignal(string key)=>key switch{
        "open"=>System.Media.SystemSounds.Asterisk,"confirm"=>System.Media.SystemSounds.Beep,
        "timer"=>System.Media.SystemSounds.Exclamation,"error"=>System.Media.SystemSounds.Hand,_=>null};
    private void StudioSystemReferenceAction(object sender,RoutedEventArgs e)
    {
        if(!MayUseExternalStudioReference||sender is not Button {IsEnabled:true,Tag:string key} button)return;
        if(AppearanceWindowsPane.IsVisible&&SystemReferenceButtons(WindowsReferenceRows).Contains(button)&&
            key is "colors" or "background" or "taskbar"&&WindowsAppearanceLinks.Find(key) is{} link)
            StudioWindowsResult.Text=TranslateStudio(WindowsSettingsLinks.RequestSystemPage(link)?"Запрос открытия передан Windows.":"Не удалось открыть «Параметры».");
        if(AppearanceSoundsPane.IsVisible&&SystemReferenceButtons(SoundReferenceRows).Contains(button)&&ReferenceSignal(key) is{} sample){
            try{sample.Play();StudioSoundsResult.Text=TranslateStudio("Сигнал запрошен. Звук зависит от выбранной схемы Windows.");}
            catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or UnauthorizedAccessException){StudioSoundsResult.Text=TranslateStudio("Не удалось запросить звуковой сигнал.");}
        }
    }
    private bool MayUseAppearancePanel=>ready&&!safeMode&&!readOnly&&!desktopSessionLocked;
    private void RevokeAppearanceDraft(){appearancePickerScope=new();stagedTheme=null;if(AppearanceApplyScene!=null)AppearanceApplyScene.IsEnabled=false;}
    private string? stagedTheme;
    private object appearancePickerScope=new();
    private readonly Dictionary<string,ImageBrush> appearanceArt=new();
    private sealed record ExchangeOption(string Key,string Content);
    private void SelectAppearanceColors(object sender,RoutedEventArgs e)=>SelectAppearancePane(AppearanceColorsTab,e);
    private void SelectAppearancePane(object sender,RoutedEventArgs e)
    {
        if(!LooksPage.IsVisible)return;
        appearancePickerScope=new();
        bool themes=sender==AppearanceThemesTab, colors=sender==AppearanceColorsTab, browser=sender==AppearanceBrowserTab, windows=sender==AppearanceWindowsTab, sounds=sender==AppearanceSoundsTab;
        if(!themes&&!colors&&!browser&&!windows&&!sounds)return;
        AppearanceWindowsPane.Visibility=windows?Visibility.Visible:Visibility.Collapsed;AppearanceSoundsPane.Visibility=sounds?Visibility.Visible:Visibility.Collapsed;
        StudioWindowsResult.Text=StudioSoundsResult.Text="";RefreshSystemReferenceAccess();
        AppearanceThemesPane.Visibility=themes?Visibility.Visible:Visibility.Collapsed;
        AppearanceColorsPane.Visibility=colors?Visibility.Visible:Visibility.Collapsed;
        AppearanceBrowserPane.Visibility=browser?Visibility.Visible:Visibility.Collapsed;
        if(!themes)stagedTheme=null;
        foreach(var tab in new[]{AppearanceThemesTab,AppearanceColorsTab,AppearanceWindowsTab,AppearanceSoundsTab,AppearanceBrowserTab}){
            tab.SetResourceReference(BorderBrushProperty,tab==sender?"Accent":"Ground");
            tab.SetResourceReference(ForegroundProperty,tab==sender?"Ink":"Muted");tab.FontWeight=tab==sender?FontWeights.SemiBold:FontWeights.Normal;
        }
        PageTitle.Text=TranslateStudio(themes?"Оформление":colors?"Цвета и материалы":windows?"Оформление Windows":sounds?"Звуки интерфейса":"Связь с NEXORA Browser");
        PageSubtitle.Text=TranslateStudio(themes?"Темы и палитра Studio.":colors?"Акцент и образцы элементов Studio.":windows?"Поддерживаемые страницы настроек Windows.":sounds?"Предпрослушивание отдельных сигналов.":"Локальный обмен профилем без передачи истории и аккаунтов.");
        AppearanceColorsPane.IsEnabled=!safeMode&&!readOnly;
        AppearanceModeTiles.IsEnabled=!safeMode&&!readOnly;
        if(themes)RefreshAppearanceSample();
        if(browser){
            AppearanceImportStatus.Text=AppearanceExportStatus.Text="";
            var rows=ModePresetSelect.Items.OfType<ComboBoxItem>().Where(x=>x.Visibility!=Visibility.Collapsed)
                .Select(x=>new ExchangeOption((string)x.Tag,TranslateStudio(x.Content.ToString()??""))).ToArray();
            AppearanceBrowserPreset.ItemsSource=rows;AppearanceBrowserPreset.SelectedItem=rows.FirstOrDefault(x=>Equals(x.Key,(ModePresetSelect.SelectedItem as ComboBoxItem)?.Tag))??rows.FirstOrDefault();
            AppearanceOpenImport.IsEnabled=!safeMode&&!readOnly;AppearanceOpenExport.IsEnabled=!safeMode&&!readOnly&&rows.Length>0;
        }
        PageScroll.ScrollToTop();
    }
    private void RefreshAppearanceSample()
    {
        var scene=Scenes.FirstOrDefault(x=>x.Id==stagedTheme)??CurrentScene;
        AppearancePreview.Background=SystemParameters.HighContrast?SystemColors.WindowBrush:ReferenceSceneCover(scene.Id);
        AppearanceWallClock.Foreground=SystemParameters.HighContrast?SystemColors.WindowTextBrush:Brushes.White;
        AppearanceWallDate.Foreground=AppearanceWallClock.Foreground;
        AppearanceWallClock.Text=DateTime.Now.ToString("HH:mm");
        AppearanceReading.Text="CPU   "+RecentDraftReading("cpu")+"     GPU   "+RecentDraftReading("gpu")+"\nRAM   "+RecentDraftReading("ram");
        AppearanceChosen.Text=scene.Id==CurrentScene.Id?TranslateStudio("Текущая тема")+": "+DisplayReferenceScene(scene):TranslateStudio("Предпросмотр")+": "+DisplayReferenceScene(scene);
        AppearanceApplyScene.IsEnabled=MayUseAppearancePanel&&stagedTheme!=null&&stagedTheme!=CurrentScene.Id;
        foreach(Button b in LooksScenes.Children){bool selected=Equals(b.Tag,scene.Id);b.SetResourceReference(BorderBrushProperty,selected?"Accent":"Divider");b.BorderThickness=new Thickness(selected?2:1);}
    }
    private void StageReferenceScene(object sender,RoutedEventArgs e)
    {
        if(!MayUseAppearancePanel||!AppearanceThemesPane.IsVisible||sender is not Button {Tag:string id}||!Scenes.Any(x=>x.Id==id))return;
        stagedTheme=id;RefreshAppearanceSample();
    }
    private void ApplyReferenceScene(object sender,RoutedEventArgs e)
    {
        if(!MayUseAppearancePanel||!AppearanceThemesPane.IsVisible||stagedTheme==null)return;
        var pick=LooksScenes.Children.OfType<Button>().SingleOrDefault(x=>Equals(x.Tag,stagedTheme));
        if(pick!=null && stagedTheme!=CurrentScene.Id)ChooseStudioScene(pick,e);
        stagedTheme=null;RefreshAppearanceSample();
    }
    private static string DisplayReferenceScene(StudioScene s)=>s.Id switch{"abyss"=>"Ocean","sakura"=>"Sakura","ember"=>"Ember",_=>s.Name};
    private ImageBrush ReferenceSceneCover(string id)
    {
        string art=id=="abyss"?"ocean":id;
        if(!appearanceArt.TryGetValue(art,out var brush)){
            // At most the current theme and its staged alternate.
            if(appearanceArt.Count>=2)appearanceArt.Clear();
            brush=new ImageBrush(LoadTemplateArt(art,1200)){Stretch=Stretch.UniformToFill};brush.Freeze();appearanceArt.Add(art,brush);
        }
        return brush;
    }
    private ModeProfile? CurrentBrowserExchangeProfile()=>AppearanceBrowserPreset.SelectedItem is ExchangeOption choice?
        (choice.Key=="imported"?importedMode:ModePresetCatalog.Find(choice.Key)):null;
    private bool CurrentBrowserPicker(object scope)=>ReferenceEquals(scope,appearancePickerScope)&&AppearanceBrowserPane.IsVisible&&MayUseAppearancePanel;
    private void OpenAppearanceHandoff(object sender,RoutedEventArgs e)
    {
        var scope=appearancePickerScope;if(!CurrentBrowserPicker(scope))return;
        if(sender==AppearanceOpenExport && CurrentBrowserExchangeProfile() is { } profile){
            if(PickModeExportPath() is { } path)FinishAppearanceExport(scope,path,profile);
        }else if(sender==AppearanceOpenImport && PickModeImportPath() is { } path)FinishAppearanceImport(scope,path);
    }
    private void FinishAppearanceExport(object scope,string path,ModeProfile profile)
    {
        if(CurrentBrowserPicker(scope)&&CurrentBrowserExchangeProfile()==profile)AppearanceExportStatus.Text=WriteNewMode(path,profile);
    }
    private void FinishAppearanceImport(object scope,string path)
    {
        if(!CurrentBrowserPicker(scope))return;
        if(ModeProfileFiles.Import(path) is not { } profile){AppearanceImportStatus.Text=TranslateStudio(ModeReadFailure);return;}
        ModesNav.IsChecked=true;UpdateLayout();if(!ModesPage.IsVisible || safeMode || readOnly)return;
        LoadModePreview(profile);ModeWriteStatusText.Text=TranslateStudio(ModeReadSuccess);ModeApply.BringIntoView();
    }
}
