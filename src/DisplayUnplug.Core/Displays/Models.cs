using System.Text.Json.Serialization;

namespace DisplayUnplug.Core.Displays;

public enum Rotation { Landscape = 1, Portrait = 2, LandscapeFlipped = 3, PortraitFlipped = 4 }

public readonly record struct PointI(int X, int Y);

public readonly record struct RefreshRate(uint Numerator, uint Denominator)
{
    [JsonIgnore]
    public double Hz => Denominator == 0 ? 0 : (double)Numerator / Denominator;
}

/// <summary>Signal sent to the display, kept exactly as Windows reported it.</summary>
public sealed record SignalInfo(
    ulong PixelRate, RefreshRate HSync, RefreshRate VSync,
    uint ActiveWidth, uint ActiveHeight, uint TotalWidth, uint TotalHeight,
    uint VideoStandard, int ScanLine);

/// <summary>How the desktop image maps to the signal, before rotation.</summary>
public sealed record DesktopImage(int Width, int Height, RectI Region, RectI Clip);

public readonly record struct RectI(int Left, int Top, int Right, int Bottom);

/// <summary>What an active display shows. Width and height are as seen on the desktop, after rotation.</summary>
/// <param name="Signal">Null when unknown. Such a mode can be shown but not applied exactly.</param>
public sealed record DisplayMode(
    int X, int Y, int Width, int Height, RefreshRate Refresh, Rotation Rotation,
    int Scaling = 1, int PixelFormat = 4, int ScanLine = 1,
    SignalInfo? Signal = null, DesktopImage? Image = null)
{
    [JsonIgnore]
    public bool IsPortrait => Rotation is Rotation.Portrait or Rotation.PortraitFlipped;
}

/// <param name="Supported">The display and the driver can use HDR.</param>
/// <param name="Enabled">HDR is turned on in Windows.</param>
public sealed record HdrState(bool Supported, bool Enabled);

/// <summary>Model and serial number from EDID. Used only to recognize a display on another port.</summary>
public sealed record EdidIdentity(string Model, string? Serial);

/// <param name="DevicePath">Stable identity. Never show it or log it in full.</param>
/// <param name="Mode">Null for an inactive display: Windows reports no mode for it.</param>
/// <param name="Hdr">Null when Windows cannot report it.</param>
/// <param name="DolbyVision">The display says that it supports Dolby Vision. Windows does not tell whether it is in use.</param>
public sealed record DisplayInfo(
    string DevicePath,
    string Name,
    string Connector,
    DisplayMode? Mode,
    HdrState? Hdr,
    EdidIdentity? Edid = null,
    bool DolbyVision = false)
{
    public bool IsActive => Mode is not null;

    /// <summary>The primary display is the one at (0,0).</summary>
    public bool IsPrimary => Mode is { X: 0, Y: 0 };
}

public sealed record DisplaySnapshot(IReadOnlyList<DisplayInfo> Displays)
{
    public IEnumerable<DisplayInfo> Active => Displays.Where(d => d.IsActive);

    public DisplayInfo? Primary => Displays.FirstOrDefault(d => d.IsPrimary);

    public DisplayInfo? Find(string devicePath) => Displays.FirstOrDefault(d => d.DevicePath == devicePath);

    public bool IsConnected(string devicePath) => Find(devicePath) is not null;

    public bool IsActive(string devicePath) => Find(devicePath) is { IsActive: true };
}
