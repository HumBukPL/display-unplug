#if DEBUG
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DisplayUnplug.Core;
using DisplayUnplug.Services;
using DisplayUnplug.ViewModels;
using DisplayUnplug.Views;

namespace DisplayUnplug;

/// <summary>Renders the main views of the demo to files: --demo --screenshots folder.</summary>
internal static class Screenshots
{
    /// <summary>The default accent of Windows, whatever this computer uses.</summary>
    private static readonly Color Blue = Color.FromRgb(0x4C, 0xC2, 0xFF), DarkBlue = Color.FromRgb(0x00, 0x5F, 0xB8);

    public static async Task TakeAsync(AppServices app, MainWindow window, TrayService tray, string folder)
    {
        Directory.CreateDirectory(folder);
        var model = (MainViewModel)window.DataContext;
        var c = app.Coordinator;
        await Save(window, folder, "first-run");

        var work = await c.SaveConfigurationAsync();
        await app.HideAsync("demo4");
        await c.UpdateConfigurationAsync(work);
        await c.RenameConfigurationAsync(work, "Work");
        await app.HideAllExceptAsync("demo4");
        await Task.Delay(300);
        if (Application.Current.Windows.OfType<ConfirmWindow>().FirstOrDefault() is { } confirm) await Save(confirm, folder, "confirm");
        await c.KeepAsync();
        var racing = await c.SaveConfigurationAsync();
        await c.RenameConfigurationAsync(racing, "Racing");
        await c.SetShortcutAsync(racing, "Ctrl+Alt+2");
        await Save(window, folder, "tv-only");
        model.Configurations[1].IsEditing = true;
        await Save(window, folder, "rename");
        model.Configurations[1].IsEditing = false;
        var more = Find<System.Windows.Controls.Button>(window).First(b => b.ContextMenu is not null && b.Content is "\uE712");
        more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        await Save(more.ContextMenu, folder, "card-menu", fill: true);
        more.ContextMenu.IsOpen = false;
        await app.ApplyAsync(c.View.Configurations[0]);
        await c.KeepAsync();

        foreach (var (theme, name) in new[] { (ThemeMode.Dark, "dark"), (ThemeMode.Light, "light") })
        {
            app.Change(s => s with { Theme = theme.Value });
            app.Accent.Set(theme == ThemeMode.Dark ? Blue : DarkBlue);
            await Save(window, folder, $"main-{name}");
            model.OpenSettingsCommand.Execute(null);
            await Save(window, folder, $"settings-{name}");
            model.OpenLogCommand.Execute(null);
            model.Log.Rows.FirstOrDefault()!.IsOpen = true;
            await Save(window, folder, $"log-{name}");
            model.GoBackCommand.Execute(null);
            model.GoBackCommand.Execute(null);
        }

        app.Change(s => s with { Accent = "Teal" });
        model.SelectCommand.Execute(model.Tiles[3]);
        app.Report(AppError.Rejected("LG TV could not be activated") with { Operation = "demo" });
        await Save(window, folder, "accent-error-light");
        var toast = new ToastWindow(new Toast("LG TV was hidden again", "Windows turned it back on.", TimeSpan.FromSeconds(8), ("Keep it active", () => { })));
        toast.Show();
        await Save(toast, folder, "toast");
        toast.Close();
        tray.Fill();
        var menu = tray.Menu;
        menu.IsOpen = true;
        await Save(menu, folder, "tray", fill: true);
        menu.IsOpen = false;
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await Save(window, folder, "small");
    }

    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var deeper in Find<T>(child)) yield return deeper;
        }
    }

    private static async Task Save(Window window, string folder, string name)
    {
        // A new theme rebuilds the content first.
        await Task.Delay(300);
        await Save((FrameworkElement)VisualTreeHelper.GetChild(window, 0), folder, name, window is not ToastWindow);
    }

    private static async Task Save(FrameworkElement content, string folder, string name, bool fill)
    {
        await Task.Delay(100);
        await content.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        var size = new Size(content.ActualWidth, content.ActualHeight);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            // The real background is drawn by Windows and is not part of the picture.
            if (fill) context.DrawRectangle((Brush)Application.Current.FindResource("SolidBackgroundFillColorBaseBrush"), null, new Rect(size));
            context.DrawRectangle(new VisualBrush(content) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size) }, null, new Rect(size));
        }
        var bitmap = new RenderTargetBitmap((int)size.Width, (int)size.Height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        await using var stream = File.Create(Path.Combine(folder, name + ".png"));
        encoder.Save(stream);
    }
}
#endif
