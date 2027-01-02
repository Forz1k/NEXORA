using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Nexora.Core;

namespace Nexora.App;

public partial class MainWindow
{
    private readonly Button powerInspect = new() { Content = "Снимок питания", Margin = new(0,0,6,6) };
    private readonly Button powerBaseline = new() { Content = "Запомнить исходное", Margin = new(0,0,6,6) };
    private readonly Button powerCompare = new() { Content = "Сравнить с исходным", Margin = new(0,0,6,6) };
    private readonly Button powerForget = new() { Content = "Сбросить снимок", Margin = new(0,0,0,6) };
    private readonly TextBlock powerStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new(0,3,0,6) };
    private readonly TextBlock powerBaselineStatus = new() { TextWrapping = TextWrapping.Wrap };
    private bool powerInstalled, powerBusy, powerAllowedBefore;
    private int powerRevision;
    private string? powerProfile;
    private (AdaptivePowerSnapshot Snapshot, DateTimeOffset At)? powerReference;

    private bool MayInspectPower => powerInstalled && !gameWindowClosed && CanEditGames && !safeMode && !readOnly &&
        !desktopSessionLocked && WindowState != WindowState.Minimized && powerInspect.IsVisible && SelectedGame is not null;

    private void InstallAdaptivePower(Panel host)
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "Диагностика активной схемы Windows и её параметров CPU от сети/батареи. Исходный снимок можно сравнить после ручной смены схемы. NEXORA не изменяет настройки питания и не обещает прирост FPS.",
            TextWrapping = TextWrapping.Wrap, Margin = new(0,0,0,5)
        });
        var buttons = new WrapPanel();
        buttons.Children.Add(powerInspect); buttons.Children.Add(powerBaseline);
        buttons.Children.Add(powerCompare); buttons.Children.Add(powerForget);
        panel.Children.Add(buttons); panel.Children.Add(powerBaselineStatus); panel.Children.Add(powerStatus);
        host.Children.Add(new Expander { Header = "Adaptive Power · диагностика и сравнение", Content = panel, Margin = new(0,8,0,6) });
        powerInstalled = true;
        powerInspect.Click += async (_, _) => await ReadAdaptivePowerAsync(0);
        powerBaseline.Click += async (_, _) => await ReadAdaptivePowerAsync(1);
        powerCompare.Click += async (_, _) => await ReadAdaptivePowerAsync(2);
        powerForget.Click += (_, _) =>
        {
            powerReference = null; powerRevision++; powerStatus.Text = ""; SyncAdaptivePower();
        };
        powerInspect.IsVisibleChanged += (_, _) => SyncAdaptivePower();
        StateChanged += (_, _) => SyncAdaptivePower();
        Closed += (_, _) => { powerInstalled = false; powerRevision++; powerReference = null; };
        SyncAdaptivePower();
    }

    private void SyncAdaptivePower()
    {
        if (!powerInstalled) return;
        string? selected = SelectedGame?.Executable;
        if (!string.Equals(powerProfile, selected, StringComparison.OrdinalIgnoreCase))
        {
            powerProfile = selected; powerReference = null; powerRevision++; powerStatus.Text = "";
        }
        bool allowed = MayInspectPower;
        if (allowed != powerAllowedBefore)
        {
            powerAllowedBefore = allowed; powerRevision++;
            if (!allowed) powerStatus.Text = "";
        }
        powerInspect.IsEnabled = powerBaseline.IsEnabled = allowed && !powerBusy;
        powerCompare.IsEnabled = powerForget.IsEnabled = allowed && !powerBusy && powerReference.HasValue;
        powerBaselineStatus.Text = powerReference is { } value
            ? $"Исходный снимок: {value.At.ToLocalTime():dd.MM HH:mm:ss} · {AdaptivePowerPolicy.SchemeLabel(value.Snapshot.Scheme)} · только в памяти"
            : "Исходный снимок не сохранён.";
    }

    private async Task ReadAdaptivePowerAsync(int mode)
    {
        if (!MayInspectPower || powerBusy || (mode == 2 && powerReference == null)) return;
        int revision = powerRevision;
        var before = powerReference;
        powerBusy = true; SyncAdaptivePower(); powerStatus.Text = "Читаем два снимка схемы и параметров…";
        try
        {
            var result = await Task.Run(AdaptivePowerNative.Capture);
            if (!MayInspectPower || revision != powerRevision) return;
            if (result is not { } snapshot)
            {
                powerStatus.Text = "Согласованный снимок недоступен. Исходные данные не изменены; повтори замер.";
                return;
            }
            string message = DescribeAdaptivePower(snapshot);
            if (mode == 1)
            {
                powerReference = (snapshot, DateTimeOffset.UtcNow);
                message += "\nИсходный снимок сохранён в памяти текущего профиля.";
            }
            else if (mode == 2 && before is { } basis)
            {
                var comparison = AdaptivePowerPolicy.Compare(basis.Snapshot, snapshot);
                message += "\n" + (comparison.Result switch
                {
                    AdaptivePowerMatch.Changed => "Обнаружены отличия от исходного снимка.",
                    AdaptivePowerMatch.Partial => "Совпадение не подтверждено полностью: часть данных недоступна.",
                    _ => "Проверенные поля совпадают с исходным снимком."
                });
                message += $" Схема: {(comparison.SchemeChanged ? "другая" : "та же")}; источник: {(comparison.SourceChanged ? "изменился" : basis.Snapshot.AcLine.HasValue && snapshot.AcLine.HasValue ? "совпадает" : "не подтверждён")}; CPU-поля: {comparison.Compared}/6 сопоставимы.";
                message += "\nИсходно: сеть " + PowerPolicyText(basis.Snapshot.Ac) + "; батарея " + PowerPolicyText(basis.Snapshot.Dc) + ".";
                message += "\nЭто не проверка всех настроек Windows и не автоматическое восстановление.";
            }
            powerStatus.Text = message;
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            if (MayInspectPower && revision == powerRevision) powerStatus.Text = "Диагностика недоступна. Настройки не изменены.";
        }
        finally { powerBusy = false; SyncAdaptivePower(); }
    }

    private static string PowerPolicyText(PowerCpuPolicy p)
    {
        static string P(byte? n) => n.HasValue ? n.Value + "%" : "—";
        return $"min {P(p.Minimum)} / max {P(p.Maximum)} / EPP {P(p.Epp)}";
    }

    private static string DescribeAdaptivePower(AdaptivePowerSnapshot p)
    {
        string source = p.AcLine switch { 0 => "батарея", 1 => "от сети", _ => "неизвестен" };
        string advice = AdaptivePowerPolicy.Advise(p) switch
        {
            AdaptivePowerAdvice.Battery => "Работа от батареи: сравнивай игровые результаты при одинаковом источнике; не отключай энергосбережение автоматически.",
            AdaptivePowerAdvice.ReviewMaximum => "В схеме от сети максимум CPU ниже 100%. Это повод проверить настройку в отдельном A/B-тесте, а не доказательство ограничения FPS.",
            AdaptivePowerAdvice.ReviewMinimum => "В схеме от сети высокий минимум CPU. Сравни нагрев, шум и frametime с исходной схемой; польза не гарантирована.",
            AdaptivePowerAdvice.NoSpecificWarning => "По доступным параметрам нет отдельного предупреждения. Это не оценка фактической частоты или FPS.",
            _ => "Источник питания неизвестен: рекомендация по активной ветви не сформирована."
        };
        return $"Схема: {AdaptivePowerPolicy.SchemeLabel(p.Scheme)} · {p.Scheme:D}\nИсточник: {source}\nСеть: {PowerPolicyText(p.Ac)}\nБатарея: {PowerPolicyText(p.Dc)}\n" +
            "Значения схемы, не измеренная частота. EPP применим только при поддержке платформы; режимы Windows/OEM и другие классы CPU могут отличаться.\n" + advice;
    }
}
