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
    private int profileReferenceRoute;
    private object profilePickerScope=new();
    private readonly Dictionary<FrameworkElement,Visibility> profileHidden=new();
    private bool syncingReferenceDraft;
    private bool profileSessionBlocked;
    private ModeProfile? draftOrigin;

    private bool ProfileInteractive=>ready && IsVisible && !desktopSessionLocked && !gaming && WindowState!=WindowState.Minimized;
    private bool ProfileMayWrite=>ProfileInteractive && !safeMode && !readOnly && !preferencesLocked;
    private void ReferenceProfileArtworkSize(object sender,SizeChangedEventArgs e)
    {
        if(sender is Border art&&e.NewSize.Width>0){
            double target=Math.Clamp(e.NewSize.Width*.435,82,210);
            if(Math.Abs(art.Height-target)>.5)art.Height=target;
            RoundTile(art,e);
        }
    }
    private static string? ProfileSelectorKey(object? item)=>(item as FrameworkElement)?.Tag as string;
    private ListBoxItem? ProfileCardForKey(string? key)=>key==null?null:StudioModeCards.Items.OfType<ListBoxItem>()
        .SingleOrDefault(card=>ProfileSelectorKey(card)==key);
    private ComboBoxItem? ProfileChoiceForKey(string? key)=>key==null?null:ModePresetSelect.Items.OfType<ComboBoxItem>()
        .SingleOrDefault(choice=>choice.Visibility==Visibility.Visible&&ProfileSelectorKey(choice)==key);
    private void SyncActualProfileCard()
    {
        if(StudioModeCards==null||ModePresetSelect==null)return;
        if(ProfileCardForKey(ProfileSelectorKey(ModePresetSelect.SelectedItem)) is {} actual&&StudioModeCards.SelectedItem!=actual)
            StudioModeCards.SetCurrentValue(System.Windows.Controls.Primitives.Selector.SelectedItemProperty,actual);
    }
    private void RefreshProfileCreationAccess()
    {
        if(ProfileCreateDraft!=null)ProfileCreateDraft.IsEnabled=ProfileMayWrite&&profileReferenceRoute==43&&ModesPage.IsVisible&&automationRoute==0&&SelectedMode()!=null;
    }
    private bool ChooseReferenceProfileCard(object sender)
    {
        if(!ProfileInteractive||!ModesPage.IsVisible||profileReferenceRoute!=43||sender is not Button button)return false;
        if(ItemsControl.ContainerFromElement(StudioModeCards,button) is not ListBoxItem card||
            ProfileChoiceForKey(ProfileSelectorKey(card)) is not {} choice)return false;
        ModePresetSelect.SelectedItem=choice;SyncActualProfileCard();
        return SelectedMode()!=null;
    }
    private void OpenNewProfileCardDraft(object sender,RoutedEventArgs e)
    {
        if(sender!=ProfileCreateDraft||!ProfileCreateDraft.IsEnabled||!ProfileMayWrite||profileReferenceRoute!=43||!ModesPage.IsVisible||automationRoute!=0)return;
        // Reuse the current typed appearance as a basis of a *new* file. No change until explicit Save/Apply.
        SetProfileReference(44);
        if(profileReferenceRoute!=44||!ProfileEditorRef.IsVisible||draftOrigin==null)return;
        ProfileDraftName.Text=TranslateStudio("Новый профиль");ProfileDraftName.Focus();ProfileDraftName.SelectAll();
    }
    private void OpenProfileCardDraft(object sender,RoutedEventArgs e)
    {
        if(ChooseReferenceProfileCard(sender)){SetProfileReference(44);ProfileDraftName.Focus();}
    }
    private void PreviewProfileCard(object sender,RoutedEventArgs e)
    {
        if(ChooseReferenceProfileCard(sender)){RenderModesPreview();StudioProfilePreview.BringIntoView();StudioProfilePreview.Focus();}
    }
    private void LeaveProfileReference()
    {
        if(profileReferenceRoute==0)return;
        if(profileReferenceRoute==45){SequenceCatalogPanel.IsExpanded=false;ClearSequenceOfferAndRefresh();}
        profileReferenceRoute=0;profilePickerScope=new();
        foreach(var(e,v) in profileHidden)e.Visibility=v;
        profileHidden.Clear();ProfileEditorRef.Visibility=ProfileFileRef.Visibility=Visibility.Collapsed;
        ClearReferenceDraft();ProfileExportSource.ItemsSource=null;ProfileImportReceipt.Text=ProfileExportReceipt.Text="";
    }
    private void OpenProfileReferenceTab(object sender,RoutedEventArgs e)
    {
        if(sender is Button {Tag:string id}&&int.TryParse(id,out int route))SetProfileReference(route);
    }
    private void SetProfileReference(int route)
    {
        if(!ModesPage.IsVisible||automationRoute!=0||route is <43 or >46||workflowExecuting||workflowConfirming)return;
        if(profileReferenceRoute==route&&route!=43)return;
        LeaveProfileReference();
        profileReferenceRoute=route;
        if(route!=43){
            if(WorkflowPanel.IsExpanded)WorkflowPanel.IsExpanded=false;
            if(route!=45)SequenceCatalogPanel.IsExpanded=false;
            foreach(var e in ModesPage.Children.OfType<FrameworkElement>()){
                if(e==ProfileNavFrame||route==44&&e==ProfileEditorRef||route==45&&e==SequenceCard||route==46&&e==ProfileFileRef)continue;
                profileHidden.TryAdd(e,e.Visibility);e.Visibility=Visibility.Collapsed;
            }
        }
        foreach(var b in ProfileReferenceTabs.Children.OfType<Button>()){
            bool selected=Equals(b.Tag,route.ToString(System.Globalization.CultureInfo.InvariantCulture));
            b.SetResourceReference(ForegroundProperty,selected?"Ink":"Muted");b.FontWeight=selected?FontWeights.SemiBold:FontWeights.Normal;
            if(selected)b.SetResourceReference(BorderBrushProperty,"Accent");else b.BorderBrush=Brushes.Transparent;
        }
        if(route==44){
            ProfileEditorRef.Visibility=Visibility.Visible;ReadSelectedProfileDraft();
            if(SystemParameters.HighContrast)ProfileReferenceScene.SetResourceReference(Border.BackgroundProperty,"Ground");
            else ProfileReferenceScene.Background=ReferenceSceneCover(CurrentScene.Id);
            ProfileGuides.Content=PreviewSnapshot(compactArtwork:true);
        }
        if(route==46){ProfileFileRef.Visibility=Visibility.Visible;RefreshProfileFileChoices();}
        PageTitle.Text=TranslateStudio(route switch{44=>"Редактирование профиля",45=>"Последовательности оформления",46=>"Импорт и экспорт",_=>"Профили"});
        PageSubtitle.Text=TranslateStudio(route switch{44=>"Черновик для нового файла. Параметры NEXORA не меняются.",45=>"Проверь шаги перед применением.",46=>"Локальный обмен без автоматического применения.",_=>"Сохранённые варианты оформления."});
        RefreshProfileReferenceAccess();PageScroll.ScrollToTop();
    }
    private void ClearReferenceDraft()
    {
        syncingReferenceDraft=true;
        try{draftOrigin=null;ProfileDraftName.Clear();ProfileDraftAccent.Clear();ProfileDraftTheme.SelectedIndex=-1;ProfileDraftMotion.IsChecked=false;
            ProfileGuides.Content=null;ProfileSampleName.Text=ProfileSampleLegend.Text="";ProfileSampleAccent.ClearValue(Border.BackgroundProperty);ProfileDraftReceipt.Text="";}
        finally{syncingReferenceDraft=false;}
    }
    private void ReadSelectedProfileDraft()
    {
        if(!ProfileInteractive || SelectedMode() is not {} p){ClearReferenceDraft();return;}
        syncingReferenceDraft=true;
        try{draftOrigin=p;ProfileDraftName.Text=p.Name;ProfileDraftAccent.Text=p.Accent;
            ProfileDraftTheme.SelectedItem=ProfileDraftTheme.Items.OfType<ComboBoxItem>().FirstOrDefault(i=>Equals(i.Tag,p.Theme));ProfileDraftMotion.IsChecked=p.ReduceMotion;}
        finally{syncingReferenceDraft=false;}
        ProfileDraftReceipt.Text="";RenderProfileReferenceDraft();
    }
    private ModeProfile? ReadProfileDraft()
    {
        if(draftOrigin==null)return null;
        var p=new ModeProfile{Name=ProfileDraftName.Text,Theme=(ProfileDraftTheme.SelectedItem as ComboBoxItem)?.Tag as string??"",Accent=ProfileDraftAccent.Text,ReduceMotion=ProfileDraftMotion.IsChecked==true};
        return ModeProfile.IsValid(p)?p:null;
    }
    private void ProfileDraftChanged(object sender,RoutedEventArgs e)
    {
        if(syncingReferenceDraft||profileReferenceRoute!=44||ProfileSaveDraft==null)return;
        profilePickerScope=new();ProfileDraftReceipt.Text="";RenderProfileReferenceDraft();
    }
    private void ResetProfileReferenceDraft(object sender,RoutedEventArgs e)
    {
        if(profileReferenceRoute!=44||!ProfileEditorRef.IsVisible||!ProfileInteractive)return;
        profilePickerScope=new();ReadSelectedProfileDraft();
    }
    private void RenderProfileReferenceDraft()
    {
        var p=ReadProfileDraft();ProfileSaveDraft.IsEnabled=ProfileMayWrite&&p!=null;
        if(p==null){ProfileSampleName.Text=TranslateStudio("Проверь название, тему и HEX.");ProfileSampleLegend.Text="";ProfileSampleAccent.ClearValue(Border.BackgroundProperty);return;}
        ModePreviewView.Render(p,p.PreviewOn(prefs)??prefs,ProfileSampleName,ProfileSampleLegend,ProfileSampleAccent);
        ProfileGuides.Content=PreviewSnapshot(compactArtwork:true);
        if(SystemParameters.HighContrast||p.Theme=="System"){
            ProfileDraftSurface.SetResourceReference(Border.BackgroundProperty,"Panel");
            ProfileSampleName.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
            if(SystemParameters.HighContrast)ProfileSampleAccent.SetResourceReference(Border.BackgroundProperty,"Ink");
        }else{
            bool light=p.Theme=="Light";ProfileDraftSurface.Background=light?Brushes.WhiteSmoke:Brushes.Black;ProfileSampleName.Foreground=light?Brushes.Black:Brushes.WhiteSmoke;
        }
    }
    private void RefreshProfileReferenceAccess()
    {
        RefreshProfileCreationAccess();
        if(ProfileEditorRef==null||profileReferenceRoute is not (44 or 46))return;
        if(!ProfileInteractive){
            if(!profileSessionBlocked){profilePickerScope=new();ClearReferenceDraft();ProfileExportSource.ItemsSource=null;ProfileImportReceipt.Text=ProfileExportReceipt.Text="";ProfileSampleLegend.Text="";}
            profileSessionBlocked=true;
        }else if(profileSessionBlocked){profileSessionBlocked=false;if(profileReferenceRoute==44)ReadSelectedProfileDraft();else RefreshProfileFileChoices();}
        ProfileParamCard.IsEnabled=ProfileInteractive;
        ProfileSaveDraft.IsEnabled=ProfileMayWrite&&ReadProfileDraft()!=null;
        ProfileImportJson.IsEnabled=ProfileMayWrite;
        ProfileExportJson.IsEnabled=ProfileMayWrite&&ProfileExportSource.SelectedItem is ModeProfile;
    }
    private bool SameProfileScope(object scope,int route)=>ReferenceEquals(scope,profilePickerScope)&&ProfileMayWrite&&route==profileReferenceRoute&&ModesPage.IsVisible&&automationRoute==0&&
        (route==44?ProfileEditorRef.IsVisible:route==46&&ProfileFileRef.IsVisible);
    private void SaveProfileReferenceDraft(object sender,RoutedEventArgs e)
    {
        var scope=profilePickerScope;if(!SameProfileScope(scope,44)||ReadProfileDraft() is not {} draft)return;
        if(PickModeExportPath() is {} path)FinishDraftFile(scope,draft,path);
    }
    private void FinishDraftFile(object scope,ModeProfile draft,string path)
    {
        if(SameProfileScope(scope,44)&&draft==ReadProfileDraft())ProfileDraftReceipt.Text=WriteNewMode(path,draft);
    }
    private void RefreshProfileFileChoices()
    {
        if(!ProfileInteractive)return;
        var source=new[]{"games","work","stream","night","music"}.Select(ModePresetCatalog.Find).OfType<ModeProfile>().ToList();
        if(importedMode!=null)source.Add(importedMode);ProfileExportSource.ItemsSource=source;
        ProfileExportSource.SelectedItem=SelectedMode()??source.FirstOrDefault();
    }
    private void ProfileExportChoiceChanged(object sender,SelectionChangedEventArgs e)
    {
        if(profileReferenceRoute!=46||ProfileExportJson==null)return;
        profilePickerScope=new();ProfileExportReceipt.Text="";ProfileExportJson.IsEnabled=ProfileMayWrite&&ProfileExportSource.SelectedItem is ModeProfile;
    }
    private void ProfileReferenceFileClick(object sender,RoutedEventArgs e)
    {
        var scope=profilePickerScope;if(!SameProfileScope(scope,46))return;
        if(sender==ProfileExportJson&&ProfileExportSource.SelectedItem is ModeProfile p&&PickModeExportPath() is {} output)FinishProfileExchangeExport(scope,p,output);
        else if(sender==ProfileImportJson&&PickModeImportPath() is {} path)FinishProfileExchangeImport(scope,path);
    }
    private void FinishProfileExchangeExport(object scope,ModeProfile p,string path)
    {
        if(SameProfileScope(scope,46)&&Equals(ProfileExportSource.SelectedItem,p))ProfileExportReceipt.Text=WriteNewMode(path,p);
    }
    private void FinishProfileExchangeImport(object scope,string path)
    {
        if(!SameProfileScope(scope,46))return;
        if(ModeProfileFiles.Import(path) is not {} profile){ProfileImportReceipt.Text=TranslateStudio(ModeReadFailure);return;}
        LoadModePreview(profile);RefreshProfileFileChoices();ProfileImportReceipt.Text=TranslateStudio(ModeReadSuccess);
    }
    private void OpenOriginalBrowserExchange(object sender,RoutedEventArgs e)
    {
        if(!ProfileFileRef.IsVisible || !ProfileInteractive)return;
        LooksNav.IsChecked=true;SelectAppearancePane(AppearanceBrowserTab,e);
    }
}
