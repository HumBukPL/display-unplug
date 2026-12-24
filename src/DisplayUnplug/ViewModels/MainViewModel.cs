using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DisplayUnplug.Core;
using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.ViewModels;

internal enum Page { Displays, Settings, Log }

internal sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan WarningTime = TimeSpan.FromSeconds(8);

    private readonly AppServices _app;
    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer _hideNotice = new() { Interval = WarningTime };
    private CoordinatorView _view;
    private string? _selectedPath;
    private Size _area;
    private Func<Task>? _retry;
    private (Configuration Configuration, int Index)? _deleted;

    public MainViewModel(AppServices app)
    {
        _app = app;
        _view = app.Coordinator.View;
        Settings = new SettingsViewModel(app);
        Log = new LogViewModel(app);
        _app.Coordinator.Changed += OnChanged;
        _app.Reported += Show;
        _app.SettingsChanged += Update;
        _hideNotice.Tick += (_, _) => CloseNotice();
        Update();
    }

    public SettingsViewModel Settings { get; }
    public LogViewModel Log { get; }
    public ObservableCollection<TileViewModel> Tiles { get; } = [];
    public ObservableCollection<ConfigurationViewModel> Configurations { get; } = [];

    [ObservableProperty] public partial Page Page { get; set; }
    [ObservableProperty] public partial TileViewModel? Selected { get; set; }
    [ObservableProperty] public partial string Status { get; set; } = "";
    [ObservableProperty] public partial string? Audio { get; set; }
    [ObservableProperty] public partial bool HasConfigurations { get; set; }
    [ObservableProperty] public partial AppError? Notice { get; set; }
    [ObservableProperty] public partial int NoticeCount { get; set; }
    [ObservableProperty] public partial bool CanRetry { get; set; }
    [ObservableProperty] public partial bool CanRestoreDeleted { get; set; }
    [ObservableProperty] public partial bool IsIdle { get; set; } = true;

    private bool CanChange => IsIdle && _view.ConfirmUntil is null;
    private bool CanUndo => CanChange && _view.CanUndo;
    private bool CanActivateAll => IsIdle && _view.Now.Displays.Any(d => !d.IsActive);

    public void Dispose()
    {
        _app.Coordinator.Changed -= OnChanged;
        _app.Reported -= Show;
        _app.SettingsChanged -= Update;
        _hideNotice.Stop();
        Log.Dispose();
    }

    /// <summary>Called when the area for tiles gets a new size.</summary>
    public void Resize(Size area)
    {
        _area = area;
        ArrangeTiles();
    }

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private Task Undo() => Do(_app.UndoAsync);

    [RelayCommand(CanExecute = nameof(CanActivateAll))]
    private Task ActivateAll() => Do(_app.ActivateAllAsync);

    [RelayCommand]
    private void Identify() => Views.IdentifyWindow.ShowAll(Tiles.Where(t => t.IsActive).ToList(), _view.Now);

    [RelayCommand]
    private void Select(TileViewModel tile)
    {
        _selectedPath = tile.DevicePath;
        Selected = tile;
        foreach (var t in Tiles) t.IsSelected = t == tile;
        NotifyCommands();
    }

    private bool CanHide(TileViewModel? tile) => CanChange && tile is { IsActive: true } && _view.Now.Active.Count() > 1;
    private bool CanActivate(TileViewModel? tile) => CanChange && tile is { IsActive: false, IsWaiting: false };
    private bool CanHideOthers(TileViewModel? tile) => CanChange && tile is { IsConnected: true }
        && (!tile.IsActive || _view.State.Displays.Any(d => d.DevicePath != tile.DevicePath && !d.Hidden));
    private bool CanSetPrimary(TileViewModel? tile) => CanChange && tile is { IsActive: true, IsPrimary: false };
    private bool CanForget(TileViewModel? tile) => CanChange && tile is { IsConnected: false };

    [RelayCommand(CanExecute = nameof(CanHide))]
    private Task Hide(TileViewModel tile) => Do(() => _app.HideAsync(tile.DevicePath), tile);

    [RelayCommand(CanExecute = nameof(CanActivate))]
    private Task Activate(TileViewModel tile) => Do(() => _app.ActivateAsync(tile.DevicePath), tile);

    [RelayCommand(CanExecute = nameof(CanHideOthers))]
    private Task HideOthers(TileViewModel tile) => Do(() => _app.HideAllExceptAsync(tile.DevicePath), tile);

    [RelayCommand(CanExecute = nameof(CanSetPrimary))]
    private Task SetPrimary(TileViewModel tile) => Do(() => _app.SetPrimaryAsync(tile.DevicePath), tile);

    [RelayCommand(CanExecute = nameof(CanForget))]
    private Task Forget(TileViewModel tile) => _app.Coordinator.ForgetAsync(tile.DevicePath);

    [RelayCommand(CanExecute = nameof(CanChange))]
    private async Task SaveConfiguration()
    {
        var id = await _app.Coordinator.SaveConfigurationAsync();
        Update();
        if (Configurations.FirstOrDefault(c => c.Id == id) is { } created) created.IsEditing = true;
    }

    [RelayCommand(CanExecute = nameof(CanChange))]
    private Task ApplyConfiguration(ConfigurationViewModel item) => Do(() => _app.ApplyAsync(item.Configuration));

    [RelayCommand(CanExecute = nameof(CanChange))]
    private Task UpdateConfiguration(ConfigurationViewModel item) => _app.Coordinator.UpdateConfigurationAsync(item.Id);

    [RelayCommand]
    private static void Rename(ConfigurationViewModel item) => item.IsEditing = true;

    /// <summary>Called by the view when editing ends.</summary>
    public Task FinishRename(ConfigurationViewModel item, string? name)
    {
        item.IsEditing = false;
        name = name?.Trim();
        return string.IsNullOrEmpty(name) || name == item.Name ? Task.CompletedTask : _app.Coordinator.RenameConfigurationAsync(item.Id, name);
    }

    [RelayCommand]
    private async Task SetShortcut(ConfigurationViewModel item)
    {
        var result = Views.ShortcutWindow.Ask(_app.Hotkeys, $"Shortcut for \"{item.Name}\"", item.Configuration.Shortcut, canClear: true);
        if (result is null) return;
        await _app.Coordinator.SetShortcutAsync(item.Id, result.Length == 0 ? null : result);
    }

    [RelayCommand]
    private async Task DeleteConfiguration(ConfigurationViewModel item)
    {
        _deleted = (item.Configuration, Configurations.IndexOf(item));
        await _app.Coordinator.DeleteConfigurationAsync(item.Id);
        CloseNotice();
        Show(new AppError("deleted", ErrorSeverity.Info, $"\"{item.Name}\" was deleted", ""));
        CanRestoreDeleted = true;
    }

    [RelayCommand]
    private Task RestoreDeleted()
    {
        CloseNotice();
        return _deleted is { } deleted ? _app.Coordinator.RestoreConfigurationAsync(deleted.Configuration, deleted.Index) : Task.CompletedTask;
    }

    [RelayCommand]
    private void OpenSettings()
    {
        Settings.Reload();
        Page = Page.Settings;
    }

    [RelayCommand]
    private void OpenLog(string? operation)
    {
        Log.Open(operation, Page == Page.Displays ? Page.Displays : Page.Settings);
        Page = Page.Log;
    }

    [RelayCommand]
    private void ShowDetails()
    {
        var operation = Notice?.Operation;
        CloseNotice();
        OpenLog(operation);
    }

    [RelayCommand]
    private void GoBack()
    {
        if (Page == Page.Log)
        {
            Log.Close();
            Page = Log.Origin;
        }
        else
        {
            Page = Page.Displays;
        }
    }

    [RelayCommand]
    private Task Retry()
    {
        CloseNotice();
        return _retry is { } retry ? Do(retry) : Task.CompletedTask;
    }

    [RelayCommand]
    private void CloseNotice()
    {
        _hideNotice.Stop();
        Notice = null;
        NoticeCount = 0;
        CanRestoreDeleted = false;
    }

    private async Task Do(Func<Task> action, TileViewModel? tile = null)
    {
        // The result of a new action replaces the message about the last one.
        CloseNotice();
        if (tile is not null) tile.IsBusy = true;
        try
        {
            await action();
        }
        finally
        {
            if (tile is not null) tile.IsBusy = false;
        }
    }

    private void Show(AppError error)
    {
        // One bar with a counter, never a stack of bars.
        var repeated = Notice is { } current && current.Id == error.Id && current.Title == error.Title;
        if (!repeated && Notice is { Severity: ErrorSeverity.Error } && error.Severity != ErrorSeverity.Error) return;
        _hideNotice.Stop();
        NoticeCount = repeated ? NoticeCount + 1 : 1;
        Notice = error;
        CanRestoreDeleted = false;
        _retry = _app.RetryOf(error);
        CanRetry = _retry is not null;
        if (error.Severity != ErrorSeverity.Error) _hideNotice.Start();
    }

    private void OnChanged() => _dispatcher.BeginInvoke(Update);

    private void Update()
    {
        _view = _app.Coordinator.View;
        IsIdle = !_view.Busy;
        UpdateTiles();
        UpdateConfigurations();
        Status = CreateStatus();
        Audio = _view.Audio;
        NotifyCommands();
    }

    private string CreateStatus()
    {
        var hidden = _view.State.Displays.Count(d => d.Hidden);
        if (hidden == 0) return _view.Now.Displays.All(d => d.IsActive) ? "All displays are active" : "No display is being kept hidden";
        if (!_app.Settings.GuardEnabled) return "Hidden displays are not being guarded";
        return $"Keeping {hidden} display{(hidden == 1 ? "" : "s")} hidden";
    }

    private void UpdateTiles()
    {
        var known = _view.State.Displays.OrderBy(d => d.Canvas.X).ThenBy(d => d.Canvas.Y).ThenBy(d => d.DevicePath, StringComparer.Ordinal).ToList();
        if (!known.Select(d => d.DevicePath).SequenceEqual(Tiles.Select(t => t.DevicePath)))
        {
            var existing = Tiles.ToDictionary(t => t.DevicePath);
            Tiles.Clear();
            foreach (var display in known) Tiles.Add(existing.GetValueOrDefault(display.DevicePath) ?? new TileViewModel(display.DevicePath));
        }
        for (var i = 0; i < known.Count; i++) Tiles[i].Update(i + 1, known[i], _view.Now.Find(known[i].DevicePath));

        Selected = Tiles.FirstOrDefault(t => t.DevicePath == _selectedPath) ?? Tiles.FirstOrDefault(t => t.IsPrimary) ?? Tiles.FirstOrDefault();
        foreach (var tile in Tiles) tile.IsSelected = tile == Selected;
        ArrangeTiles();
    }

    private void ArrangeTiles()
    {
        const double margin = 16, gap = 4, maxHeight = 150;
        if (Tiles.Count == 0 || _area.Width < 1 || _area.Height < 1) return;

        var rects = TileViewModel.Layout(Tiles.Select(t => (t.DevicePath, t.Canvas, t.PixelSize)).ToList());
        double left = rects.Min(r => r.X), top = rects.Min(r => r.Y);
        double width = rects.Max(r => r.Right) - left, height = rects.Max(r => r.Bottom) - top;
        var scale = Math.Min((_area.Width - 2 * margin) / width, (_area.Height - 2 * margin) / height);
        scale = Math.Min(scale, maxHeight / rects.Max(r => r.Height));
        double offsetX = (_area.Width - width * scale) / 2, offsetY = (_area.Height - height * scale) / 2;
        for (var i = 0; i < Tiles.Count; i++)
        {
            var r = rects[i];
            Tiles[i].Bounds = new Rect(offsetX + (r.X - left) * scale, offsetY + (r.Y - top) * scale,
                Math.Max(8, r.Width * scale - gap), Math.Max(8, r.Height * scale - gap));
        }
    }

    private void UpdateConfigurations()
    {
        var items = _view.Configurations;
        if (!items.Select(c => c.Id).SequenceEqual(Configurations.Select(c => c.Id)))
        {
            var existing = Configurations.ToDictionary(c => c.Id);
            Configurations.Clear();
            foreach (var item in items) Configurations.Add(existing.GetValueOrDefault(item.Id) ?? new ConfigurationViewModel(item.Id));
        }
        for (var i = 0; i < items.Count; i++) Configurations[i].Update(items[i], _view.ActiveConfigurations.Contains(items[i].Id), _view.Audio);
        HasConfigurations = items.Count > 0;
    }

    private void NotifyCommands()
    {
        foreach (var command in new IRelayCommand[]
        {
            UndoCommand, ActivateAllCommand, HideCommand, ActivateCommand, HideOthersCommand, SetPrimaryCommand, ForgetCommand,
            SaveConfigurationCommand, ApplyConfigurationCommand, UpdateConfigurationCommand,
        }) command.NotifyCanExecuteChanged();
    }
}
