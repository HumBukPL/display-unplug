using DisplayUnplug.Core;
using DisplayUnplug.Core.Diagnostics;
using DisplayUnplug.Core.Guard;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;
using DisplayUnplug.Services;

namespace DisplayUnplug.ViewModels;

/// <summary>What views need from the running app. Lives as long as the process.</summary>
internal sealed class AppServices
{
    public required DisplayCoordinator Coordinator { get; init; }
    public required GuardService Guard { get; init; }
    public required FileLog Log { get; init; }
    public required Store Store { get; init; }
    public required AccentService Accent { get; init; }
    public required HotkeyService Hotkeys { get; init; }

    /// <summary>In-memory displays: never touch the registry or real displays.</summary>
    public required bool IsDemo { get; init; }

    private (string Name, Func<Task> Run)? _last;

    public AppSettings Settings { get; private set; } = new();

    /// <summary>Raised on the UI thread for problems from any part of the app.</summary>
    public event Action<AppError>? Reported;

    public event Action? SettingsChanged;

    public string NameOf(string devicePath) => Coordinator.View.State.Find(devicePath)?.Name ?? "Display";

    public Task HideAsync(string path) => Run(new DisplayAction.Hide(path), $"{NameOf(path)} hidden", $"{NameOf(path)} could not be hidden");

    public Task ActivateAsync(string path) => Run(new DisplayAction.Activate(path), $"{NameOf(path)} activated", $"{NameOf(path)} could not be activated");

    public Task HideAllExceptAsync(string path) => Run(new DisplayAction.HideAllExcept(path),
        $"All displays except {NameOf(path)} hidden", $"Could not switch to {NameOf(path)} only");

    public Task SetPrimaryAsync(string path) => Run(new DisplayAction.SetPrimary(path), $"{NameOf(path)} set as primary", $"{NameOf(path)} could not be set as primary");

    public Task ActivateAllAsync() => Run(new DisplayAction.ActivateAll(), "All displays activated", "Not all displays could be turned on");

    public Task ApplyAsync(Configuration c) => Run(new DisplayAction.Apply(c), $"Configuration \"{c.Name}\" applied", $"\"{c.Name}\" could not be applied");

    /// <summary>Remembered for "Try again", also when it came from the tray or a shortcut.</summary>
    public Task Run(DisplayAction action, string done, string failure)
    {
        _last = (action.GetType().Name, () => Run(action, done, failure));
        return Coordinator.RunAsync(action, done, failure);
    }

    public Task UndoAsync()
    {
        _last = ("Undo", UndoAsync);
        return Coordinator.UndoAsync();
    }

    /// <summary>The action that caused the problem. Null when it cannot be repeated, e.g. because the guard did it.</summary>
    public Func<Task>? RetryOf(AppError error) =>
        error.CanRetry && _last is { } last && error.Operation?.StartsWith(last.Name + "-", StringComparison.Ordinal) == true ? last.Run : null;

    public void Load(AppSettings settings) => Settings = settings;

    public void Change(Func<AppSettings, AppSettings> change)
    {
        Settings = change(Settings);
        try
        {
            Store.Save(Settings);
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException)
        {
            Log.Write(LogLevel.Error, "storage", "Saving settings failed", new() { ["error"] = e.ToString() });
            Report(new AppError("save-failed", ErrorSeverity.Error, "Settings could not be saved", "Check that the disk is not full."));
        }
        SettingsChanged?.Invoke();
    }

    public void Report(AppError error) => Reported?.Invoke(error);
}
