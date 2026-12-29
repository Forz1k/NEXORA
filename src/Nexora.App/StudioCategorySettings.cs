using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace Nexora.App;

public partial class MainWindow
{
    // Only categories with a live local preference, a verified capability or a real Studio destination.
    // The full existing configuration surface is still accessible from General and from its deep links.
    private sealed record SettingArea(int Id,string Name,string Glyph);
    private static readonly SettingArea[] SettingAreas=[
        new(65,"Общие","Settings"),new(66,"Внешний вид","Looks"),new(67,"Island","Customizer"),
        new(69,"Сезонные эффекты","Effects"),new(70,"Рабочий стол","Wallpaper"),new(73,"Игровой режим","Gaming"),
        new(75,"Аврора","Home"),new(76,"Устройства","Customizer"),new(77,"Автоматизации","Modes"),
        new(78,"Производительность","Diagnostics"),new(79,"Конфиденциальность","SystemCare"),
        new(80,"Горячие клавиши","Settings"),new(81,"Данные","Modes"),new(82,"Диагностика","Diagnostics"),new(83,"О программе","Home")];
    private int settingsCategory;
    private bool renderingCategory;
    private RadioButton? categoryReturn;
    private bool CanOpenCategory=>ready&&IsVisible&&!desktopSessionLocked&&!gaming&&WindowState!=WindowState.Minimized;
    private void EnterSettingsCategory(int id)
    {
        if(!CanOpenCategory||!SettingAreas.Any(s=>s.Id==id))return;
        if(settingsCategory==0){
            var previous=studioCommands.Select(c=>c.Route).FirstOrDefault(r=>r.IsChecked==true&&r!=SettingsNav)
                ??shellTrail.Take(Math.Max(0,shellCursor)).LastOrDefault(r=>r!=SettingsNav)??HomeNav;
            SelectBaseStudioRoute(SettingsNav);if(!SettingsPage.IsVisible)return;
            InvalidateAuroraProposal();AuroraProposalPanel.IsExpanded=false;ConnectPanel.IsExpanded=false;
            categoryReturn=previous;
        }
        settingsCategory=id;SettingsCategoryPage.Visibility=Visibility.Visible;StudioNavScroll.Visibility=Visibility.Collapsed;
        SettingsHubBanner.Visibility=SettingsColumnsGrid.Visibility=Visibility.Collapsed;
        LayoutSettingsCategory();BuildSettingsCategory();PageScroll.ScrollToTop();
    }
    private void LeaveSettingsCategory()
    {
        if(settingsCategory==0)return;
        settingsCategory=0;categoryReturn=null;SettingsCategoryPage.Visibility=SettingsCategoryRail.Visibility=Visibility.Collapsed;
        StudioNavScroll.Visibility=SettingsColumnsGrid.Visibility=SettingsHubBanner.Visibility=Visibility.Visible;
        SettingsCategoryBody.Children.Clear();CategoryRailList.Children.Clear();CategoryPicker.Items.Clear();
    }
    private void BackSettingsCategory(object sender,RoutedEventArgs e)
    {
        if(settingsCategory!=0)SelectBaseStudioRoute(categoryReturn??HomeNav);
    }
    private void LayoutSettingsCategory()
    {
        if(settingsCategory==0||SettingsCategoryPage==null)return;
        bool compact=StudioClientWidth<760||StudioIconsOnly;
        SettingsCategoryCompact.Visibility=compact?Visibility.Visible:Visibility.Collapsed;
        SettingsCategoryRail.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        // A narrow window retains its normal Studio icon rail; the category selector moves into the page.
        StudioNavScroll.Visibility=compact?Visibility.Visible:Visibility.Collapsed;
    }
    private void ChangeCompactSettingsCategory(object sender,SelectionChangedEventArgs e)
    {
        if(!renderingCategory&&SettingsCategoryCompact.IsVisible&&settingsCategory!=0&&CategoryPicker.SelectedItem is ComboBoxItem {Tag:int id}&&id!=settingsCategory)EnterSettingsCategory(id);
    }
    private Border SettingDesktopComposition(bool islandOnly)
    {
        // Only shipped scene artwork + semantic WPF elements. No actual desktop, wallpaper, private
        // widget, media-session, host connection, file read or screen capture.
        var canvas=new Grid{Height=islandOnly?164:258,ClipToBounds=true};
        var frame=new Border{Child=canvas,CornerRadius=new(8),BorderThickness=new(1),Margin=new(0,2,0,6)};
        frame.SetResourceReference(BorderBrushProperty,"Divider");
        if(!islandOnly){
            // Match the diagram to the live layout width; never stretch the whole page or sample the desktop.
            frame.SizeChanged+=(_,eventArgs)=>{if(eventArgs.WidthChanged && eventArgs.NewSize.Width>2)
                canvas.Height=Math.Clamp((eventArgs.NewSize.Width-2)*9d/16d,140,680);};
        }
        frame.Background=SystemParameters.HighContrast?SystemColors.WindowBrush:ReferenceSceneCover(CurrentScene.Id);
        Border Chip(string caption,HorizontalAlignment x,VerticalAlignment y,double size,Thickness inset){
            var txt=new TextBlock{Text=caption,FontSize=size,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};
            txt.SetResourceReference(TextBlock.ForegroundProperty,"Ink");
            var chip=new Border{Child=txt,HorizontalAlignment=x,VerticalAlignment=y,CornerRadius=new(14),Padding=new(12,5,12,5),Margin=inset,BorderThickness=new(1)};
            chip.SetResourceReference(BackgroundProperty,"Panel");chip.SetResourceReference(BorderBrushProperty,"Divider");return chip;
        }
        canvas.Children.Add(Chip("NEXORA Island",HorizontalAlignment.Center,VerticalAlignment.Top,12,new(4,17,4,0)));
        if(!islandOnly){
            canvas.Children.Add(Chip(DateTime.Now.ToString("HH:mm"),HorizontalAlignment.Left,VerticalAlignment.Center,26,new(18,0,4,0)));
            var dockRow=new StackPanel{Orientation=Orientation.Horizontal};
            foreach(string id in new[]{"Home","Wallpaper","Effects","Widgets"}){
                var icon=new System.Windows.Shapes.Path{Data=(Geometry)FindResource("Icon"+id+"Nav"),Stretch=Stretch.Uniform,StrokeThickness=1.5,Width=16,Height=16,Margin=new(7,3,7,3)};icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Ink");dockRow.Children.Add(icon);
            }
            var dock=Chip("",HorizontalAlignment.Center,VerticalAlignment.Bottom,12,new(4,0,4,12));dock.Child=dockRow;canvas.Children.Add(dock);
        }
        AutomationProperties.SetName(frame,TranslateStudio(islandOnly?"Схема компактного Island":"Схема рабочего стола"));frame.Tag=islandOnly?"category-island-diagram":"category-desktop-diagram";return frame;
    }
    private void BuildSettingsCategory()
    {
        renderingCategory=true;
        try{
        var area=SettingAreas.Single(s=>s.Id==settingsCategory);
        PageTitle.Text=TranslateStudio(area.Name);PageSubtitle.Text=TranslateStudio("Настройки Studio");
        SettingsCategoryBody.IsEnabled=CanOpenCategory;SettingsCategoryBody.Children.Clear();
        CategoryRailList.Children.Clear();CategoryPicker.Items.Clear();
        foreach(var next in SettingAreas){
            var item=new ComboBoxItem{Tag=next.Id,Content=TranslateStudio(next.Name)};CategoryPicker.Items.Add(item);
            var row=new DockPanel();var icon=new System.Windows.Shapes.Path{Data=(Geometry)FindResource("Icon"+next.Glyph+"Nav"),Stretch=Stretch.Uniform,StrokeThickness=1.6,Width=16,Height=16,Margin=new(0,0,10,0)};icon.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty,"Muted");DockPanel.SetDock(icon,Dock.Left);row.Children.Add(icon);
            row.Children.Add(new TextBlock{Text=TranslateStudio(next.Name),TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center});
            var link=new Button{Content=row,Tag=next.Id,HorizontalContentAlignment=HorizontalAlignment.Stretch,Padding=new(5,6,4,6),Margin=new(0,1,0,1),BorderThickness=new(0),ToolTip=TranslateStudio(next.Name)};
            AutomationProperties.SetName(link,TranslateStudio(next.Name));if(next.Id==area.Id)link.SetResourceReference(BackgroundProperty,"ShellNavSelected");else link.Background=System.Windows.Media.Brushes.Transparent;
            link.Click+=(_,_)=>{if(link.IsVisible&&settingsCategory!=0)EnterSettingsCategory(next.Id);};
            CategoryRailList.Children.Add(link);if(next.Id==area.Id){CategoryPicker.SelectedItem=item;link.FontWeight=FontWeights.SemiBold;}
        }
        var target=new RoutedEventArgs();int owner=area.Id;
        bool Current()=>CanOpenCategory&&settingsCategory==owner&&SettingsCategoryPage.IsVisible;
        Button Action(string title,Action click){var btn=new Button{Content=TranslateStudio(title),MinHeight=30,Padding=new(12,4,12,4),Margin=new(8,0,0,0)};btn.Click+=(_,_)=>{if(btn.IsVisible&&Current())click();};return btn;}
        TextBlock Text(string text,string brush="Ink"){var t=new TextBlock{Text=TranslateStudio(text),VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};t.SetResourceReference(TextBlock.ForegroundProperty,brush);return t;}
        TextBlock Value(string text){var t=Text(text);t.FontWeight=FontWeights.SemiBold;return t;}
        var rows=new StackPanel();
        void Group(string title){rows=new StackPanel();var h=Text(title);h.FontWeight=FontWeights.SemiBold;h.FontSize=17;h.Margin=new(0,0,0,7);rows.Children.Add(h);var card=new Border{Child=rows,Style=(Style)FindResource("WorkspaceCard"),Padding=new(17,14,17,9),Margin=new(0,0,0,12)};SettingsCategoryBody.Children.Add(card);}
        void Row(string label,FrameworkElement control,string? detail=null){
            var grid=new Grid{Margin=new(0,1,0,0)};grid.ColumnDefinitions.Add(new ColumnDefinition());grid.ColumnDefinitions.Add(new ColumnDefinition{Width=GridLength.Auto});
            var col=new StackPanel{Margin=new(0,0,12,0),VerticalAlignment=VerticalAlignment.Center};var name=Text(label);name.FontWeight=FontWeights.SemiBold;col.Children.Add(name);if(detail!=null){var desc=Text(detail,"Muted");desc.FontSize=12;col.Children.Add(desc);}control.VerticalAlignment=VerticalAlignment.Center;
            Grid.SetColumn(control,1);grid.Children.Add(col);grid.Children.Add(control);
            var line=new Border{Child=grid,Padding=new(0,8,0,8),BorderThickness=new(0,0,0,1)};line.SetResourceReference(BorderBrushProperty,"Divider");rows.Children.Add(line);}
        ComboBox Pick(string label,ComboBox source,string[] names){
            var cb=new ComboBox{MinWidth=114,ItemsSource=names.Select(TranslateStudio).ToArray()};AutomationProperties.SetName(cb,TranslateStudio(label));
            cb.SetBinding(IsEnabledProperty,new Binding("IsEnabled"){Source=source,Mode=BindingMode.OneWay});
            cb.SetBinding(Selector.SelectedIndexProperty,new Binding("SelectedIndex"){Source=source,Mode=BindingMode.OneWay});
            cb.SelectionChanged+=(_,_)=>{if(!renderingCategory&&Current()&&cb.IsVisible&&cb.IsEnabled&&cb.SelectedIndex>=0&&source.SelectedIndex!=cb.SelectedIndex){source.SelectedIndex=cb.SelectedIndex;if(source==StudioLanguage)Dispatcher.BeginInvoke(()=>{if(Current())BuildSettingsCategory();});}};return cb;}
        CheckBox Switch(string label,CheckBox source){
            var sw=new CheckBox{Style=(Style)FindResource("StudioSwitch")};AutomationProperties.SetName(sw,TranslateStudio(label));sw.SetBinding(IsEnabledProperty,new Binding("IsEnabled"){Source=source,Mode=BindingMode.OneWay});
            sw.SetBinding(ToggleButton.IsCheckedProperty,new Binding("IsChecked"){Source=source,Mode=BindingMode.OneWay});void Changed(object? sender,RoutedEventArgs e){if(!renderingCategory&&Current()&&sw.IsEnabled&&source.IsEnabled&&sw.IsVisible&&sw.IsChecked!=source.IsChecked)source.SetCurrentValue(ToggleButton.IsCheckedProperty,sw.IsChecked);}
            sw.Checked+=Changed;sw.Unchecked+=Changed;return sw;}
        void Classic(){SelectBaseStudioRoute(SettingsNav);}
        void Monitoring(Button tab){SelectBaseStudioRoute(DiagnosticsNav);SelectMonitorReference(tab,target);}
        void Widget(Button tab){SelectBaseStudioRoute(WidgetsNav);SelectWidgetPane(tab,target);}
        void Appears(Button tab){SelectBaseStudioRoute(LooksNav);SelectAppearancePane(tab,target);}
        void Module(Button link)=>OpenModuleShortcut(link,target);
        switch(area.Id){
        case 65:Group("Запуск и окно");Row("Запускать вместе с Windows",Action("Настроить",()=>{Classic();StartupCheck.BringIntoView();StartupCheck.Focus();}),"Настройка запуска доступна в установленном приложении.");
            Row("Логотип при запуске",Switch("Логотип при запуске",StudioIntroCheck));Group("Язык и управление");Row("Язык интерфейса",Pick("Язык интерфейса",StudioLanguage,["Русский","English"]));
            Row("Все параметры Studio",Action("Открыть",Classic));break;
        case 66:Group("Тема");var strip=new UniformGrid{Columns=StudioClientWidth<850?3:6,Margin=new(0,1,0,6)};
            foreach(var b in LooksScenes.Children.OfType<Button>()){
                if(b.Tag is not string key||Scenes.FirstOrDefault(x=>x.Id==key) is not{} scene)continue;
                var art=key=="abyss"?"ocean":key;var tile=new StackPanel();if(!SystemParameters.HighContrast){if(!widgetThumbs.TryGetValue(art,out var thumb))widgetThumbs[art]=thumb=LoadTemplateArt(art,200);tile.Children.Add(new Image{Height=86,Source=thumb,Stretch=Stretch.UniformToFill});}var caption=Text(DisplayReferenceScene(scene));caption.HorizontalAlignment=HorizontalAlignment.Center;tile.Children.Add(caption);
                var jump=Action(DisplayReferenceScene(scene),()=>{Appears(AppearanceThemesTab);StageReferenceScene(b,target);});jump.Content=tile;jump.Margin=new(0,0,6,5);jump.Padding=new(4);jump.HorizontalContentAlignment=HorizontalAlignment.Stretch;AutomationProperties.SetName(jump,TranslateStudio("Предпросмотр")+": "+DisplayReferenceScene(scene));if(CurrentScene.Id==key)jump.SetResourceReference(BorderBrushProperty,"Accent");strip.Children.Add(jump);}
            rows.Children.Add(strip);Row("Акцент",Action(StudioAccentChoice,()=>Appears(AppearanceColorsTab)));Row("Движение",Pick("Движение",StudioMotionPreset,["Off","Minimal","Balanced","Cinematic"]));Row("Уменьшить движение",Switch("Уменьшить движение",ReduceMotionCheck));break;
        case 67:Group("Предпросмотр Island");rows.Children.Add(SettingDesktopComposition(islandOnly:true));
            Row("Поверхность",Value("Нативный Host"),"Схема; эта страница не проверяет и не запускает Host.");
            Group("Нативная панель");Row("Внешний вид и режимы",Action("Посмотреть",()=>Module(IslandLink)),"Схемы компактного и раскрытого Island.");Row("Таймер и медиасессии",Action("Инструкция",OpenIslandOriginalGuide),"Управление находится в нативном меню трея.");break;
        case 69:Group("Коллекция эффектов");var effectTiles=new UniformGrid{Columns=StudioClientWidth<900?2:3};
            for(int i=0;i<EffectPreset.Items.Count;i++){
                int index=i;if(EffectPreset.Items[i] is not ComboBoxItem {Content:string name})continue;
                var tile=new StackPanel();if(!SystemParameters.HighContrast)tile.Children.Add(new Image{Height=67,Source=EffectReferenceStill(i),Stretch=Stretch.UniformToFill});
                var label=Text(name);label.Margin=new(6,5,4,0);tile.Children.Add(label);
                var button=Action(name,()=>{SelectBaseStudioRoute(EffectsNav);if(EffectsPage.IsVisible&&EffectPreset.IsEnabled)EffectPreset.SelectedIndex=index;});
                button.Content=tile;button.Tag=index;button.Margin=new(0,0,6,6);button.Padding=new(4);button.HorizontalContentAlignment=HorizontalAlignment.Stretch;
                AutomationProperties.SetName(button,TranslateStudio("Предпросмотр")+": "+TranslateStudio(name));effectTiles.Children.Add(button);
            }
            rows.Children.Add(effectTiles);Group("Эффекты");Row("Локальная галерея",Action("Открыть",()=>SelectBaseStudioRoute(EffectsNav)),"Переход не запускает эффект на рабочем столе.");Row("Плавность интерфейса",Switch("Уменьшить движение",ReduceMotionCheck));break;
        case 70:Group("Предпросмотр рабочего стола");rows.Children.Add(SettingDesktopComposition(islandOnly:false));
            Row("Композиция",Value(DisplayReferenceScene(CurrentScene)),"Схема оформления Studio; окна, ярлыки и файлы рабочего стола не считываются.");
            Group("Оформление рабочего стола");Row("Обои",Action("Библиотека",()=>SelectBaseStudioRoute(WallpaperNav)));Row("Размещение виджетов",Action("Редактор",()=>Widget(EditorTab)));Row("Панель запуска",Action("Настроить",()=>SelectBaseStudioRoute(CustomizerNav)));break;
        case 73:Group("Что происходит в игровом режиме");
            Row("Видеообои и виджеты",Value("Пауза"),"NEXORA приостанавливает собственное воспроизведение и скрывает виджеты.");
            Row("Эффекты Studio",Value("Статично"),"Анимации предпросмотра останавливаются. Системные службы и другие приложения не отключаются.");
            Group("Игровые профили");Row("Правила и восстановление",Action("Открыть профиль",()=>{SelectBaseStudioRoute(GamingNav);ShowGameRoute(true);}),"Возобновление зависит от снятия последнего активного удержания; открытие профиля не включает Boost.");
            Row("Локальная библиотека",Action("Открыть",()=>SelectBaseStudioRoute(GamingNav)),"Профили включаются и изменяются отдельно.");break;
        case 75:Group("Локальный обмен");Row("Bridge Aurora",Action("Параметры",()=>Module(AuroraLink)),"Входящие и исходящие предложения требуют отдельного действия.");Row("Разрешения",Action("Просмотреть",()=>{Module(AuroraLink);SetHubRoute(37);}));break;
        case 76:Group("NEXORA Connect");Row("Устройства",Action("Открыть",()=>Module(DeviceLink)));Row("Сопряжение",Action("Параметры",()=>{Module(DeviceLink);SetHubRoute(39);}),"Это не запускает Connect и не открывает сетевой порт.");break;
        case 77:Group("Локальные сценарии");Row("Последовательности",Action("Открыть",()=>Module(WorkflowLink)));Row("Напоминания",Action("Посмотреть",()=>{Module(WorkflowLink);SetAutomationRoute(49);}));break;
        case 78:Group("Отрисовка Studio");Row("Движение интерфейса",Pick("Движение",StudioMotionPreset,["Off","Minimal","Balanced","Cinematic"]));
            Row("Уменьшить движение",Switch("Уменьшить движение",ReduceMotionCheck));
            Row("Качество предпросмотра эффектов",Pick("Качество предпросмотра эффектов",EffectQualitySelection,["Экономное · 15 Гц","Сбалансированное · 20 Гц","Плавное · 30 Гц"]),"Лимит обновлений предпросмотра в открытом Studio, не игровой FPS.");
            Group("Измерения Studio");Row("Использование ресурсов",Action("Открыть",()=>Monitoring(MonitorRouteSelf)));Row("Сеть",Action("Параметры",()=>Monitoring(MonitorRouteNetwork)),"Измерение запускается только по отдельному запросу.");break;
        case 79:Group("Источники данных");Row("Заметка, фото и задачи",Action("Разрешения",()=>Widget(PrivacyTab)),"Публикация содержимого требует отдельного подтверждения.");Row("Предложения Авроры",Action("Просмотреть",()=>{Module(AuroraLink);SetHubRoute(37);}));Row("Подключённые устройства",Action("Параметры",()=>Module(DeviceLink)));break;
        case 80:Group("Команды Studio");Row("Поиск по разделам",Action("Ctrl+K",()=>OpenStudioSearch(StudioSearchButton,target)));Row("Переназначение сочетаний",Value("Недоступно"));break;
        case 81:Group("Перенос оформления");Row("Экспорт и импорт профиля",Action("Параметры",()=>{SelectBaseStudioRoute(ModesNav);SetProfileReference(46);}),"Файл описывает только поддерживаемые параметры оформления.");Row("Обмен с браузером",Action("Предпросмотр",()=>Appears(AppearanceBrowserTab)));break;
        case 82:Group("Текущий процесс Studio");var memory=Value("—");var cpuTime=Value("—");var elapsed=Value("Нет измерения");
            Row("Рабочий набор",memory);Row("CPU с запуска",cpuTime);Row("Время снимка",elapsed);
            var capture=Action("Обновить снимок",()=>{
                memory.Text=cpuTime.Text="—";elapsed.Text=TranslateStudio("Недоступно");
                try{
                    using var process=System.Diagnostics.Process.GetCurrentProcess();var bytes=process.WorkingSet64;var cpu=process.TotalProcessorTime;
                    memory.Text=$"{bytes/1048576d:F1} "+(studioOptions.English?"MiB":"МиБ");cpuTime.Text=$"{cpu.TotalSeconds:F2} "+(studioOptions.English?"s":"с");
                    elapsed.Text=DateTime.Now.ToString("HH:mm:ss");
                }catch(Exception ex)when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException){}
            });capture.HorizontalAlignment=HorizontalAlignment.Left;capture.Tag="local-studio-snapshot";rows.Children.Add(capture);
            Group("Фоновые компоненты");Row("Native Host / Island",Value("Нет измерения"),"Этот снимок не ищет и не запускает другие процессы.");
            Group("Диагностика Studio");Row("Ресурсы приложения",Action("Открыть",()=>Monitoring(MonitorRouteSelf)));Row("История",Action("Посмотреть",()=>Monitoring(MonitorRouteHistory)));break;
        case 83:Group("NEXORA Studio");var logo=new Image{Stretch=Stretch.Uniform,HorizontalAlignment=HorizontalAlignment.Left,Height=43,MaxWidth=235,Margin=new(0,4,0,10)};logo.SetResourceReference(Image.SourceProperty,"ActiveStudioBrand");AutomationProperties.SetName(logo,"NEXORA");rows.Children.Add(logo);
            Row("Версия сборки",Value(AppVersionLabel.Text));Row("Тема Studio",Value(DisplayReferenceScene(CurrentScene)));Row("Режим",Value(ShellStatusLabel.Text));var notices=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,IsUndoEnabled=false,MaxHeight=240,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Visibility=Visibility.Collapsed,Margin=new(0,7,0,0)};
            Row("Уведомления о компонентах",Action("Просмотреть",()=>{
                if(notices.IsVisible){notices.Visibility=Visibility.Collapsed;notices.Clear();return;}
                // Display the repository's fixed embedded register as inert text, never an external link or arbitrary local file.
                using var stream=typeof(MainWindow).Assembly.GetManifestResourceStream("Nexora.App.ThirdPartyRegister");
                if(stream is not {Length:>0 and <=65536})return;
                using var reader=new System.IO.StreamReader(stream);notices.Text=reader.ReadToEnd();notices.Visibility=Visibility.Visible;
            }),"Справочный реестр, не полный перечень зависимостей установленного пакета.");rows.Children.Add(notices);break;
        }
        }finally{renderingCategory=false;}
    }
}
