using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;
namespace Nexora.App;
public partial class MainWindow{
    private static readonly string[] CompactNames=["Без показателя","Present FPS","Время кадра · мс","Длительность сессии","Часы Windows","Температура GPU · °C","Загрузка GPU · %","Занятая VRAM платы · %","Игровой пинг · при доступности"];
    private static readonly byte[] FallbackIds=[0,3,5,6,7];
    private readonly ComboBox networkFallback=new(){ItemsSource=new[]{"Скрывать показатель","Длительность сессии","Температура GPU","Загрузка GPU","Занятая VRAM платы"},SelectedIndex=0,MinWidth=130};
    private readonly ComboBox[] compactSlots=Enumerable.Range(0,3).Select(_=>new ComboBox{ItemsSource=CompactNames,MinWidth=110,Margin=new(0,2,6,2)}).ToArray();
    private readonly CheckBox hideGameMetrics=new(){Content="Скрывать игровой контекст этого профиля"};
    private readonly Button applyCompact=new(){Content="Применить к профилю",HorizontalAlignment=HorizontalAlignment.Left};
    private readonly TextBlock compactFeedback=new(){TextWrapping=TextWrapping.Wrap};
    private void InstallCompactSettings(){
        var box=new StackPanel{Margin=new(8,3,7,5)};
        box.Children.Add(ReportLabel("Выбери до трёх разных показателей в порядке важности. В узком острове первыми остаются более важные. Пустой список возвращает адаптивную компоновку.",12,"Muted"));
        for(int i=0;i<compactSlots.Length;i++){var line=new WrapPanel();line.Children.Add(ReportLabel($"Приоритет {i+1}   ",13,"Ink"));line.Children.Add(compactSlots[i]);box.Children.Add(line);}
        box.Children.Add(ReportLabel("Если нет подтверждённого игрового пинга:",12,"Muted"));box.Children.Add(networkFallback);
        InstallHudSettings(box);hideGameMetrics.SetResourceReference(StyleProperty,"StudioSettingSwitchRow");box.Children.Add(hideGameMetrics);box.Children.Add(applyCompact);box.Children.Add(compactFeedback);
        box.Children.Add(ReportLabel("Пинг игрового сервера, потери, jitter и температура CPU недоступны без подтверждённого источника. FPS и время кадра требуют отдельного замера. Температура, загрузка и VRAM относятся ко всей плате NVIDIA #0, не к процессу игры. Без отдельного разрешения и свежего источника на месте значения будет прочерк. Настройки не включают мониторинг.",12,"Muted"));
        GameRuleContents.Children.Add(new Expander{Header="Показатели компактного острова",Content=box,Margin=new(0,4,0,3)});
        applyCompact.Click+=(_,_)=>{
            if(syncingHub||!CanEditGames||SelectedGame is not {} p||!GamingHubSessions.IsSupported(p))return;
            int[] selected=compactSlots.Select(x=>Math.Max(0,x.SelectedIndex)).Where(x=>x!=0).ToArray();
            if(selected.Distinct().Count()!=selected.Length){compactFeedback.Text="Выбери разные показатели.";return;}
            var net=(byte)(Array.IndexOf(selected,8)+1);
            byte fallback=net>0?FallbackIds[Math.Clamp(networkFallback.SelectedIndex,0,FallbackIds.Length-1)]:(byte)0;
            if(net>0 && selected.Length==1 && fallback!=3){compactFeedback.Text="Добавь ещё один показатель или выбери резерв «Длительность сессии», чтобы остров не остался пустым.";return;}
            ushort order;try{order=GamingDeviceSlots.Pack(selected.Where(x=>x!=8));}
            catch(ArgumentOutOfRangeException){compactFeedback.Text="Выбери разные показатели. Настройки не изменены.";return;}
            byte mode=(byte)Math.Max(0,hudVisibility.SelectedIndex),key=mode==1?(byte)(hudShortcut.SelectedIndex+1):(byte)0;
            if(!GamingHudPreference.Valid(mode,key)){compactFeedback.Text="Выбери доступный режим и сочетание.";return;}
            var next=p with{NetworkSlot=net,NetworkFallback=fallback,CompactPriority=GamingDeviceSlots.Base(order),DeviceCompactPriority=GamingDeviceSlots.Valid(order)?order:(ushort)0,HideGamingContext=hideGameMetrics.IsChecked==true,HudVisibility=mode,HudShortcut=key};
            if(!SaveGameLibrary(gameLibrary.Put(next))){compactFeedback.Text="Не удалось сохранить; действуют прежние настройки.";return;}
            // Presentation-only changes do not reset existing observation, the Boost hold or its history.
            SyncGameBoost(p.Executable);RefreshPublishedProfile();RefreshHubHardware();compactFeedback.Text="Сохранено в выбранном игровом профиле.";
        };
    }
    private void SyncCompactSettings(GameProfile? p){
        bool allow=CanEditGames&&p!=null&&GamingHubSessions.IsSupported(p);var ids=GamingCompactProfile.Slots(p is {DeviceCompactPriority:>0}?p.DeviceCompactPriority:p?.CompactPriority??0);
        var ordered=ids.Where(x=>x!=0).ToList();if(p is {NetworkSlot:>0})ordered.Insert(Math.Min(p.NetworkSlot-1,ordered.Count),8);
        for(int i=0;i<3;i++){compactSlots[i].IsEnabled=allow;compactSlots[i].SelectedIndex=i<ordered.Count?ordered[i]:0;}
        networkFallback.IsEnabled=allow;networkFallback.SelectedIndex=Math.Max(0,Array.IndexOf(FallbackIds,p?.NetworkFallback??(byte)0));
        SyncHudSettings(p,allow);hideGameMetrics.IsEnabled=applyCompact.IsEnabled=allow;hideGameMetrics.IsChecked=p?.HideGamingContext==true;compactFeedback.Text="";
    }
    private void RefreshPublishedProfile(){if(SelectedGame?.HideGamingContext==true&&hubLifecycle.OwnsEndingProfile(SelectedGame))hubLifecycle.Revoke();PublishGamingIslandContext();}
}
