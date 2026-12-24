using System.Drawing;
using System.Windows;
using System.Windows.Controls;
using CommunityToolkit.Mvvm.Input;
using DisplayUnplug.Core;
using DisplayUnplug.ViewModels;
using H.NotifyIcon;

namespace DisplayUnplug.Services;

internal sealed class TrayService : IDisposable
{
    private readonly AppServices _app;
    private readonly Action _open, _exit;
    private readonly Icon _normal, _badge;
    private readonly TaskbarIcon _icon;

    internal ContextMenu Menu => _icon.ContextMenu!;

    public TrayService(AppServices app, Action open, Action exit)
    {
        (_app, _open, _exit) = (app, open, exit);
        _normal = Load("app.ico");
        _badge = Load("badge.ico");
        _icon = new TaskbarIcon
        {
            Icon = _normal,
            ToolTipText = "DisplayUnplug",
            NoLeftClickDelay = true,
            LeftClickCommand = new RelayCommand(open),
            ContextMenu = new ContextMenu(),
        };

        // Filled before every opening, so that nothing has to be kept up to date.
        _icon.PreviewTrayContextMenuOpen += (_, _) => Fill();
        Fill();
        _icon.ForceCreate(enablesEfficiencyMode: false);
    }

    public bool HasBadge { set => _icon.Icon = value ? _badge : _normal; }

    public void Dispose()
    {
        _icon.Dispose();
        _normal.Dispose();
        _badge.Dispose();
    }

    internal void Fill()
    {
        var view = _app.Coordinator.View;
        var items = _icon.ContextMenu!.Items;
        items.Clear();
        foreach (var configuration in view.Configurations)
        {
            items.Add(new MenuItem
            {
                Header = new TextBlock { Text = configuration.Name },
                InputGestureText = configuration.Shortcut ?? "",
                IsCheckable = true,
                IsChecked = view.ActiveConfigurations.Contains(configuration.Id),
                IsEnabled = view.ConfirmUntil is null,
                Command = new RelayCommand(() => _ = _app.ApplyAsync(configuration)),
            });
        }
        if (view.Configurations.Count > 0) items.Add(new Separator());
        items.Add(new MenuItem
        {
            Header = "Activate all",
            InputGestureText = _app.Settings.RescueShortcut,
            Command = new RelayCommand(() => _ = _app.ActivateAllAsync()),
        });
        items.Add(new MenuItem { Header = "Open DisplayUnplug", Command = new RelayCommand(_open) });
        items.Add(new Separator());
        items.Add(new MenuItem { Header = "Exit", Command = new RelayCommand(_exit) });
    }

    private static Icon Load(string name)
    {
        using var stream = Application.GetResourceStream(new Uri($"pack://application:,,,/Assets/{name}")).Stream;
        return new Icon(stream);
    }
}
