using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace Nexora.App;

public partial class MainWindow
{
    private bool noteReferenceOpen;
    private (Border Card,Visibility Prior)[] noteSiblingVisibility=[];
    private void OpenNoteReference(object sender,RoutedEventArgs e)
    {
        if(sender!=OpenAdvancedNotePreview || !OpenAdvancedNotePreview.IsVisible||!NotePageAvailable||!PrivacyContent.IsVisible||desktopSessionLocked||gaming||noteConfirmationOpen)return;
        // An informational route never opens the note editor, prepares text, changes a grant or starts widgets.
        DropDesktopNotePreview();DropPhotoDraft();noteReferenceOpen=true;
        noteSiblingVisibility=PrivacyContent.Children.OfType<Border>().Where(card=>card!=PrivateNoteCard).Select(card=>(card,card.Visibility)).ToArray();
        foreach(var (card,_) in noteSiblingVisibility)card.Visibility=Visibility.Collapsed;
        NoteReferenceLock.Visibility=OpenAdvancedNotePreview.Visibility=Visibility.Collapsed;
        NoteReferenceInspector.Visibility=CloseAdvancedNotePreview.Visibility=Visibility.Visible;
        DesktopNotePreviewFrame.HorizontalAlignment=HorizontalAlignment.Stretch;DesktopNotePreviewFrame.MaxWidth=double.PositiveInfinity;
        DesktopNotePreviewFrame.MinHeight=72;DesktopNotePreview.VerticalAlignment=VerticalAlignment.Center;
        DesktopNotePreview.HorizontalAlignment=HorizontalAlignment.Center;LayoutNoteReference();
        NoteReferenceTitle.Text=TranslateStudio("Подготовка заметки");PageTitle.Text=TranslateStudio("Заметка на рабочем столе");
        PageSubtitle.Text=TranslateStudio("Локальный предпросмотр и отдельное разрешение.");PageScroll.ScrollToTop();
    }
    private void ReturnFromNoteReference(object sender,RoutedEventArgs e){if(noteReferenceOpen&&!noteConfirmationOpen)SelectWidgetPane(PrivacyTab,e);}
    private void LeaveNoteReference()
    {
        if(!noteReferenceOpen)return;
        noteReferenceOpen=false;DropDesktopNotePreview();
        foreach(var (card,prior) in noteSiblingVisibility)card.Visibility=prior;noteSiblingVisibility=[];
        NoteReferenceLock.Visibility=OpenAdvancedNotePreview.Visibility=Visibility.Visible;NoteReferenceInspector.Visibility=CloseAdvancedNotePreview.Visibility=Visibility.Collapsed;
        DesktopNotePreviewFrame.HorizontalAlignment=HorizontalAlignment.Left;DesktopNotePreviewFrame.MaxWidth=400;DesktopNotePreviewFrame.MinHeight=0;
        DesktopNotePreview.HorizontalAlignment=HorizontalAlignment.Stretch;
        NoteReferenceTitle.Text=TranslateStudio("Заметка");NoteReferenceMain.Margin=new Thickness(0);NoteReferenceSideWidth.Width=new GridLength(0);
        PrivacyContent.Columns=StudioClientWidth-Sidebar.Width-56>=850?3:1;
    }
    private void LayoutNoteReference()
    {
        if(!noteReferenceOpen)return;
        PrivacyContent.Columns=1;bool wide=StudioClientWidth-Sidebar.Width-56>=650;
        NoteReferenceSideWidth.Width=wide?new GridLength(1,GridUnitType.Star):new GridLength(0);
        Grid.SetRow(NoteReferenceInspector,wide?0:1);Grid.SetColumn(NoteReferenceInspector,wide?1:0);
        NoteReferenceInspector.Margin=wide?new Thickness(14,0,0,0):new Thickness(0,12,0,0);
    }
}
