using System;
using System.Windows;
using System.Windows.Controls;

namespace Nexora.App;

public partial class MainWindow
{
    private void OpenLocalMonitoring(object sender,RoutedEventArgs e)=>DiagnosticsNav.IsChecked=true;
    private void LayoutStudioElements()
    {
        bool roomy=StudioClientWidth>=1190;
        ReminderScheduleCards.Columns=roomy?2:1;
        void Pair(FrameworkElement left,FrameworkElement right,ColumnDefinition column)
        {
            column.Width=roomy?new GridLength(2,GridUnitType.Star):new GridLength(0);
            Grid.SetRow(right,roomy?0:1);Grid.SetColumn(right,roomy?1:0);
            left.Margin=new Thickness(0,0,roomy?7:0,0);right.Margin=new Thickness(roomy?7:0,0,0,0);
        }
        Pair(AppearanceLeft,AppearanceRight,AppearanceColumn);
        if(roomy)AppearanceColumn.Width=new GridLength(1.5,GridUnitType.Star);
        bool pairedEffects=StudioClientWidth>=1120;
        ReferenceEffectsColumn.Width=pairedEffects?new GridLength(1,GridUnitType.Star):new GridLength(0);
        Grid.SetRow(ReferenceEffectsInspector,pairedEffects?0:1);Grid.SetColumn(ReferenceEffectsInspector,pairedEffects?1:0);
        Grid.SetRow(ReferenceEffectsReaction,pairedEffects?1:2);Grid.SetColumn(ReferenceEffectsReaction,pairedEffects?1:0);
        ReferenceEffectsLibrary.Margin=new Thickness(0,0,pairedEffects?7:0,10);
        ReferenceEffectsInspector.Margin=ReferenceEffectsReaction.Margin=new Thickness(pairedEffects?7:0,0,0,10);
        double effectsWidth=StudioClientWidth-Sidebar.Width-60;
        EffectSceneGallery.Tag=effectsWidth>=900?3:effectsWidth>=530?2:1;
        AppearanceColorsColumn.Width=new GridLength(0);Grid.SetColumn(AppearanceSampleBox,0);Grid.SetRow(AppearanceSampleBox,1);
        AppearanceAccentBox.Margin=new Thickness(0,0,0,12);AppearanceSampleBox.Margin=new Thickness(0);
        bool inlineHex=StudioClientWidth>=900;
        AppearanceHexColumn.Width=inlineHex?new GridLength(227):new GridLength(0);
        Grid.SetColumn(StudioAccentInput,inlineHex?1:0);Grid.SetRow(StudioAccentInput,inlineHex?0:1);
        Grid.SetColumnSpan(AppearanceHexCaption,inlineHex?1:2);
        StudioAccentInput.HorizontalAlignment=inlineHex?HorizontalAlignment.Stretch:HorizontalAlignment.Left;
        StudioAccentInput.Width=inlineHex?double.NaN:Math.Min(227,Math.Max(120,StudioClientWidth-Sidebar.Width-100));
        StudioAccentInput.Margin=inlineHex?new Thickness(0):new Thickness(0,8,0,0);
        LayoutStudioMaterialEditor(inlineHex);
        Pair(AppearanceExportBox,AppearanceImportBox,AppearanceBrowserColumn);
        if(roomy)AppearanceBrowserColumn.Width=new GridLength(.5,GridUnitType.Star);
        Pair(SettingsColumnsLeft,SettingsColumnsRight,SettingsColumnsColumn);
        if(hubRoute!=0)LayoutReferenceHub();
        LayoutAutomationReference();
        WorkshopItems.Tag=roomy?3:StudioClientWidth>=900?2:1;
        LooksScenes.Columns=roomy?6:StudioClientWidth>=900?3:2;
        AppearanceModeTiles.Columns=roomy || StudioClientWidth>=900 ? 4 : 2;
        AppearancePreview.Height=Math.Clamp((StudioClientWidth-Sidebar.Width-96)*(roomy?.6667:1)/1.8,170,515);

        double contentWidth=Math.Max(0,StudioClientWidth-Sidebar.Width-40);
        ActivityPanel.Width=roomy?double.NaN:Math.Min(455,contentWidth);
        ActivityPanel.HorizontalAlignment=roomy?HorizontalAlignment.Stretch:HorizontalAlignment.Right;
        ActivityPanel.VerticalAlignment=roomy?VerticalAlignment.Stretch:VerticalAlignment.Top;
        ActivityPanel.Margin=roomy?new Thickness(17,12,17,12):new Thickness(12,7,17,7);
        ActivityStatusColumn.Width=roomy?new GridLength(1,GridUnitType.Star):new GridLength(0);
        Grid.SetColumn(ActivityStatus,roomy?1:0);Grid.SetRow(ActivityStatus,roomy?0:1);
        ActivityStatus.Margin=roomy?new Thickness(10,0,0,0):new Thickness(0,8,0,0);
        StudioSearchPanel.Width=Math.Min(540,contentWidth);
        // Grid's star row gives the list exactly the remaining space below active banners.
        bool shortPanel = StudioClientHeight < 490;
        SearchHeading.Visibility = shortPanel ? Visibility.Collapsed : Visibility.Visible;
        StudioSearchPanel.Padding = new Thickness(shortPanel ? 7 : 16);
        StudioCommandHint.Visibility = StudioClientHeight >= 410 || StudioCommands.Items.Count == 0
            ? Visibility.Visible : Visibility.Collapsed;
        ActivityPanel.MaxHeight=Math.Max(150,StudioClientHeight-92);
        LayoutWidgetLibrary(roomy);
    }
    private void LayoutPrivacyCards()
    {
        int columns=!noteReferenceOpen && StudioClientWidth-Sidebar.Width-56>=850?3:1;
        if(PrivacyContent.ColumnDefinitions.Count!=columns)
        {
            PrivacyContent.ColumnDefinitions.Clear();
            for(int i=0;i<columns;i++) PrivacyContent.ColumnDefinitions.Add(new ColumnDefinition());
        }
        int index=0;
        foreach(UIElement card in PrivacyContent.Children)
        {
            if(card.Visibility==Visibility.Collapsed) continue;
            Grid.SetRow(card,index/columns);Grid.SetColumn(card,index%columns);index++;
        }
        int rows=(index+columns-1)/columns;
        while(PrivacyContent.RowDefinitions.Count<rows) PrivacyContent.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        while(PrivacyContent.RowDefinitions.Count>rows) PrivacyContent.RowDefinitions.RemoveAt(PrivacyContent.RowDefinitions.Count-1);
    }
    private bool paletteExpanded;
    private void ToggleWidgetPalette(object sender,RoutedEventArgs e)
    {
        if(!WidgetPaletteDisclosure.IsVisible)return;
        paletteExpanded=!paletteExpanded;
        LayoutWidgetLibrary(StudioClientWidth>=1190);
    }
    private void LayoutWidgetLibrary(bool roomy)
    {
        double width=Math.Max(0,StudioClientWidth-Sidebar.Width-56);
        WidgetCatalogTiles.Columns=width>=950?4:width>=710?3:width>=420?2:1;
        WidgetTemplateChoices.Columns=width>=840?6:width>=460?3:2;
        WidgetTemplateCanvas.Height=Math.Clamp((width-48)/1.8,170,810);
        LayoutWidgetCreator(roomy);
        LayoutPrivacyCards();LayoutNoteReference();
        if(StillReview.IsVisible)LayoutStillSurface(width);
        bool library = expandedWidgetLibrary;
        bool beside = StudioClientWidth >= 990;
        bool triple = roomy && !library;
        WidgetLibraryColumn.Width = triple ? new GridLength(1.03, GridUnitType.Star) : new GridLength(0);
        StudioWidgetInspectorColumn.Width = !beside || library ? new GridLength(0) : triple ?
            new GridLength(1.34, GridUnitType.Star) : new GridLength(Math.Clamp(width*.32,292,345));
        WidgetStripItems.Columns = triple ? 1 : StudioClientWidth >= 1300 ? 4 : StudioClientWidth >= 850 ? 2 : 1;
        bool compactPalette=!triple&&!library;
        WidgetPaletteDisclosure.Visibility=compactPalette?Visibility.Visible:Visibility.Collapsed;
        WidgetPaletteDisclosure.Content=TranslateStudio(paletteExpanded?"Свернуть элементы":"Все элементы");
        WidgetStrip.VerticalScrollBarVisibility=compactPalette?ScrollBarVisibility.Disabled:ScrollBarVisibility.Auto;
        WidgetStrip.MaxHeight=compactPalette?double.PositiveInfinity:library?750:342;
        int choice=0;
        foreach(UIElement button in WidgetStripItems.Children)
        {
            bool shown=!compactPalette||paletteExpanded||choice++<WidgetStripItems.Columns*2;
            if(!shown&&button.IsKeyboardFocusWithin) WidgetPaletteDisclosure.Focus();
            button.Visibility=shown?Visibility.Visible:Visibility.Collapsed;
        }
        Grid.SetColumn(WidgetLibrary,triple ? 0 : 1);
        Grid.SetColumnSpan(WidgetLibrary,triple ? 1 : 2);
        Grid.SetRow(WidgetCanvasFrame,triple ? 0 : 1);
        Grid.SetColumn(WidgetCanvasFrame,1);
        Grid.SetRow(StudioWidgetInspector,triple ? 0 : beside ? 1 : 2);
        Grid.SetColumn(StudioWidgetInspector,beside ? 2 : 1);
        WidgetLibrary.Margin=triple?new Thickness(0,0,9,0):new Thickness(0,0,0,14);
        WidgetCanvasFrame.Margin=triple?new Thickness(5,0,2,0):new Thickness(0,0,0,14);
        StudioWidgetInspector.Margin=beside?new Thickness(12,0,0,0):new Thickness(0);
    }
}
