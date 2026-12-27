using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;
public partial class MainWindow
{
    private string[]? studioDockOriginal,studioDockDraft;
    private bool DockMayEdit=>CustomizerPage.IsVisible&&ready&&!safeMode&&!readOnly&&!desktopSessionLocked&&dock==null&&studioDockOriginal!=null;
    private DockOrderStore StudioDockOrderStore()=>new(Path.Combine(store.DirectoryPath,"dock"));
    private void ReloadStudioDockOrder(object? sender,RoutedEventArgs? e)
    {
        if(!CustomizerPage.IsVisible)return;
        try{studioDockOriginal=StudioDockOrderStore().Load();DockOrderStatus.Text="";}
        catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException){studioDockOriginal=null;DockOrderStatus.Text=TranslateStudio("Порядок недоступен. Исходный файл не изменён.");}
        studioDockDraft=studioDockOriginal?.ToArray();
        RenderStudioDockOrder(null);
    }
    private void RenderStudioDockOrder(string? chosen)
    {
        var ids=studioDockDraft??DockCatalog.DefaultOrder();
        ReferenceDockItems.ItemsSource=ids.Select(x=>DockCatalog.Find(x)!).ToArray();ReferenceDockItems.SelectedIndex=Math.Max(0,Array.IndexOf(ids,chosen));
        ReferenceDockSymbols.Children.Clear();
        foreach(string id in ids){
            string data=id switch{"files"=>"M2,6 L10,6 13,9 22,9 22,20 2,20z","note"=>"M5,3 H18 L21,6 V21 H5z M9,9 H17 M9,13 H17 M9,17 H15","paint"=>"M12,15 L22,4 M13,13 Q9,12 8,17 Q7,21 3,21 Q13,23 14,17z",_=>"M5,3 H20 V21 H5z M8,7 H17 M8,12 H11 M14,12 H17 M8,16 H11 M14,16 H17"};
            var shape=new System.Windows.Shapes.Path{Data=Geometry.Parse(data),Stretch=Stretch.Uniform,StrokeThickness=1.6,Width=20,Height=20,Margin=new Thickness(10,5,10,5),ToolTip=DockCatalog.Find(id)!.Title};
            shape.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Ink");ReferenceDockSymbols.Children.Add(shape);
        }
        ReferenceDockSelection(this,null);
    }
    private void ReferenceDockSelection(object? sender,SelectionChangedEventArgs? e)
    {
        if(DockSaveOrder==null||ReferenceDockItems==null)return;
        bool edit=DockMayEdit;int index=ReferenceDockItems.SelectedIndex;
        DockEarlier.IsEnabled=edit&&index>0;DockLater.IsEnabled=edit&&index>=0&&index<ReferenceDockItems.Items.Count-1;
        DockSaveOrder.IsEnabled=edit&&studioDockDraft!=null&&!studioDockOriginal!.SequenceEqual(studioDockDraft);
        DockResetDraft.IsEnabled=DockSaveOrder.IsEnabled;
    }
    private void ReferenceDockMove(object sender,RoutedEventArgs e)
    {
        if(!DockMayEdit||studioDockDraft==null||ReferenceDockItems.SelectedItem is not DockEntry item)return;
        int direction=sender==DockEarlier?-1:sender==DockLater?1:0;if(direction==0)return;
        studioDockDraft=DockCatalog.Move(studioDockDraft,item.Id,direction);RenderStudioDockOrder(item.Id);
    }
    private void SaveStudioDockOrder(object sender,RoutedEventArgs e)
    {
        if(!DockMayEdit||studioDockDraft==null||studioDockOriginal!.SequenceEqual(studioDockDraft))return;
        try{
            var dest=StudioDockOrderStore();
            if(!dest.Load().SequenceEqual(studioDockOriginal)){ReloadStudioDockOrder(null,null);DockOrderStatus.Text=TranslateStudio("Порядок уже изменился. Черновик не записан.");return;}
            dest.Save(studioDockDraft);ReloadStudioDockOrder(null,null);DockOrderStatus.Text=TranslateStudio("Порядок кнопок сохранён.");
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException or InvalidDataException){ReloadStudioDockOrder(null,null);DockOrderStatus.Text=TranslateStudio("Порядок не сохранён.");}
    }
}
