using System.Windows;
using System.Windows.Threading;
using DisplayUnplug.Core.Displays;
using DisplayUnplug.Services;
using DisplayUnplug.ViewModels;

namespace DisplayUnplug.Views;

/// <summary>Shows the number of a display on that display for a moment.</summary>
public partial class IdentifyWindow : Window
{
    private static readonly List<IdentifyWindow> Open = [];

    private IdentifyWindow() => InitializeComponent();

    internal static void ShowAll(IReadOnlyList<TileViewModel> tiles, DisplaySnapshot now)
    {
        CloseAll();
        foreach (var tile in tiles)
        {
            if (now.Find(tile.DevicePath)?.Mode is not { } mode) continue;
            var window = new IdentifyWindow { DataContext = tile };
            window.ContentRendered += (_, _) =>
            {
                Placement.Center(window, mode.X + mode.Width / 2, mode.Y + mode.Height / 2);
                window.Opacity = 1;
            };
            Open.Add(window);
            window.Show();
        }
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
        var shown = Open.ToList();
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            foreach (var window in shown) window.Close();
            Open.RemoveAll(shown.Contains);
        };
        timer.Start();
    }

    private static void CloseAll()
    {
        foreach (var window in Open) window.Close();
        Open.Clear();
    }
}
