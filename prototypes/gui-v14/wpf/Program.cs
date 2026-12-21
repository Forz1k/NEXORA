using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Nexora.GuiResearch;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is not [] and not ["--qa-wpf"]) return 2;
        using var source = Assembly.GetExecutingAssembly().GetManifestResourceStream("fixture.dashboard.json")!;
        using var data = JsonDocument.Parse(source);
        var app = new Application();
        var window = new Window
        {
            Title = "NEXORA GUI Research • WPF", Width = 1024, Height = 720,
            MinWidth = 360, MinHeight = 400, Background = new SolidColorBrush(Color.FromRgb(16, 18, 28)),
            Foreground = Brushes.GhostWhite, ShowInTaskbar = true
        };
        var nav = new TabControl { Margin = new Thickness(18), Background = new SolidColorBrush(Color.FromRgb(26, 32, 48)) };
        var expected = new[] { "overview", "system-care", "gaming-boost", "processes", "widgets", "settings" };
        var actual = data.RootElement.GetProperty("pages").EnumerateArray().ToArray();
        if (data.RootElement.GetProperty("schema").GetString() != "nexora.gui.fixture.v14" ||
            !actual.Select(x => x.GetProperty("id").GetString()).SequenceEqual(expected)) return 3;
        foreach (var page in actual)
        {
            var pageTitle = page.GetProperty("title").GetString();
            var view = new StackPanel { Margin = new Thickness(18) };
            void Add(string? text, double size = 15, bool bold = false)
            {
                view.Children.Add(new TextBlock
                {
                    Text = text, Foreground = Brushes.GhostWhite, FontSize = size, TextWrapping = TextWrapping.Wrap,
                    FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, Margin = new Thickness(0, 3, 0, 7)
                });
            }
            Add(data.RootElement.GetProperty("scope").GetString(), 12);
            Add(pageTitle, 31, true); Add(page.GetProperty("summary").GetString());
            foreach (var row in page.GetProperty("items").EnumerateArray())
            {
                Add(row.GetProperty("label").GetString(), 15);
                Add(row.GetProperty("value").GetString(), 20, true);
                Add(row.GetProperty("detail").GetString(), 14);
            }
            var tab = new TabItem { Header = pageTitle, Content = new ScrollViewer { Content = view } };
            AutomationProperties.SetName(tab, pageTitle!);
            nav.Items.Add(tab);
        }
        window.Content = nav;
        if (args.Length == 0)
        {
            bool reported = false;
            window.ContentRendered += (_, _) =>
            {
                if (reported || nav.Items.Count != expected.Length || !nav.IsVisible) return;
                reported = true;
                Console.WriteLine("NEXORA_GUI_READY v15 wpf");
                Console.Out.Flush();
            };
        }
        else
        {
            window.ContentRendered += (_, _) =>
            {
                var visited = new List<string>();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                timer.Tick += (_, _) =>
                {
                    if (visited.Count == expected.Length)
                    {
                        timer.Stop();
                        Console.WriteLine(JsonSerializer.Serialize(new { schema = "nexora.wpf.ui.v14",
                            outcome = "PASS", pages = visited, scope = "standalone WPF research shell; not existing Studio or hardware acceptance" }));
                        app.Shutdown(0); return;
                    }
                    nav.SelectedIndex = visited.Count;
                    visited.Add(expected[nav.SelectedIndex]);
                };
                timer.Start();
            };
        }
        return app.Run(window);
    }
}
