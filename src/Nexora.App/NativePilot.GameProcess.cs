using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Nexora.App;

internal sealed partial class NativePilot
{
    private readonly GameProcessObserveDelegate? gameProcessObserve;
    private const uint GameProcessResultSize = 32;

    [StructLayout(LayoutKind.Sequential)]
    internal struct GameProcessReadout
    {
        internal uint Size, Pid, Session, Priority;
        internal ulong CreationFileTime, CpuTime100Ns;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GameProcessObserveDelegate(uint pid, ulong creationFileTime,
        [In,MarshalAs(UnmanagedType.LPArray,SizeParamIndex=3)] ushort[] expectedImage, uint pathUnits,
        out GameProcessReadout output, uint outputSize);

    internal GameProcessReadout? ObserveGameProcess(int pid,long creationFileTime,string image)
    {
        if (gameProcessObserve is not { } native || pid <= 0 || creationFileTime <= 0 ||
            !GameProcessProbe.IsLocalGamePath(image) || Marshal.SizeOf<GameProcessReadout>() != GameProcessResultSize)
            return null;
        ushort[] path = image.Select(c=>(ushort)c).ToArray();
        return WithModule<GameProcessReadout?>(() =>
            native((uint)pid,(ulong)creationFileTime,path,(uint)path.Length,out var view,GameProcessResultSize) == 0 &&
            view.Size == GameProcessResultSize && view.Pid == (uint)pid && view.Session != 0 &&
            view.CreationFileTime == (ulong)creationFileTime && view.CpuTime100Ns <= (ulong)long.MaxValue &&
            view.Priority is 0x20 or 0x40 or 0x80 or 0x100 or 0x4000 or 0x8000 ? view : null);
    }

    private bool CompareGameProcessFixture()
    {
        // Only this QA process, with C# independently observing the exact held process and its executable.
        if (gameProcessObserve is null) return false;
        using var own = Process.GetCurrentProcess();
        if (own.SessionId == 0)
        {
            Console.WriteLine("NEXORA V13 process observation: NOT_RUN in noninteractive session 0.");
            return true;
        }
        if (ProcessLease.Inspect(own.Id) is not { } expected) return false;
        if (ObserveGameProcess(own.Id,expected.Born,expected.Image) is not { } actual ||
            actual.Session != own.SessionId || actual.Priority != (uint)own.PriorityClass ||
            ObserveGameProcess(own.Id,expected.Born==1 ? 2 : expected.Born-1,expected.Image) is not null ||
            ObserveGameProcess(own.Id,expected.Born,expected.Image+".exe") is not null ||
            ObserveGameProcess(own.Id,expected.Born,expected.Image) is not { } next ||
            next.CpuTime100Ns < actual.CpuTime100Ns)
            return false;
        Console.WriteLine("NEXORA V13 process observation: pinned own PID generation, exact image, current priority and cumulative CPU; no writes.");
        return true;
    }
}

public partial class MainWindow
{
    private void InstallNativeGameInspector(StackPanel panel)
    {
        if (!NativePilot.IsPackaged || !desktopAllowed || safeMode || readOnly) return;
        var check = new Button { Content = "Проверить выбранный процесс (Rust)", Margin = new(0,6,0,2) };
        var status = new TextBlock { TextWrapping=TextWrapping.Wrap,Margin=new(0,2,0,4) };
        panel.Children.Add(check);
        panel.Children.Add(status);
        GamePicker.SelectionChanged += (_,_) => status.Text = "";
        check.Click += async (_,_) =>
        {
            if (!CanEditGames || SelectedGame is not { } selected)
            {
                status.Text = "Сначала выбери игровой профиль.";
                return;
            }
            check.IsEnabled = false;
            status.Text = "Проверяем только исполняемые файлы выбранного профиля…";
            try
            {
                var report = await Task.Run(() =>
                {
                    using var pilot = NativePilot.OpenPackaged();
                    foreach (string path in selected.Paths())
                    {
                        if (!GameProcessProbe.IsLocalGamePath(path)) continue;
                        var (presence,generation) = GameProcessProbe.Observe(path);
                        if (presence != Nexora.Core.GamePresence.Running) continue;
                        if (pilot.ObserveGameProcess(generation.Pid,generation.CreationFileTime,path) is not { } native)
                            continue;
                        var priority = native.Priority switch
                        {
                            0x20 => "обычный",
                            0x40 => "низкий",
                            0x4000 => "ниже обычного",
                            0x8000 => "выше обычного",
                            0x80 => "высокий",
                            _ => "реального времени"
                        };
                        var cpu = TimeSpan.FromTicks((long)native.CpuTime100Ns);
                        return $"Профиль подтверждён: PID {native.Pid}, приоритет {priority}, суммарное время CPU {cpu.TotalSeconds:F2} с. Ничего не изменено.";
                    }
                    return "Не удалось подтвердить работающий процесс выбранного профиля через C# и Rust. Игровой режим не изменён.";
                });
                if (!gameWindowClosed && SelectedGame == selected) status.Text = report;
            }
            catch (Exception ex) when (NativePilot.IsUnavailable(ex) || ex is System.Security.SecurityException ||
                ex is System.ComponentModel.Win32Exception)
            {
                if (!gameWindowClosed && SelectedGame == selected)
                    status.Text = "Нативная проверка недоступна. Обычный игровой режим C# не изменён.";
            }
            finally { if (!gameWindowClosed) check.IsEnabled = true; }
        };
    }
}
