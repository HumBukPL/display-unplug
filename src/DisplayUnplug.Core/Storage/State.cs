using System.Text.Json.Serialization;
using DisplayUnplug.Core.Displays;

namespace DisplayUnplug.Core.Storage;

/// <summary>What Windows may forget about a hidden display. It keeps color profiles for each display itself.</summary>
public sealed record SavedSettings(DisplayMode Mode, bool? Hdr);

/// <param name="Hidden">The rule the guard enforces.</param>
/// <param name="ActivatePending">Turn on when it connects.</param>
/// <param name="LostAt">When it vanished while active.</param>
/// <param name="Canvas">Place in the full arrangement, kept while hidden.</param>
public sealed record KnownDisplay(
    string DevicePath,
    EdidIdentity? Edid,
    string Name,
    string Connector,
    PointI Canvas,
    bool Hidden = false,
    bool ActivatePending = false,
    DateTimeOffset? LostAt = null,
    SavedSettings? LastSettings = null,
    bool DolbyVision = false)
{
    [JsonIgnore]
    public (int Width, int Height) Size => LastSettings is { Mode: var m } ? (m.Width, m.Height) : (1920, 1080);
}

/// <summary>Everything the app remembers about displays. Never contains anything the user did not see.</summary>
/// <param name="LastApplied">Positions after the last change. Used to notice moves made in Windows Settings.</param>
public sealed record DisplayState(
    IReadOnlyList<KnownDisplay> Displays,
    string? PreferredPrimary = null,
    IReadOnlyDictionary<string, PointI>? LastApplied = null,
    bool CleanExit = true,
    int SchemaVersion = 1)
{
    public static DisplayState Empty { get; } = new([]);

    public KnownDisplay? Find(string devicePath) => Displays.FirstOrDefault(d => d.DevicePath == devicePath);

    /// <summary>The same displays with the same rules and settings.</summary>
    public bool SameAs(DisplayState other) => PreferredPrimary == other.PreferredPrimary && Displays.SequenceEqual(other.Displays);

    public DisplayState Change(Func<KnownDisplay, KnownDisplay> change) => this with { Displays = Displays.Select(change).ToList() };

    public DisplayState Change(string devicePath, Func<KnownDisplay, KnownDisplay> change) =>
        Change(d => d.DevicePath == devicePath ? change(d) : d);
}

public sealed record ConfigurationDisplay(string DevicePath, string Name, bool Active, PointI Canvas, SavedSettings? Settings);

/// <param name="Audio">Name of the sound output last used with it. Only shown: Windows chooses the output.</param>
public sealed record Configuration(
    Guid Id, string Name, string Primary, IReadOnlyList<ConfigurationDisplay> Displays, string? Shortcut = null, string? Audio = null);

public sealed record ConfigurationList(IReadOnlyList<Configuration> Items, int SchemaVersion = 1)
{
    public static ConfigurationList Empty { get; } = new([]);
}

/// <summary>Written before a risky change and deleted when it is confirmed.</summary>
public sealed record PendingRollback(DisplayState State, IReadOnlyList<ConfigurationDisplay> Layout, string Primary, int SchemaVersion = 1);

public sealed record AppSettings(
    bool StartMinimized = true,
    bool GuardEnabled = true,
    bool CloseToTray = true,
    bool CloseHintShown = false,
    string RescueShortcut = "Ctrl+Alt+Shift+F12",
    string Accent = "Windows",
    string Theme = "Windows",
    int SchemaVersion = 2);

[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(DisplayState))]
[JsonSerializable(typeof(ConfigurationList))]
[JsonSerializable(typeof(PendingRollback))]
[JsonSerializable(typeof(AppSettings))]
internal sealed partial class StorageJson : JsonSerializerContext;
