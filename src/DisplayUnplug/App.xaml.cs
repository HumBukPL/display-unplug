using System.IO;
using System.Windows;
using System.Windows.Threading;
using DisplayUnplug.Core;
using DisplayUnplug.Core.Audio;
using DisplayUnplug.Core.Diagnostics;
using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Guard;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;
using DisplayUnplug.Services;
using DisplayUnplug.ViewModels;
using DisplayUnplug.Views;

namespace DisplayUnplug;

public partial class App : Application
{
    private const string RescueName = "rescue";

    private static readonly TimeSpan ToastTime = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan QuestionTime = TimeSpan.FromSeconds(60);

    private SingleInstance? _instance;
    private AppServices? _app;
    private MessageWindow? _messages;
    private TrayService? _tray;
    private ToastService? _toasts;
    private ConfirmWindow? _confirm;
    private IAudioOutput? _audio;
    private AudioTracker? _tracker;
    private MainWindow? _window;
    private string _shortcuts = "";
    private bool _exiting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var demo = e.Args.Contains("--demo");
        var activateAll = e.Args.Contains("--activate-all");
        _instance = new SingleInstance(demo ? "DisplayUnplug.Demo" : "DisplayUnplug");
        if (!_instance.IsFirst)
        {
            _instance.Send(activateAll);
            Shutdown();
            return;
        }

        var app = _app = Create(demo);
        HandleCrashes(app.Log);
        app.Log.Write(LogLevel.Info, "app", "Started", SystemInfo.Read(SettingsViewModel.Version));
        app.Load(app.Store.LoadSettings());
        app.Accent.Apply(app.Settings.Theme, app.Settings.Accent);
        app.Guard.Enabled = app.Settings.GuardEnabled;
        if (!demo) StartupService.UpdatePath();

        Connect(app);
        if (!e.Args.Contains("--minimized") || !app.Settings.StartMinimized) OpenWindow();
        await app.Coordinator.StartAsync();

        // Before the guard, which would hide displays first.
        if (activateAll) await app.ActivateAllAsync();
        await app.Guard.StartAsync();
        await _tracker!.StartAsync();
        UpdateShortcuts(tellAboutConflicts: true);

