using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.ViewModels;

internal sealed partial class TileViewModel(string devicePath) : ObservableObject
{
    public string DevicePath { get; } = devicePath;
    public PointI Canvas { get; private set; }
    public (int Width, int Height) PixelSize { get; private set; }

    [ObservableProperty] public partial int Number { get; set; }
    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial bool IsActive { get; set; }
    [ObservableProperty] public partial bool IsPrimary { get; set; }
    [ObservableProperty] public partial bool IsConnected { get; set; }
    [ObservableProperty] public partial bool IsWaiting { get; set; }
    [ObservableProperty] public partial bool IsSelected { get; set; }
    [ObservableProperty] public partial bool IsBusy { get; set; }
    [ObservableProperty] public partial bool DolbyVision { get; set; }

    /// <summary>Second line of the tile: the resolution or why there is none.</summary>
    [ObservableProperty] public partial string Caption { get; set; } = "";
    [ObservableProperty] public partial string Details { get; set; } = "";
    [ObservableProperty] public partial string AccessibleName { get; set; } = "";
    [ObservableProperty] public partial Rect Bounds { get; set; }

    /// <summary>Only room for the number and the name.</summary>
    public bool IsCompact => Bounds.Height < 80;

    /// <summary>Room for one more line.</summary>
    public bool ShowsDolbyVision => DolbyVision && Bounds.Height >= 100;

    partial void OnBoundsChanged(Rect value)
    {
        OnPropertyChanged(nameof(IsCompact));
        OnPropertyChanged(nameof(ShowsDolbyVision));
    }

    partial void OnDolbyVisionChanged(bool value) => OnPropertyChanged(nameof(ShowsDolbyVision));

    public string Title => $"{Number}. {Name}";

    public void Update(int number, KnownDisplay known, DisplayInfo? now)
    {
        var mode = now?.Mode ?? known.LastSettings?.Mode;
        Canvas = known.Canvas;
        PixelSize = mode is null ? known.Size : (mode.Width, mode.Height);
        Number = number;
        Name = known.Name;
        IsConnected = now is not null;
        IsActive = now is { IsActive: true };
        IsPrimary = now is { IsPrimary: true };
        IsWaiting = known.ActivatePending && !IsConnected;
        DolbyVision = now?.DolbyVision ?? known.DolbyVision;

        var state = IsPrimary ? "primary" : IsActive ? "active" : !IsConnected ? "not connected" : known.Hidden ? "hidden" : "turned off";
        Caption = IsActive ? $"{mode!.Width} x {mode.Height}" : char.ToUpper(state[0]) + state[1..];
        AccessibleName = $"Display {number}, {Name}, {state}";

        var settings = mode is null ? null : $"{mode.Width} x {mode.Height}, {mode.Refresh.Hz:0} Hz";
        var hdr = IsActive ? now!.Hdr is { Supported: true } h ? h.Enabled ? "HDR on" : "HDR off" : null
            : known.LastSettings?.Hdr is { } saved ? saved ? "HDR on" : "HDR off" : null;
        var dolby = DolbyVision ? "supports Dolby Vision" : null;
        var parts = IsActive
            ? new[] { known.Connector, $"{mode!.Width} x {mode.Height}", $"{mode.Refresh.Hz:0} Hz", hdr, dolby }
            : [known.Connector, IsWaiting ? "Will turn on when connected" : Caption,
                settings is null ? null : $"returns at {settings}{(hdr is null ? "" : $", {hdr}")}", dolby];
        Details = string.Join("  ·  ", parts.Where(p => !string.IsNullOrEmpty(p)));
        OnPropertyChanged(nameof(Title));
    }

    /// <summary>Positions without overlaps, also when a resolution changed since the canvas was saved.</summary>
    public static List<LayoutRect> Layout(List<(string Path, PointI Canvas, (int Width, int Height) Size)> displays)
    {
        var rects = displays.Select(d => new LayoutRect(d.Path, d.Canvas.X, d.Canvas.Y, d.Size.Width, d.Size.Height)).ToList();
        if (rects.Count == 0) return rects;
        var positions = LayoutPlanner.Arrange(rects, rects[0].Id);
        return rects.Select(r => r with { X = positions[r.Id].X, Y = positions[r.Id].Y }).ToList();
    }
}

internal sealed record PreviewCell(Rect Bounds, bool IsActive);

internal sealed partial class ConfigurationViewModel(Guid id) : ObservableObject
{
    private const double PreviewWidth = 96, PreviewHeight = 22;

    public Guid Id { get; } = id;
    public Configuration Configuration { get; private set; } = null!;

    [ObservableProperty] public partial string Name { get; set; } = "";
    [ObservableProperty] public partial string Note { get; set; } = "";
    [ObservableProperty] public partial bool IsActive { get; set; }

    /// <summary>Now for the active configuration, otherwise the one last used with it.</summary>
    [ObservableProperty] public partial string? Audio { get; set; }
    [ObservableProperty] public partial bool IsEditing { get; set; }
    [ObservableProperty] public partial IReadOnlyList<PreviewCell> Cells { get; set; } = [];

    /// <param name="audio">The current sound output.</param>
    public void Update(Configuration configuration, bool isActive, string? audio)
    {
        Configuration = configuration;
        Name = configuration.Name;
        IsActive = isActive;
        Audio = isActive ? audio ?? "No sound output" : configuration.Audio;
        var count = configuration.Displays.Count(d => d.Active);
        var displays = $"{count} display{(count == 1 ? "" : "s")}";
        Note = string.Join("  ·  ", new[] { isActive ? "Active" : displays, configuration.Shortcut }.Where(p => p is not null));
        Cells = CreateCells(configuration);
    }

    private static List<PreviewCell> CreateCells(Configuration configuration)
    {
        var rects = TileViewModel.Layout(configuration.Displays.Select(d => (d.DevicePath, d.Canvas,
            d.Settings is { Mode: var m } ? (m.Width, m.Height) : (1920, 1080))).ToList());
        if (rects.Count == 0) return [];
        double left = rects.Min(r => r.X), top = rects.Min(r => r.Y);
        var scale = Math.Min(PreviewWidth / (rects.Max(r => r.Right) - left), PreviewHeight / (rects.Max(r => r.Bottom) - top));
        return rects.Select((r, i) => new PreviewCell(
            new Rect((r.X - left) * scale, (r.Y - top) * scale, Math.Max(3, r.Width * scale - 1), Math.Max(3, r.Height * scale - 1)),
            configuration.Displays[i].Active)).ToList();
    }
}
