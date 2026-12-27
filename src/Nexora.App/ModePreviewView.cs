using System.Windows.Controls;
using System.Windows.Media;
using Nexora.Core;

namespace Nexora.App;

// Shared presentation of the actual typed built-in/imported preset preview.
// No SettingsStore, commit, import, profile read, automation or process entry.
internal static class ModePreviewView
{
    internal static void Render(ModeProfile preset,Preferences next,TextBlock name,TextBlock details,Border accent)
    {
        string theme=next.Theme switch { "Dark"=>"Тёмная", "Light"=>"Светлая", _=>"Как в Windows" };
        name.Text=preset.Name;
        details.Text=$"{theme} · акцент {next.Accent}\nМеньше движения: {(next.ReduceMotion?"да":"нет")}";
        object? swatch=ColorConverter.ConvertFromString(next.Accent);
        if(swatch is Color color)
        {
            var brush=new SolidColorBrush(color);
            brush.Freeze();
            accent.Background=brush;
        }
    }
}