        _instance.Listen(
            () => Dispatcher.BeginInvoke(OpenWindow),
            () => Dispatcher.BeginInvoke(() => app.ActivateAllAsync()),
            () => Dispatcher.BeginInvoke(() => ExitAsync()));
        app.Log.Write(LogLevel.Info, "displays", "Display list", DisplayLogData.From(app.Coordinator.View.Now));
#if DEBUG
        if (demo && e.Args.SkipWhile(a => a != "--screenshots").Skip(1).FirstOrDefault() is { } folder)
        {
            await Screenshots.TakeAsync(app, _window!, _tray!, folder);
            await ExitAsync();
        }
#endif
    }

    protected override void OnSessionEnding(SessionEndingCancelEventArgs e)
    {
        base.OnSessionEnding(e);
        if (_exiting || _app is null) return;

        // Windows ends the process right after this returns, so wait, but not for long.
        _exiting = true;
        Task.Run(_app.Coordinator.MarkCleanExitAsync).Wait(TimeSpan.FromSeconds(3));
        _app.Log.Write(LogLevel.Info, "app", "Ended with Windows");
        _app.Log.Dispose();
    }

    private AppServices Create(bool demo)
    {
        var clock = new SystemClock();
        var desktop = new WindowsDesktop();
        var folder = Path.Combine(Path.GetTempPath(), "DisplayUnplug.Demo");
        if (demo && Directory.Exists(folder)) Directory.Delete(folder, recursive: true);

        var log = new FileLog(demo ? Path.Combine(folder, "logs") : FileLog.DefaultFolder, "app");
        var store = new Store(demo ? folder : Store.DefaultFolder);
        IDisplayApi displays = demo ? Demo.CreateDisplays() : new CcdDisplayApi();
        var coordinator = new DisplayCoordinator(displays, store, clock, desktop, log);
        _audio = displays is SimulatedDisplayApi simulated ? new DemoAudio(simulated) : new WindowsAudio(log);
        _tracker = new AudioTracker(_audio, coordinator, clock);
        _messages = new MessageWindow();
        _toasts = new ToastService(desktop);
        return new AppServices
        {
            Coordinator = coordinator,
            Guard = new GuardService(coordinator, clock, desktop, log),
            Log = log,
            Store = store,
            Accent = new AccentService(this),
            Hotkeys = new HotkeyService(_messages),
            IsDemo = demo,
        };
    }

    private void Connect(AppServices app)
    {
        var (coordinator, guard) = (app.Coordinator, app.Guard);
        coordinator.Changed += () => Dispatcher.BeginInvoke(OnChanged);
        coordinator.Reported += error => Dispatcher.BeginInvoke(() => app.Report(error));
        app.Reported += OnReported;
        app.SettingsChanged += () =>
        {
            var turnedOn = app.Settings.GuardEnabled && !guard.Enabled;
            guard.Enabled = app.Settings.GuardEnabled;
            app.Accent.Apply(app.Settings.Theme, app.Settings.Accent);
            UpdateShortcuts(tellAboutConflicts: true);
            if (turnedOn) _ = guard.NotifyAsync(systemCause: true);
        };

        guard.HiddenAgain += paths => Dispatcher.BeginInvoke(() => _toasts!.Show(new Toast(
            $"{Names(paths)} {(paths.Count == 1 ? "was" : "were")} hidden again", "Windows turned it back on.", ToastTime,
            ("Keep it active", () => _ = KeepActiveAsync(paths)))));
        guard.AcceptedByUser += paths => Dispatcher.BeginInvoke(() => _toasts!.Show(new Toast(
            "Displays were turned on outside DisplayUnplug", $"{Names(paths)} will stay on.", ToastTime,
            ("Hide again", () => _ = app.Run(new DisplayAction.HideAgain(paths), $"{Names(paths)} hidden", "The displays could not be hidden")))));
        guard.ReturnedAfterAbsence += path => Dispatcher.BeginInvoke(() => _toasts!.Show(new Toast(
            $"{app.NameOf(path)} is back", "Switch to it?", QuestionTime,
            ("Switch", () => _ = app.Run(new DisplayAction.SwitchBack(), $"Switched back to {app.NameOf(path)}", $"Could not switch to {app.NameOf(path)}")),
            ("Stay here", () => _ = app.Run(new DisplayAction.StayHere(), "Staying on the current displays", "")))));

        _messages!.HotkeyPressed += OnHotkey;
        _tray = new TrayService(app, OpenWindow, () => _ = ExitAsync());
        _toasts!.HeldBackChanged += held => _tray.HasBadge = held;

        // The demo must not react to real displays.
        if (app.IsDemo) return;
        _messages.DisplaysChanged += cause => _ = guard.NotifyAsync(cause);
        _messages.PausedChanged += paused => _ = guard.PauseAsync(paused);
    }

    private string Names(IEnumerable<string> paths) => string.Join(", ", paths.Select(_app!.NameOf));

    private async Task KeepActiveAsync(IReadOnlyList<string> paths)
    {
        foreach (var path in paths) await _app!.ActivateAsync(path);
    }

    private void OnChanged()
    {
        var until = _app!.Coordinator.View.ConfirmUntil;
        if (until is not null && _confirm is null && !_exiting)
        {
            _confirm = new ConfirmWindow(_app.Coordinator, until.Value);
            _confirm.Closed += (_, _) => _confirm = null;
            Placement.Prepare(_confirm);
            _confirm.Show();
        }
        else if (until is null)
        {
            _confirm?.Finish();
        }
        UpdateShortcuts(tellAboutConflicts: false);
    }

    /// <summary>The open window shows problems itself. Otherwise a notification does.</summary>
    private void OnReported(AppError error)
    {
        if (_window is { IsVisible: true, WindowState: not WindowState.Minimized }) return;
        var actions = new List<(string, Action)>();
        if (error.Id == "rollback-failed") actions.Add(("Activate all", () => _ = _app!.ActivateAllAsync()));
        if (error.Operation is { } operation) actions.Add(("Details", () => OpenLog(operation)));
        _toasts!.Show(new Toast(error.Title, error.Text, ToastTime, [.. actions]));
    }

    private void UpdateShortcuts(bool tellAboutConflicts)
    {
        var configurations = _app!.Coordinator.View.Configurations;
        var wanted = configurations.Select(c => (Name: c.Id.ToString(), Text: c.Shortcut)).Prepend((Name: RescueName, Text: (string?)_app.Settings.RescueShortcut)).ToList();
        var key = string.Join('|', wanted);
        if (key == _shortcuts || _app.IsDemo) return;
        _shortcuts = key;

        var taken = _app.Hotkeys.Set(wanted);
        if (!tellAboutConflicts && !taken.Contains(RescueName)) return;
        foreach (var name in taken)
        {
            var text = wanted.First(w => w.Name == name).Text;
            _app.Log.Write(LogLevel.Warning, ActivityLog.Result, $"Shortcut {text} is used by another program");
            _app.Report(new AppError("shortcut-taken", ErrorSeverity.Warning, "Shortcut not available", $"{text} is used by another program."));
        }
    }

    private void OnHotkey(int id)
    {
        var name = _app!.Hotkeys.NameOf(id);
        if (name == RescueName) _ = _app.ActivateAllAsync();
        else if (_app.Coordinator.View.Configurations.FirstOrDefault(c => c.Id.ToString() == name) is { } configuration) _ = _app.ApplyAsync(configuration);
    }

    private void OpenWindow()
    {
        if (_exiting) return;
        if (_window is null)
        {
            _window = new MainWindow(new MainViewModel(_app!));
            _window.Closing += (_, e) => OnWindowClosing();
            _window.Closed += (_, _) =>
            {
                _window = null;
                Dispatcher.BeginInvoke(ReleaseMemory, DispatcherPriority.ApplicationIdle);
            };
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    /// <summary>The app may now sit in the tray for days, so return what the window used.</summary>
    private void ReleaseMemory()
    {
        if (_window is not null || _exiting) return;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    private void OpenLog(string operation)
    {
        OpenWindow();
        ((MainViewModel)_window!.DataContext).OpenLogCommand.Execute(operation);
    }

    /// <summary>The window is really closed, not hidden, to give its memory back.</summary>
    private void OnWindowClosing()
    {
        if (_exiting) return;
        if (!_app!.Settings.CloseToTray)
        {
            _ = ExitAsync();
        }
        else if (!_app.Settings.CloseHintShown)
        {
            _app.Change(s => s with { CloseHintShown = true });
            _toasts!.Show(new Toast("DisplayUnplug is still running", "Find it in the system tray. You can change this in Settings.", ToastTime));
        }
    }

    private async Task ExitAsync()
    {
        if (_exiting) return;
        _exiting = true;
        _app!.Hotkeys.Dispose();
        _tracker?.Dispose();
        (_audio as IDisposable)?.Dispose();
        _messages?.Dispose();

        // Going back from an unconfirmed layout must not wake the guard during the exit.
        await _app.Guard.PauseAsync(true);
        await _app.Coordinator.MarkCleanExitAsync();
        _confirm?.Finish();
        _app.Accent.Dispose();
        _tray?.Dispose();
        _app.Log.Write(LogLevel.Info, "app", "Ended");
        _app.Log.Dispose();
        _instance?.Dispose();
        Shutdown();
    }

    private void HandleCrashes(FileLog log)
    {
        void Write(Exception e) => log.Write(LogLevel.Error, ActivityLog.Result, "DisplayUnplug ran into an unexpected problem", new() { ["error"] = e.ToString() });
        DispatcherUnhandledException += (_, e) => Write(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception x) Write(x); };
        TaskScheduler.UnobservedTaskException += (_, e) => Write(e.Exception);
    }
}
