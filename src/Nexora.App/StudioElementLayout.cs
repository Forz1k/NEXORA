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
        void Pair(FrameworkElement left,FrameworkElement right,ColumnDefinition column)
        {
            column.Width=roomy?new GridLength(2,GridUnitType.Star):new GridLength(0);
            Grid.SetRow(right,roomy?0:1);Grid.SetColumn(right,roomy?1:0);
            left.Margin=new Thickness(0,0,roomy?7:0,0);right.Margin=new Thickness(roomy?7:0,0,0,0);
        }
        Pair(AppearanceLeft,AppearanceRight,AppearanceColumn);
        Pair(SettingsColumnsLeft,SettingsColumnsRight,SettingsColumnsColumn);
        WorkshopItems.Tag=roomy?3:StudioClientWidth>=900?2:1;
        LooksScenes.Columns=roomy?2:StudioClientWidth>=900?4:2;
        AppearancePreview.Height=roomy?205:145;
        double contentWidth=Math.Max(0,StudioClientWidth-Sidebar.Width-40);
        ActivityPanel.Width=Math.Min(455,contentWidth);StudioSearchPanel.Width=Math.Min(540,contentWidth);
        ActivityPanel.MaxHeight=Math.Max(150,StudioClientHeight-92);
        LayoutWidgetLibrary(roomy);
    }
    private void LayoutWidgetLibrary(bool roomy)
    {
        int across=roomy?2:StudioClientWidth>=900?5:3;
        WidgetLibraryColumn.Width=roomy?new GridLength(166):new GridLength(0);
        bool beside=StudioClientWidth>=970;
        StudioWidgetInspectorColumn.Width=beside?new GridLength(2,GridUnitType.Star):new GridLength(0);
        WidgetStripItems.Columns=across;WidgetStrip.Visibility=Visibility.Visible;
        WidgetStrip.MaxHeight=roomy?430:124;
        Grid.SetColumn(WidgetLibrary,roomy?0:1);Grid.SetColumnSpan(WidgetLibrary,roomy?1:2);
        Grid.SetRow(WidgetCanvasFrame,roomy?0:1);Grid.SetColumn(WidgetCanvasFrame,1);
        Grid.SetRow(StudioWidgetInspector,roomy?0:beside?1:2);Grid.SetColumn(StudioWidgetInspector,beside?2:1);
        WidgetLibrary.Margin=roomy?new Thickness(0,0,9,0):new Thickness(0,0,0,8);
        StudioWidgetInspector.Margin=beside?new Thickness(9,0,0,0):new Thickness(0,7,0,0);
    }
}
