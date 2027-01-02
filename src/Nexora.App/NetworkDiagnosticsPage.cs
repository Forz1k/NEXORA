using System;
using System.Threading;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private CancellationTokenSource? networkMeasurement;
    private NetworkProbeResult? networkIdle;
    private NetworkTrafficSample? networkIdleTraffic;
    private NetworkRouteEvidence? networkIdleRoute;
    private long networkIdleTick;
    private readonly CheckBox networkSamePath = new()
    {
        Content = new TextBlock { Text = "Для сравнения подтверждаю: тот же способ подключения, VPN и сетевые условия, кроме указанной нагрузки.", TextWrapping = TextWrapping.Wrap },
        Margin = new(0,4,0,6)
    };

    private void ClearNetworkBaseline()
    {
        networkIdle = null; networkIdleTraffic = null; networkIdleRoute = null; networkIdleTick = 0;
        networkSamePath.IsChecked = false;
    }
    private static readonly NetworkTrafficAdapter NoNetworkAdapter = new(null, "Без измерения трафика адаптера");
    private readonly ComboBox networkAdapter = new()
    {
        DisplayMemberPath = nameof(NetworkTrafficAdapter.Name),
        HorizontalAlignment = HorizontalAlignment.Stretch, MaxDropDownHeight = 240,
        Margin = new(0, 0, 0, 6),
        ToolTip = "Показывает суммарный трафик выбранного адаптера во время проверки. Не определяет маршрут ICMP."
    };
    private readonly Button readSockets = new()
    {
        Content = "Снимок сокетов по PID", HorizontalAlignment = HorizontalAlignment.Left,
        Margin = new(0, 10, 0, 4)
    };
    private readonly Button readTcpTraffic = new() { Content = "Измерить TCP-трафик по PID", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0,8,0,4) };
    private readonly TextBlock tcpTrafficReport = new() { TextWrapping = TextWrapping.Wrap, Text = "Только уже включённые счётчики Windows. UDP и короткие соединения не учитываются." };
    private readonly ComboBox tcpHistoryWindow = new()
    {
        ItemsSource = TcpSessionHistory.SupportedSeconds.Select(seconds => $"{seconds} с").ToArray(),
        SelectedIndex = 0, MinWidth = 72, Margin = new(0,8,8,4)
    };
    private readonly Button readTcpHistory = new()
    {
        Content = "Записать историю TCP", Margin = new(0,8,0,4)
    };
    private readonly TextBlock tcpHistoryReport = new()
    {
        TextWrapping = TextWrapping.Wrap, Text = "История только в этом окне, без создания сетевого трафика."
    };
    private CancellationTokenSource? tcpRead;
    private bool tcpHistoryRunning;
    private readonly TextBlock socketsReport = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button monitorButton = new() { Content = "Начать мониторинг", HorizontalAlignment = HorizontalAlignment.Left, Margin = new(0,8,0,4) };
    private readonly TextBlock monitorReport = new() { TextWrapping = TextWrapping.Wrap, Text = "Выбери адаптер. Монитор читает счётчики без передачи пакетов." };
    private readonly Button bitsButton=new(){Content="Проверить фоновые загрузки BITS",HorizontalAlignment=HorizontalAlignment.Left, Margin=new(0,8,0,4)};
    private readonly TextBlock bitsReport=new(){TextWrapping=TextWrapping.Wrap,Text="Только свои задания службы Windows. Адреса и имена файлов не собираются."};
    private CancellationTokenSource? bitsRead;
    private CancellationTokenSource? monitoring;
    private bool monitorHasMeasuredInterval;
    private void DrawTraffic(System.Collections.Generic.IReadOnlyList<NetworkMonitorHistory.Point> points)
    {
        NetworkRxCurve.Points.Clear();NetworkTxCurve.Points.Clear();
        var last=points.Count>0?points[points.Count-1]:null;
        NetworkRxReadout.Text=last==null?TranslateStudio("Нет измерения"):$"{last.RxMbps:F2} "+TranslateStudio("Мбит/с");
        NetworkTxReadout.Text=last==null?TranslateStudio("Нет измерения"):$"{last.TxMbps:F2} "+TranslateStudio("Мбит/с");
        if(points.Count<2)return;
        // Two separate graphs share the same scale; gaps are removed by NetworkMonitorHistory.
        double peak=Math.Max(.001,points.Max(p=>Math.Max(p.RxMbps,p.TxMbps)));
        for(int i=0;i<points.Count;i++){
            double x=2+276d*i/(points.Count-1);
            NetworkRxCurve.Points.Add(new Point(x,54-52*points[i].RxMbps/peak));
            NetworkTxCurve.Points.Add(new Point(x,54-52*points[i].TxMbps/peak));
        }
    }

    private bool readingSockets;
    private long networkViewEpoch;
    private bool canMeasureNetwork => !safeMode && !readOnly && !gaming && !desktopSessionLocked && MonitorNetworkPane.IsVisible &&
        WindowState != WindowState.Minimized;

    private void InitializeNetworkDiagnostics()
    {
        if (MonitorPassiveBody is Panel panel)
        {
            AutomationProperties.SetName(networkAdapter, "Адаптер для измерения трафика (необязательно)");
            networkAdapter.ItemsSource = new[] { NoNetworkAdapter };
            networkAdapter.SelectedIndex = 0;
            networkAdapter.DropDownOpened += (_, _) => ReadNetworkAdapters();
            var row=new DockPanel{LastChildFill=true};
            var label=new TextBlock{Text=TranslateStudio("Адаптер"),VerticalAlignment=VerticalAlignment.Center,Margin=new(0,0,9,0)};
            DockPanel.SetDock(label,Dock.Left);row.Children.Add(label);
            networkAdapter.MaxWidth=350;networkAdapter.HorizontalAlignment=HorizontalAlignment.Right;networkAdapter.MinHeight=36;
            row.Children.Add(networkAdapter);panel.Children.Add(row);
            panel.Children.Add(monitorButton);
            panel.Children.Add(monitorReport);
            monitorButton.Click += MonitorClick;
            networkAdapter.SelectionChanged += (_, _) =>
            {
                monitoring?.Cancel(); networkMeasurement?.Cancel(); ClearNetworkBaseline(); UpdateNetworkControls();
            };
            MonitorOptionalNetwork.Children.Add(bitsButton);
            MonitorOptionalNetwork.Children.Add(bitsReport);
            bitsButton.Click += ReadBitsClick;
            MonitorOptionalNetwork.Children.Add(readSockets);
            MonitorOptionalNetwork.Children.Add(socketsReport);
            readSockets.Click += ReadSocketsClick;
            MonitorOptionalNetwork.Children.Add(readTcpTraffic);
            MonitorOptionalNetwork.Children.Add(tcpTrafficReport);
            readTcpTraffic.Click += ReadTcpTrafficClick;
            AutomationProperties.SetName(tcpHistoryWindow, "Длительность записи истории TCP");
            var tcpHistoryControls = new WrapPanel();
            tcpHistoryControls.Children.Add(tcpHistoryWindow);
            tcpHistoryControls.Children.Add(readTcpHistory);
            MonitorOptionalNetwork.Children.Add(tcpHistoryControls);
            MonitorOptionalNetwork.Children.Add(tcpHistoryReport);
            readTcpHistory.Click += ReadTcpHistoryClick;
        }
        if (NetworkResult.Parent is Panel probePanel)
            probePanel.Children.Insert(probePanel.Children.IndexOf(NetworkResult), networkSamePath);
        NetworkTargetAddress.TextChanged += (_, _) =>
        {
            networkMeasurement?.Cancel(); ClearNetworkBaseline(); UpdateNetworkControls();
        };
        NetworkScope.SelectionChanged += (_, _) =>
        {
            networkMeasurement?.Cancel(); ClearNetworkBaseline(); UpdateNetworkControls();
        };
        NetworkCondition.SelectionChanged += (_, _) => networkSamePath.IsChecked = false;
        MonitorNetworkPane.IsVisibleChanged += (_, _) => UpdateNetworkControls();
        StateChanged += (_, _) => UpdateNetworkControls();
        Closed += (_, _) => { tcpRead?.Cancel(); bitsRead?.Cancel(); monitoring?.Cancel(); networkMeasurement?.Cancel(); };
        UpdateNetworkControls();
    }

    private void CollapseMonitorProbe(object sender,RoutedEventArgs e)
    {
        if(ReferenceEquals(e.OriginalSource,sender))
        {
            networkMeasurement?.Cancel(); ClearNetworkBaseline(); NetworkResult.Text = ""; UpdateNetworkControls();
        }
    }
    private void CollapseNetworkDetails(object sender,RoutedEventArgs e)
    {
        if(!ReferenceEquals(e.OriginalSource,sender))return;
        ++networkViewEpoch;bitsRead?.Cancel();tcpRead?.Cancel();socketsReport.Text=tcpTrafficReport.Text=tcpHistoryReport.Text="";
    }
    private void UpdateNetworkControls()
    {
        if (NetworkMeasure is null || NetworkResult is null) return;
        bool allow = canMeasureNetwork;
        bitsButton.IsEnabled=allow && bitsRead==null;
        readTcpTraffic.IsEnabled = allow && !tcpHistoryRunning && tcpRead is not { IsCancellationRequested: true };
        readTcpTraffic.Content = tcpRead is null || tcpHistoryRunning ? "Измерить TCP-трафик по PID" : "Отменить замер TCP";
        tcpHistoryWindow.IsEnabled = allow && tcpRead is null;
        readTcpHistory.IsEnabled = allow && (tcpRead is null || tcpHistoryRunning && !tcpRead.IsCancellationRequested);
        readTcpHistory.Content = tcpHistoryRunning ? "Отменить запись TCP" : "Записать историю TCP";
        if (!allow)
        {
            ++networkViewEpoch;DrawTraffic([]);monitoring?.Cancel(); bitsRead?.Cancel(); tcpRead?.Cancel();
            tcpTrafficReport.Text = "";
            tcpHistoryReport.Text = "";
        }
        monitorButton.Content = monitoring is null ? "Начать мониторинг" : "Остановить мониторинг";
        monitorButton.IsEnabled = allow && (networkAdapter.SelectedItem as NetworkTrafficAdapter)?.Id is not null;
        readSockets.IsEnabled = allow && !readingSockets;
        if (!allow)
        {
            networkMeasurement?.Cancel(); socketsReport.Text = string.Empty;
            ClearNetworkBaseline(); NetworkResult.Text = "";
        }
        NetworkTargetAddress.IsEnabled = NetworkScope.IsEnabled = NetworkCondition.IsEnabled = NetworkMeasure.IsEnabled = networkAdapter.IsEnabled =
            allow && networkMeasurement is null;
        NetworkCancel.IsEnabled = allow && networkMeasurement is { IsCancellationRequested: false };
        NetworkReset.IsEnabled = allow && networkMeasurement is null && networkIdle is not null;
        networkSamePath.IsEnabled = allow && networkMeasurement is null && networkIdleRoute is { Stable: true };
    }

    private void ReadNetworkAdapters()
    {
        if (!canMeasureNetwork || networkMeasurement is not null || monitoring is not null) return;
        var selectedId = (networkAdapter.SelectedItem as NetworkTrafficAdapter)?.Id;
        NetworkTrafficAdapter[] options = [NoNetworkAdapter, .. NetworkInterfaceTraffic.GetAvailableAdapters()];
        networkAdapter.ItemsSource = options;
        networkAdapter.SelectedItem = options.FirstOrDefault(x => x.Id == selectedId) ?? NoNetworkAdapter;
    }

    private async void MonitorClick(object sender, RoutedEventArgs e)
    {
        if (monitoring is not null) { monitoring.Cancel(); return; }
        if (!canMeasureNetwork || (networkAdapter.SelectedItem as NetworkTrafficAdapter)?.Id is not string id) return;
        using var session = new CancellationTokenSource();
        monitoring = session;
        monitorHasMeasuredInterval = false;
        UpdateNetworkControls();
        var history = new NetworkMonitorHistory();
        var clock = TimeProvider.System;
        try
        {
            using var subscription = NetworkSubscriptions.Shared.TrySubscribe(id);
            if (subscription is null)
            {
                monitorReport.Text = "Не удалось открыть подписку на выбранный адаптер. Замеров нет.";
                return;
            }
            long previousSequence = 0;
            await foreach (var update in subscription.ReadAllAsync(session.Token))
            {
                session.Token.ThrowIfCancellationRequested();
                long now = clock.GetTimestamp();
                var measurement = update.Reading is { } current && current.MeasuredTimestamp <= now &&
                    clock.GetElapsedTime(current.MeasuredTimestamp, now) <= TimeSpan.FromSeconds(10) ? current : null;
                var sample = measurement?.Counters;
                long timestamp = measurement?.MeasuredTimestamp ?? now;
                if (previousSequence > 0 && !update.IsAdjacentTo(previousSequence))
                    history.Observe(null, timestamp, clock);
                previousSequence = update.Sequence;
                var point = history.Observe(sample, timestamp, clock);
                monitorHasMeasuredInterval = point is not null;
                DrawTraffic(history.Points);
                if (point is null)
                    monitorReport.Text = sample is null ? "Адаптер недоступен. Ожидаю восстановления." : "Нужны два последовательных показания адаптера…";
                else
                {
                    static string Errors(long? value) => value?.ToString() ?? "нет данных";
                    var points = history.Points;
                    monitorReport.Text = $"↓ {point.RxMbps:F2}   ↑ {point.TxMbps:F2} Мбит/с за {point.Window.TotalSeconds:F1} с" +
                        $"\nОшибки приёма / передачи за интервал: {Errors(point.ReceiveErrors)} / {Errors(point.SendErrors)}." +
                        $"\nИстория ↓/↑ Мбит/с (последние {Math.Min(8, points.Count)}): " +
                        string.Join(" · ", points.TakeLast(8).Select(x => $"{x.RxMbps:F1}/{x.TxMbps:F1}")) +
                        (history.Aggregate() is { } aggregate ?
                            $"\nЗа {aggregate.Observed.TotalSeconds:F0} с: среднее ↓ {aggregate.AverageRxMbps:F2} / ↑ {aggregate.AverageTxMbps:F2}, пик ↓ {aggregate.PeakRxMbps:F2} / ↑ {aggregate.PeakTxMbps:F2}." : "") +
                        " Это весь адаптер, не трафик отдельной программы.";
                }
            }
            monitorHasMeasuredInterval = false;
            DrawTraffic([]);
            monitorReport.Text = "Подписка завершилась: новых замеров нет.";
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        { DrawTraffic([]); monitorReport.Text = "Мониторинг остановлен. Новых измерений нет."; }
        finally { monitoring = null; UpdateNetworkControls(); }
    }

    // Called only by the hosted isolated WPF smoke. No network request, no personal profile.
    internal async Task VerifyNetworkMonitorV9Async(string directory)
    {
        if (ProcessLoad.FormatGpu(null,75,100,null) is not { Usage:null,Vram:75 } ||
            ProcessLoad.FormatGpu(0,101,100,60) is not { Usage:0,Vram:null } ||
            ProcessLoad.FormatGpu(101,ulong.MaxValue,ulong.MaxValue,uint.MaxValue) is not { Usage:null,Vram:null } ||
            ProcessLoad.FormatGpu(null,null,null,null,1342,0) is not { Usage:null,Vram:null,GraphicsMHz:1342,MemoryMHz:null } ||
            ProcessLoad.FormatGpu(null,null,null,null,null,null,75432).BoardWatts!=75.432 ||
            ProcessLoad.FormatGpu(null,null,null,null,null,null,uint.MaxValue).BoardWatts!=null ||
            ProcessLoad.FormatGpu(0,0,100,40,uint.MaxValue,810) is not { Usage:0,Vram:0,GraphicsMHz:null,MemoryMHz:810,UsedBytes:0,CapacityBytes:100,TemperatureC:40 })
            throw new InvalidOperationException("GPU component availability cross-contaminated a different measurement.");
        var empty = new ProcessLoad.Frame(1,default,null,new("GPU —",null,null),"—",new(),new(new(),0,2));
        if (!ProcessLoad.Describe(empty,empty,TimeSpan.FromSeconds(2)).Contains("нет сопоставимых пар"))
            throw new InvalidOperationException("Empty process/TCP view presented a measured rate.");
        var noTcp = empty with { Rows = new() { [(123,456)] = new("fixture",TimeSpan.Zero,1024,null) } };
        if (!ProcessLoad.Describe(noTcp,noTcp,TimeSpan.FromSeconds(2)).Contains("нет сопоставимых пар"))
            throw new InvalidOperationException("Disabled EStats presented a measured rate.");
        DiagnosticsNav.IsChecked=true;SelectMonitorReference(MonitorRouteNetwork,new RoutedEventArgs());
        MonitorNetworkDetails.IsExpanded=true;monitorReport.BringIntoView(); UpdateLayout();
        if (!canMeasureNetwork || monitorButton.IsEnabled || monitoring!=null)
            throw new InvalidOperationException("Unexpected initial monitoring state.");
        VerifyTcpHistoryControls();
        ReadNetworkAdapters();
        if (networkAdapter.Items.Count>1)
        {
            networkAdapter.SelectedIndex=1;
            if (!monitorButton.IsEnabled) throw new InvalidOperationException("Selected adapter did not enable passive monitoring.");
            monitorButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (monitoring is null) throw new InvalidOperationException("Passive monitor did not start.");
            try
            {
                for (int i = 0; i < 48 && !monitorHasMeasuredInterval && monitoring is not null; i++)
                    await Task.Delay(100);
                if (monitoring is null) throw new InvalidOperationException("Passive sampling ended early.");
                monitorButton.BringIntoView(); UpdateLayout();
                CaptureWindow(System.IO.Path.Join(directory, monitorHasMeasuredInterval
                    ? "network-v9-monitor.png" : "network-v9-adapter-unavailable.png"));
            }
            finally
            {
                monitoring?.Cancel();
                for(int i=0;i<20 && monitoring!=null;i++) await Task.Delay(50);
                networkAdapter.SelectedIndex=0;
            }
            if (monitoring!=null || monitorButton.IsEnabled) throw new InvalidOperationException("Passive monitor did not stop.");
        }
        else
        {
            CaptureWindow(System.IO.Path.Join(directory,"network-v9-adapter-unavailable.png"));
            log.Write("network_monitor_v9_no_available_adapter");
        }
    }

    // Hosted contract only: no new network collection, no synthetic GUI is called a measurement.
    private void VerifyTcpHistoryControls()
    {
        if (!readTcpHistory.IsEnabled || !tcpHistoryWindow.IsEnabled || tcpHistoryWindow.SelectedIndex != 0)
            throw new InvalidOperationException("Explicit TCP history is not available on the Diagnostics page.");
        using var fixture = new CancellationTokenSource();
        tcpRead = fixture;
        tcpHistoryRunning = true;
        try
        {
            UpdateNetworkControls();
            if (tcpHistoryWindow.IsEnabled || readTcpTraffic.IsEnabled || !readTcpHistory.IsEnabled)
                throw new InvalidOperationException("TCP history permits a conflicting quick read or prevents manual stop.");
            var blank = new TcpSessionHistory(5, TimeProvider.System);
            var report = DescribeTcpHistory(blank, 5, "fixture");
            if (!report.Contains("0/5") || !report.Contains("Сопоставленных счётчиков нет"))
                throw new InvalidOperationException("TCP history reported unavailable counters as measured.");
        }
        finally
        {
            tcpRead = null;
            tcpHistoryRunning = false;
            UpdateNetworkControls();
        }
    }

    private async void ReadBitsClick(object sender,RoutedEventArgs e)
    {
        if(!canMeasureNetwork || !MonitorNetworkDetails.IsExpanded || bitsRead!=null)return;
        using var session=new CancellationTokenSource();bitsRead=session;
        bitsReport.Text="Проверяем состояние заданий текущего пользователя…";
        UpdateNetworkControls();
        try
        {
            var result=await Task.Run(()=>NetworkBackgroundDownloads.ReadAsync(session.Token),session.Token);
            session.Token.ThrowIfCancellationRequested();
            bitsReport.Text=result.State switch
            {
                "available" => $"Заданий на скачивание: {result.Downloads}; передают данные: {result.Transferring}; ожидают подключения: {result.QueuedOrConnecting}; на паузе: {result.Suspended}. Другие состояния включены только в общее число. Это снимок BITS, а не скорость сети или список всех загрузок.",
                "service_inactive" => "Служба BITS не работает. NEXORA не запускала её.",
                "bounded" => "Больше 64 заданий. Частичные цифры не показаны.",
                "timeout" => "Служба не ответила вовремя. Загрузки и настройки не изменены.",
                _ => "Снимок BITS недоступен. Это не означает, что загрузок нет."
            };
        }
        catch(OperationCanceledException) when(session.IsCancellationRequested){bitsReport.Text="Проверка отменена.";}
        finally{bitsRead=null;UpdateNetworkControls();}
    }

    private async void ReadTcpTrafficClick(object sender, RoutedEventArgs e)
    {
        if (tcpRead is not null) { if (!tcpHistoryRunning) tcpRead.Cancel(); return; }
        if (!canMeasureNetwork || !MonitorNetworkDetails.IsExpanded) return;
        using var session = new CancellationTokenSource();
        tcpRead = session;
        UpdateNetworkControls();
        tcpTrafficReport.Text = "Сопоставляем счётчики TCP в двух замерах…";
        try
        {
            var token = session.Token;
            var a = await Task.Run(() => TcpObservedTraffic.Capture(token), token);
            await Task.Delay(TimeSpan.FromSeconds(2), token);
            var b = await Task.Run(() => TcpObservedTraffic.Capture(token), token);
            token.ThrowIfCancellationRequested();
            var rates = TcpObservedTraffic.Compare(a,b,TimeProvider.System);
            tcpTrafficReport.Text = rates.Count == 0
                ? "Нет сопоставимых счётчиков. Это не означает, что трафика нет."
                : string.Join("\n", rates.Values.OrderByDescending(x => x.SentPerSecond + x.ReceivedPerSecond).ThenBy(x => x.Pid).Take(12)
                    .Select(x => $"PID {x.Pid}: ↓ {x.ReceivedPerSecond/1024:F1}  ↑ {x.SentPerSecond/1024:F1} КиБ/с · соединений: {x.Connections}"));
            tcpTrafficReport.Text += $"\nTCP IPv4/IPv6: видимых установленных соединений во втором снимке {b.VisibleEstablished}; " +
                $"пар счётчиков {rates.Values.Sum(x => x.Connections)}. Семейств без полной таблицы: {b.UnavailableFamilies}/2. " +
                "Показаны только наблюдавшиеся соединения, включая повторные передачи, без UDP. Это не весь трафик приложения.";
            if (rates.Count > 0)
            {
                string sampleReport = tcpTrafficReport.Text;
                tcpTrafficReport.Text = sampleReport + "\nПроверяем, сохраняется ли входящий трафик во втором интервале…";
                await Task.Delay(TimeSpan.FromSeconds(2), token);
                var c = await Task.Run(() => TcpObservedTraffic.Capture(token), token);
                token.ThrowIfCancellationRequested();
                var history = TcpObservedTraffic.ComparePersistentRx(a, b, c, TimeProvider.System);
                var steady = history.Values.Where(p => p.LowerRx >= TcpObservedTraffic.SustainedRxThreshold)
                    .OrderByDescending(p => p.LowerRx).ThenBy(p => p.Pid).Take(5).ToArray();
                var label = history.Count == 0 ? "Не удалось сопоставить соединения в обоих интервалах."
                    : steady.Length == 0 ? "Среди сопоставленных соединений нет PID с приёмом от 128 КиБ/с в обоих интервалах."
                    : "Приём от 128 КиБ/с в двух интервалах (первый → второй):\n" +
                      string.Join("\n", steady.Select(p => $"PID {p.Pid}: {p.FirstRx/1024:F1} → {p.SecondRx/1024:F1} КиБ/с"));
                tcpTrafficReport.Text = sampleReport + "\n" + label +
                    $" В третьем снимке семейств без полной таблицы: {c.UnavailableFamilies}/2. Это наблюдение TCP, а не определение назначения загрузки.";
            }
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        { if (canMeasureNetwork) tcpTrafficReport.Text = "Замер TCP отменён."; }
        finally { tcpRead = null; UpdateNetworkControls(); }
    }

    private async void ReadTcpHistoryClick(object sender, RoutedEventArgs e)
    {
        if (tcpRead is not null) { if (tcpHistoryRunning) { tcpRead.Cancel(); UpdateNetworkControls(); } return; }
        if (!canMeasureNetwork || !MonitorNetworkDetails.IsExpanded || tcpHistoryWindow.SelectedIndex is < 0 ||
            tcpHistoryWindow.SelectedIndex >= TcpSessionHistory.SupportedSeconds.Length) return;
        int target = TcpSessionHistory.SupportedSeconds[tcpHistoryWindow.SelectedIndex];
        int planned = target / TcpSessionHistory.CadenceSeconds;
        var clock = TimeProvider.System;
        var history = new TcpSessionHistory(planned, clock);
        using var manual = new CancellationTokenSource();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(target + 12));
        using var session = CancellationTokenSource.CreateLinkedTokenSource(manual.Token, deadline.Token);
        tcpRead = manual;
        tcpHistoryRunning = true;
        tcpTrafficReport.Text = "";
        UpdateNetworkControls();
        tcpHistoryReport.Text = $"Начинаем запись TCP на {target} с. Пакеты не отправляются.";
        try
        {
            for (int i = 0; i <= planned; i++)
            {
                if (i > 0) await Task.Delay(TimeSpan.FromSeconds(TcpSessionHistory.CadenceSeconds), session.Token);
                var (snapshot, at) = await Task.Run(() =>
                {
                    var value = TcpObservedTraffic.Capture(session.Token);
                    return (value, clock.GetTimestamp());
                }, session.Token);
                session.Token.ThrowIfCancellationRequested();
                history.Observe(snapshot, at);
                if (i != planned)
                    tcpHistoryReport.Text = $"Запись TCP: {i}/{planned} интервалов, сопоставлено {history.MeasuredIntervals}.";
            }
            tcpHistoryReport.Text = DescribeTcpHistory(history, planned, "Запись завершена.");
        }
        catch (OperationCanceledException) when (session.IsCancellationRequested)
        {
            if (canMeasureNetwork)
                tcpHistoryReport.Text = manual.IsCancellationRequested ? "Запись TCP отменена. Данные не сохранены."
                    : DescribeTcpHistory(history, planned, "Истёк срок записи. Результат неполный.");
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or NotSupportedException or
            System.Runtime.InteropServices.ExternalException)
        {
            if (canMeasureNetwork)
                tcpHistoryReport.Text = DescribeTcpHistory(history, planned, "Источник счётчиков недоступен. Результат неполный.");
        }
        finally
        {
            tcpRead = null;
            tcpHistoryRunning = false;
            UpdateNetworkControls();
        }
    }

    private static string DescribeTcpHistory(TcpSessionHistory history, int planned, string status)
    {
        static string Volume(UInt128 value) => (double)value < 1024 * 1024
            ? $"{(double)value / 1024:F1} КиБ" : $"{(double)value / (1024 * 1024):F2} МиБ";
        string text = $"{status} Интервалы со счётчиками: {history.MeasuredIntervals}/{planned}" +
            $" · наблюдение {history.ObservedDuration.TotalSeconds:F1} с." +
            $" Неполные таблицы IPv4/IPv6 в {history.Intervals.Count(x => x.UnavailableFamilies > 0)} инт.";
        if (history.Received is not { } rx || history.Sent is not { } tx)
            return text + "\nСопоставленных счётчиков нет. Это не означает, что трафика нет.";
        text += $"\nПо сопоставленным соединениям: ↓ {Volume(rx)} · ↑ {Volume(tx)}. Возможны повторные передачи и локальные соединения. Не весь сетевой трафик; UDP не учитывается.";
        var recent = history.Intervals.TakeLast(5);
        text += "\nПоследние интервалы (приём; сопоставлено/видимы): " + string.Join(" · ", recent.Select(x =>
            x.Received is { } bytes ? $"{Volume(bytes)} ({x.Matched}/{x.VisibleEstablished})" : "нет данных"));
        var continuous = history.TopContinuousOwners();
        if (continuous.Count > 0)
            text += "\nНепрерывно наблюдавшиеся соединения, по объёму приёма:" +
                string.Concat(continuous.Select(x => $"\nPID {x.Pid}: ↓ {Volume(x.Received)} · ↑ {Volume(x.Sent)} · соединений {x.Connections}"));
        return text;
    }

    private async void ReadSocketsClick(object sender, RoutedEventArgs e)
    {
        if (!canMeasureNetwork || !MonitorNetworkDetails.IsExpanded || readingSockets) return;
        long epoch=networkViewEpoch;readingSockets = true;
        UpdateNetworkControls();
        try
        {
            var snapshot = await Task.Run(NetworkSocketInventory.Read);
            if (!canMeasureNetwork||epoch!=networkViewEpoch) return;
            static string Count(int value, int mask, int index) => (mask & (1 << index)) != 0 ? "—" : value.ToString();
            var unavailable = snapshot.UnavailableMask;
            socketsReport.Text = $"TCP4 / TCP6 / UDP4 / UDP6. PID: {snapshot.Owners.Count}. " +
                "Число сокетов не измеряет трафик. UDP показывает локальные привязки." +
                (unavailable != 0 ? " Часть таблиц недоступна." : "") +
                (snapshot.Owners.Count > 24 ? " Показаны первые 24 PID." : "") + "\n" +
                string.Join("\n", snapshot.Owners.Take(24).Select(x => $"PID {x.Pid}: " +
                    $"{Count(x.Tcp4, unavailable, 0)} / {Count(x.Tcp6, unavailable, 1)} / " +
                    $"{Count(x.Udp4, unavailable, 2)} / {Count(x.Udp6, unavailable, 3)}"));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        { if (canMeasureNetwork) socketsReport.Text = "Снимок сокетов недоступен."; }
        finally { readingSockets = false; UpdateNetworkControls(); }
    }

    private void ResetNetworkClick(object sender, RoutedEventArgs e)
    {
        if (!canMeasureNetwork || networkMeasurement is not null) return;
        ClearNetworkBaseline();
        NetworkResult.Text = "Сравнение сброшено. Адрес и результаты не сохраняются после выхода из приложения.";
        UpdateNetworkControls();
    }

    private void CancelNetworkClick(object sender, RoutedEventArgs e)
    {
        networkMeasurement?.Cancel();
        UpdateNetworkControls();
    }

    private async void MeasureNetworkClick(object sender, RoutedEventArgs e)
    {
        if (!canMeasureNetwork || !MonitorActiveProbe.IsExpanded || networkMeasurement is not null) return;
        var scope = (NetworkProbeScope)NetworkScope.SelectedIndex;
        var condition = (ReportedNetworkCondition)NetworkCondition.SelectedIndex;
        if (!NetworkProbeTarget.TryCreate(NetworkTargetAddress.Text, scope, out var target) || target is null ||
            !Enum.IsDefined(condition))
        {
            NetworkResult.Text = "Нужен один допустимый IP-адрес для выбранной цели. Например, для проверки этого ПК: 127.0.0.1.";
            return;
        }

        // Reuse only an explicitly observed idle sample for the same target. Reject old or incomparable samples in the core.
        var idle = condition == ReportedNetworkCondition.Idle || networkIdle?.Target != target ? null : networkIdle;
        var idleRoute = networkIdleRoute;
        var idleTraffic = networkIdleTraffic;
        long idleTick = networkIdleTick;
        bool confirmed = networkSamePath.IsChecked == true;
        networkSamePath.IsChecked = false; // one-shot attestation
        var adapterId = (networkAdapter.SelectedItem as NetworkTrafficAdapter)?.Id;
        using var cancel = new CancellationTokenSource();
        networkMeasurement = cancel;
        UpdateNetworkControls();
        NetworkResult.Text = "Измеряем задержку… Выйди со страницы или нажми «Отменить», чтобы остановить проверку.";
        try
        {
            var seriesId = idle?.SeriesId ?? Guid.NewGuid();

            // Same bounded probe as before; only bracket with local route-table observations.
            var observation = await Task.Run(async () =>
            {
                var before = NetworkRouteNative.Read(target);
                cancel.Token.ThrowIfCancellationRequested();
                Task<NetworkProbeResult> Probe(CancellationToken token) => NetworkDiagnostics.MeasureAsync(target, seriesId, condition, token);
                (NetworkProbeResult result, NetworkTrafficSample? traffic) = adapterId is null
                    ? (await Probe(cancel.Token), null)
                    : await NetworkInterfaceTraffic.ObserveAsync(adapterId, Probe, cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                var after = NetworkRouteNative.Read(target);
                return (result, traffic, route: new NetworkRouteEvidence(before,after), ended: Environment.TickCount64);
            }, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (!canMeasureNetwork || !MonitorActiveProbe.IsExpanded) return;
            var (result, traffic, route, ended) = observation;
            var comparison = NetworkCenter.Compare(idle,result,idleRoute,route,confirmed,idleTick,ended);
            static string Ms(double? value) => value is double n ? $"{n:F1} мс" : "нет данных";
            var summary = $"Ответы: {result.Replies}/{result.Planned} · тайм-ауты: {result.Timeouts} · другие ответы сети: {result.OtherIpStatuses}.\n" +
                $"Медиана RTT: {Ms(result.MedianRttMs)} · p95: {Ms(result.P95RttMs)} · джиттер соседних ответов: {Ms(result.MeanAdjacentRttChangeMs)}.";
            if (result.ProbeUnavailable) summary += " Проверка прервалась из-за локальной ошибки.";
            else if (result.EchoWithoutReplyPercent is double rate) summary += $" Без ICMP-ответа: {rate:F1}%. Это не потери в игре.";
            summary += "\n" + DescribeProbeRoute(route,adapterId) + "\n" + DescribeEchoes(result);
            if (comparison is not null)
                summary += $"\nΔ RTT {Ms(comparison.MedianDeltaMs)} · P95 {Ms(comparison.P95DeltaMs)}" +
                    $"\nΔ джиттера {Ms(comparison.MeanAdjacentRttChangeDeltaMs)} · без ответа {comparison.EchoWithoutReplyDeltaPoints:+0.0;-0.0;0} п.п. Это сравнение ICMP, причина не установлена.";
            else if (condition is ReportedNetworkCondition.Download or ReportedNetworkCondition.Upload or ReportedNetworkCondition.MixedLoad)
                summary += "\nСравнение не подтверждено: нужен контрольный замер за последние 10 минут, совпадающий наблюдаемый интерфейс Windows и подтверждение условий. Смена интерфейса или неизвестная привязка блокирует дельты.";
            if (adapterId is not null)
            {
                static string Rates(NetworkTrafficSample x) =>
                    $"↓ {x.ReceiveMegabitsPerSecond:F2} · ↑ {x.SendMegabitsPerSecond:F2} Мбит/с";
                summary += traffic is { } sample
                    ? $"\nВесь трафик адаптера за {sample.Duration.TotalSeconds:F1} с: {Rates(sample)}" +
                      $" (↓ {sample.BytesReceived:N0} · ↑ {sample.BytesSent:N0} байт). Это не скорость тарифа."
                    : "\nТрафик адаптера: нет данных для этого замера.";
                if (traffic is { } current && idleTraffic is { } baseline && baseline.AdapterId == current.AdapterId &&
                    comparison is not null && route.Stable && route.Before?.AdapterId == current.AdapterId)
                    summary += $"\nТот же адаптер в контрольном замере: {Rates(baseline)}.";
            }
            if (idle != null && (!route.Stable || !NetworkCenter.SameInterface(idleRoute?.Before,route.Before) ||
                ended < idleTick || ended-idleTick > 600_000))
            {
                ClearNetworkBaseline();
                summary += "\nКонтрольный замер сброшен: привязка не подтверждена или истёк срок.";
            }
            NetworkResult.Text = summary;
            if (condition == ReportedNetworkCondition.Idle)
            {
                networkIdle = result.Complete && route.Stable ? result : null;
                networkIdleTraffic = networkIdle is not null ? traffic : null;
                networkIdleRoute = networkIdle is not null ? route : null;
                networkIdleTick = networkIdle is not null ? ended : 0;
                if (networkIdle == null) summary += "\nКонтрольный замер не сохранён: серия или привязка интерфейса не подтверждена.";
                else summary += "\nКонтрольный замер сохранён в памяти этой страницы. Для сравнения подтверди условия.";
                NetworkResult.Text = summary;
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested)
        {
            if (canMeasureNetwork && MonitorActiveProbe.IsExpanded) NetworkResult.Text = "Измерение отменено.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.Net.NetworkInformation.NetworkInformationException)
        {
            if (canMeasureNetwork && MonitorActiveProbe.IsExpanded) NetworkResult.Text = "Источник диагностики недоступен.";
        }
        finally { networkMeasurement = null; UpdateNetworkControls(); }
    }

    private static string DescribeProbeRoute(NetworkRouteEvidence route, string? selected)
    {
        if (!route.Stable)
            return route.Before != null && route.After != null
                ? "Выбранный Windows интерфейс изменился между наблюдениями."
                : "Привязка к интерфейсу Windows недоступна; трафик адаптера не привязан к ICMP.";
        var observed = route.Before!;
        string text = $"Windows: {observed.Name} · индекс {observed.Index} · IPv{(observed.Family == System.Net.Sockets.AddressFamily.InterNetwork ? 4 : 6)} (до/после совпадает).";
        if (selected != null) text += selected == observed.AdapterId
            ? " Выбранный для счётчиков адаптер совпадает."
            : " Выбранный для счётчиков адаптер отличается.";
        return text + " Это наблюдение таблицы маршрутов, не подтверждение полного маршрута или VPN-туннеля.";
    }

    private static string DescribeEchoes(NetworkProbeResult result)
    {
        var attempts = NetworkCenter.Attempts(result);
        if (attempts == null) return "Последовательность запросов недоступна.";
        string Echo(NetworkEcho e) => e.Kind switch
        {
            NetworkEchoKind.Reply => $"{e.RoundTripMs} мс",
            NetworkEchoKind.Timeout => "тайм-аут",
            NetworkEchoKind.OtherIpStatus => "другой IP-статус",
            _ => "локальная ошибка"
        };
        var rows = attempts.Select((e,i) => $"{i+1}: {Echo(e)}").Chunk(4)
            .Select(group => string.Join(" · ",group));
        return "Запросы в исходном порядке:\n" + string.Join("\n",rows) +
            $"\nНе выполнено: {result.Planned-attempts.Count}. P95 по максимум 12 ответам — ориентировочная оценка.";
    }
}
