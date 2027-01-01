using System;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly CheckBox recordWithWorker=new(){Content="Передать запись истории разрешённому фоновому процессу"};
    private readonly Button workerImport=new(){Content="Обновить фоновую историю",HorizontalAlignment=HorizontalAlignment.Left,Margin=new(0,4,0,4)};
    private void InstallWorkerControl()
    {
        recordWithWorker.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");
        recordWithWorker.ToolTip="Требуется уже включённый независимый виджет. Studio больше не собирает этот профиль. Фоновый процесс сохраняет только завершённые интервалы; без процесса запись не ведётся. FPS, датчики и контрольные точки не включаются.";
        GameRuleContents.Children.Add(recordWithWorker);
        recordWithWorker.Click+=(_,_)=>{
            if(syncingHub||!CanEditGames||hubHistoryDamaged||SelectedGame is not {RecordSessions:true} p)return;
            bool next=recordWithWorker.IsChecked==true;
            if(next&&!WorkerChoiceAvailable()){SyncWorkerControl(p);return;}
            if(next&&p.RecoveryGrant!=Guid.Empty&&MessageBox.Show(this,"Контрольные точки Studio будут отключены. Передать запись фоновому процессу?","Gaming Hub",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes){SyncWorkerControl(p);return;}
            ConfigureGameLibrary(gameLibrary.Put(p with{WorkerGrant=next?Guid.NewGuid():Guid.Empty,RecoveryGrant=Guid.Empty}),p.Executable);
            if(!next)ImportWorkerHistory(false);
        };
        workerImport.Click+=(_,_)=>ImportWorkerHistory(true);
    }
    private bool WorkerChoiceAvailable()=>CanEditGames && NamedRuntimePilot.HasDesktopWorkerPackage && DesktopWorkerWidgetSettings.Enabled(store.DirectoryPath);
    private void SyncWorkerControl(GameProfile? p)
    {
        bool delegated=p!=null && p.WorkerGrant!=Guid.Empty;
        recordWithWorker.IsChecked=delegated;recordWithWorker.IsEnabled=CanEditGames&&!hubHistoryDamaged && p is {RecordSessions:true} &&
            GamingHubSessions.IsSupported(p) && (delegated||WorkerChoiceAvailable());
        workerImport.IsEnabled=CanEditGames&&!hubHistoryDamaged;
    }
    private void ImportWorkerHistory(bool requested)
    {
        if(!CanEditGames||hubHistoryDamaged)return;
        try{
            var result=GameLibrary.ImportWorker();savedHub=result.Rows;RenderHubHistory();
            if(requested||result.Added>0)hubNotice.Text=result.Added==0?"Новых фоновых записей нет.":$"Добавлено фоновых записей: {result.Added}.";
            if(result.AgedOut>0)hubNotice.Text+=$" До открытия Studio из последних 40 записей вытеснено: {result.AgedOut}.";
        }catch(Exception e)when(HubError(e)){hubNotice.Text="Фоновая история недоступна. Попробуй обновить ещё раз; неподтверждённая очередь не удалена.";}
    }
}
