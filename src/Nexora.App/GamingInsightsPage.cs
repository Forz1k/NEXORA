using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow
{
    private readonly TextBlock insightEvidence=new(){TextWrapping=TextWrapping.Wrap};
    private readonly Button draftInsight=new(){Content="Подготовить черновик для Авроры",HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,5,0,0)};
    private readonly Expander insightPanel=new(){Header="Что показывают замеры",Margin=new(0,5,0,6)};
    private void InstallGamingInsights(StackPanel target){
        var box=new StackPanel{Margin=new(8,3,7,5)};box.Children.Add(insightEvidence);box.Children.Add(draftInsight);
        draftInsight.ToolTip="Только заполнит текст в разделе Авроры. Без сети, отправки или изменений настроек. Код сопряжения и передача — отдельно.";
        draftInsight.Click+=(_,_)=>StageGamingInsight();insightPanel.Content=box;target.Children.Add(insightPanel);
        insightPanel.Expanded+=(_,_)=>RefreshGamingInsight(SelectedReport);
    }
    private GamingInsight? ReadGamingInsight(HubRecord? row)=>row==null||reportDamaged||hubHistoryDamaged?null:
        GamingInsight.From(row.Id,storedWindows.FirstOrDefault(r=>r.Session==row.Id),hardwareSaved.FirstOrDefault(m=>m.Session==row.Id));
    private void RefreshGamingInsight(HubRecord? row){
        var i=ReadGamingInsight(row);insightPanel.Visibility=row==null?Visibility.Collapsed:Visibility.Visible;
        insightEvidence.Text=i?.Describe()??"Нет достаточных локальных замеров для выводов.";
        draftInsight.IsEnabled=i!=null&&CanEditGames&&AuroraProposalAvailable&&!gameWindowClosed;
    }
    private void StageGamingInsight(){
        if(!GamingPage.IsVisible||!reportDetails.IsExpanded||!insightPanel.IsExpanded||!CanEditGames||gameWindowClosed||
           !CanNavigateOwnedPage||!AuroraProposalAvailable||AuroraReplyPanel.Visibility==Visibility.Visible||SelectedReport is not {} row||
           ReadGamingInsight(row) is not {} insight || !string.IsNullOrEmpty(AuroraProposalInput.Text))return;
        string text=insight.Describe();if(System.Text.Encoding.UTF8.GetByteCount(text)>2048)return;
        SelectBaseStudioRoute(SettingsNav);if(!SettingsPage.IsVisible||!AuroraProposalAvailable)return;
        AuroraProposalPanel.IsExpanded=true;UpdateLayout();
        if(!AuroraProposalEditable||AuroraProposalInput.Text.Length!=0)return;
        AuroraProposalInput.Text=text;AuroraProposalPanel.BringIntoView();
        AuroraProposalStatus.Text="Локальный черновик из Gaming Hub. Ничего не отправлено. Проверь текст и выбери, передавать ли его Авроре.";
    }
}
