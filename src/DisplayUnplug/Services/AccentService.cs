using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace DisplayUnplug.Services;

public sealed record Accent(string Name, Color Dark, Color Light);

/// <summary>The only place that changes the theme and the accent color. By default both follow Windows.</summary>
internal sealed class AccentService : IDisposable
{
    public const string FollowWindows = "Windows";

    public static IReadOnlyList<string> Themes { get; } = [FollowWindows, "Light", "Dark"];

    /// <summary>Each shade has a contrast of at least 4.5:1 with the text on it.</summary>
    public static IReadOnlyList<Accent> Presets { get; } =
    [
        Create("Teal", "#4fd6c8", "#00706a"), Create("Green", "#84d684", "#0f7010"), Create("Gold", "#f5c451", "#855800"),
        Create("Orange", "#ffa06b", "#ad420b"), Create("Red", "#ff99a0", "#bf2a3a"), Create("Pink", "#f59ad0", "#a82d84"),
        Create("Purple", "#c3a6ff", "#6b45c9"),
    ];

    private static readonly (string Key, double Opacity)[] Brushes =
    [
        ("AccentFillColorDefaultBrush", 1), ("AccentFillColorSecondaryBrush", 0.9), ("AccentFillColorTertiaryBrush", 0.8),
        ("AccentTextFillColorPrimaryBrush", 1), ("AccentTextFillColorSecondaryBrush", 1), ("AccentTextFillColorTertiaryBrush", 0.9),
        ("AccentButtonBackground", 1), ("AccentButtonBackgroundPointerOver", 0.9), ("AccentButtonBackgroundPressed", 0.8),
        ("ProgressBarForeground", 1),
    ];

    private readonly Application _app;
    private string _name = FollowWindows;

    public AccentService(Application app)
    {
        _app = app;
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
    }

    public static bool IsDark => Application.Current.ThemeMode == ThemeMode.Dark
        || Application.Current.ThemeMode != ThemeMode.Light
        && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is 0;

    /// <summary>The accent Windows uses, in the shade that fits the theme.</summary>
    public static Color WindowsAccent => IsDark ? SystemColors.AccentColorLight2 : SystemColors.AccentColorDark1;

    public void Apply(string theme, string accent)
    {
        var mode = theme switch { "Light" => ThemeMode.Light, "Dark" => ThemeMode.Dark, _ => ThemeMode.System };
        if (_app.ThemeMode != mode) _app.ThemeMode = mode;
        Apply(accent);
    }

    private void Apply(string name)
    {
        _name = name;
        foreach (var (key, _) in Brushes) _app.Resources.Remove(key);

        // High contrast themes bring their own colors.
        if (SystemParameters.HighContrast || Presets.FirstOrDefault(p => p.Name == name) is not { } accent)
        {
            SetTint(SystemParameters.HighContrast ? Colors.Transparent : WindowsAccent);
            return;
        }

        Set(IsDark ? accent.Dark : accent.Light);
    }

    internal void Set(Color color)
    {
        foreach (var (key, opacity) in Brushes)
        {
            var brush = new SolidColorBrush(color) { Opacity = opacity };
            brush.Freeze();
            _app.Resources[key] = brush;
        }
        SetTint(color);
    }

    public void Dispose() => SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;

    /// <summary>Fill of tiles: the accent mixed into the card, stronger for the selected one.</summary>
    private void SetTint(Color color)
    {
        foreach (var (key, opacity) in new[] { ("TileActiveBrush", 0.18), ("TileActiveSelectedBrush", 0.42), ("TileInactiveSelectedBrush", 0.1) })
        {
            var brush = new SolidColorBrush(color) { Opacity = opacity };
            brush.Freeze();
            _app.Resources[key] = brush;
        }
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // The theme refreshes its own colors in the same message, so ours come right after.
        if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.Color or UserPreferenceCategory.VisualStyle)
            _app.Dispatcher.BeginInvoke(() => Apply(_name));
    }

    private static Accent Create(string name, string dark, string light) =>
        new(name, (Color)ColorConverter.ConvertFromString(dark), (Color)ColorConverter.ConvertFromString(light));
}
