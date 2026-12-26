using System.Reflection;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DisplayUnplug.Core;
using DisplayUnplug.Services;

namespace DisplayUnplug.ViewModels;

internal sealed record AccentChoice(string Name, Brush Brush, bool IsSelected)
{
    /// <summary>Read by screen readers.</summary>
    public override string ToString() => Name;
}

/// <summary>Not a record: equal items would hide the buttons from screen readers after a refresh.</summary>
internal sealed class ThemeChoice(string name, bool isSelected)
{
    public string Name => name;

    /// <summary>The saved name stays "Windows", so that older settings still work.</summary>
    public string Label => name == AccentService.FollowWindows ? "System" : name;

    public bool IsSelected => isSelected;

    public override string ToString() => Label;
}

internal sealed partial class SettingsViewModel(AppServices app) : ObservableObject
{
    private bool _startWithWindows;

    public static string Version { get; } = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "";

    public string VersionText => $"DisplayUnplug {Version}";

    public bool StartWithWindows
    {
        get => _startWithWindows;
        set
        {
            try
            {
                if (!app.IsDemo) StartupService.Set(value);
                _startWithWindows = value;
            }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or System.IO.IOException)
            {
                app.Log.Write(Core.Diagnostics.LogLevel.Error, "autostart", "Changing autostart failed", new() { ["error"] = e.ToString() });
                app.Report(new AppError("autostart", ErrorSeverity.Error, "Start with Windows could not be changed", "Windows did not allow it."));
            }
            Notify();
        }
    }

    public string StartHint => _startWithWindows && !app.IsDemo && StartupService.IsBlocked
        ? "Turned off in Task Manager. Turn it on there, under Startup apps"
        : "Opens automatically after you sign in";

    public bool StartMinimized
    {
        get => app.Settings.StartMinimized;
        set => Change(s => s with { StartMinimized = value });
    }

    public bool GuardEnabled
    {
        get => app.Settings.GuardEnabled;
        set => Change(s => s with { GuardEnabled = value });
    }

    public string GuardHint => !GuardEnabled ? "Off: Windows can turn hidden displays back on at any time"
        : !StartWithWindows ? "After a restart, displays are guarded only once the app is running"
        : "Hides a display again if Windows turns it back on";

    public bool CloseToTray
    {
        get => app.Settings.CloseToTray;
        set => Change(s => s with { CloseToTray = value });
    }

    public string RescueShortcut => app.Settings.RescueShortcut.Replace("+", " + ");

    public string ThemeHint => app.Settings.Theme == AccentService.FollowWindows
        ? "Follows the app mode in Windows" : $"{app.Settings.Theme}, only in DisplayUnplug";

    public IReadOnlyList<ThemeChoice> Themes => AccentService.Themes.Select(t => new ThemeChoice(t, t == app.Settings.Theme)).ToList();

    public bool FollowsWindows => app.Settings.Accent == AccentService.FollowWindows;

    public string AccentHint => FollowsWindows ? "Follows Personalization > Colors in Windows" : $"{app.Settings.Accent}, only in DisplayUnplug";

    public Brush WindowsBrush => new SolidColorBrush(AccentService.WindowsAccent);

    public IReadOnlyList<AccentChoice> Accents => AccentService.Presets.Select(p => new AccentChoice(
        p.Name, new SolidColorBrush(AccentService.IsDark ? p.Dark : p.Light), p.Name == app.Settings.Accent)).ToList();

    public void Reload()
    {
        _startWithWindows = !app.IsDemo && StartupService.IsEnabled;
        Notify();
    }

    [RelayCommand]
    private void ChooseTheme(string name) => Change(s => s with { Theme = name });

    [RelayCommand]
    private void ChooseAccent(string name) => Change(s => s with { Accent = name });

    [RelayCommand]
    private void ChangeRescueShortcut()
    {
        var result = Views.ShortcutWindow.Ask(app.Hotkeys, "Rescue shortcut", app.Settings.RescueShortcut, canClear: false);
        if (!string.IsNullOrEmpty(result)) Change(s => s with { RescueShortcut = result });
    }

    private void Change(Func<Core.Storage.AppSettings, Core.Storage.AppSettings> change)
    {
        app.Change(change);
        Notify();
    }

    /// <summary>Hints depend on several settings, so refresh everything.</summary>
    private void Notify() => OnPropertyChanged(string.Empty);
}
