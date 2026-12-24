namespace DisplayUnplug.Core.Displays;

public enum Rotation { Landscape = 1, Portrait = 2, LandscapeFlipped = 3, PortraitFlipped = 4 }

public readonly record struct RefreshRate(uint Numerator, uint Denominator)
{
    public double Hz => Denominator == 0 ? 0 : (double)Numerator / Denominator;
}

/// <summary>What an active display shows. Width and height are as seen on the desktop, after rotation.</summary>
public sealed record DisplayMode(int X, int Y, int Width, int Height, RefreshRate Refresh, Rotation Rotation);

/// <param name="Supported">The display and the driver can use HDR.</param>
/// <param name="Enabled">HDR is turned on in Windows.</param>
public sealed record HdrState(bool Supported, bool Enabled);

/// <param name="DevicePath">Stable identity. Never show it or log it in full.</param>
/// <param name="Mode">Null for an inactive display: Windows reports no mode for it.</param>
/// <param name="Hdr">Null when Windows cannot report it.</param>
public sealed record DisplayInfo(
    string DevicePath,
    string Name,
    string Connector,
    DisplayMode? Mode,
    HdrState? Hdr)
{
    public bool IsActive => Mode is not null;

    /// <summary>The primary display is the one at (0,0).</summary>
    public bool IsPrimary => Mode is { X: 0, Y: 0 };
}

public sealed record DisplaySnapshot(IReadOnlyList<DisplayInfo> Displays);
