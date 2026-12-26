using Windows.Win32;
using Windows.Win32.Devices.Display;

namespace DisplayUnplug.Core.Displays;

internal readonly record struct TargetId(int AdapterHigh, uint AdapterLow, uint Id);

internal sealed record TargetDetails(string DevicePath, string Name, HdrState? Hdr, EdidIdentity? Edid = null, bool DolbyVision = false);

/// <summary>Turns raw QueryDisplayConfig output into a snapshot. No system calls.</summary>
internal static class SnapshotBuilder
{
    // Value of a 16-bit mode index when the path has no mode.
    internal const ushort InvalidModeIndex = 0xFFFF;

    public static DisplaySnapshot Build(
        ReadOnlySpan<DISPLAYCONFIG_PATH_INFO> paths,
        ReadOnlySpan<DISPLAYCONFIG_MODE_INFO> modes,
        Func<DISPLAYCONFIG_PATH_TARGET_INFO, TargetDetails> getDetails)
    {
        // A target appears once per possible source. An active path always wins.
        var chosen = new Dictionary<TargetId, DISPLAYCONFIG_PATH_INFO>();
        foreach (var path in paths)
        {
            if (!path.targetInfo.targetAvailable) continue;

            var key = KeyOf(path.targetInfo);
            if (!chosen.TryGetValue(key, out var current) || (!IsActive(current) && IsActive(path)))
                chosen[key] = path;
        }

        var displays = new List<DisplayInfo>(chosen.Count);
        foreach (var path in chosen.Values)
        {
            var details = getDetails(path.targetInfo);

            // While a display connects, Windows may list it for a moment without its identity.
            if (details.DevicePath.Length == 0) continue;
            displays.Add(new DisplayInfo(
                details.DevicePath,
                details.Name,
                ConnectorName(path.targetInfo.outputTechnology),
                IsActive(path) ? ReadMode(path, modes) : null,
                details.Hdr,
                details.Edid,
                details.DolbyVision));
        }

        // Active displays from left to right, then inactive ones.
        return new DisplaySnapshot(displays
            .OrderBy(d => d.Mode is null)
            .ThenBy(d => d.Mode?.X)
            .ThenBy(d => d.Mode?.Y)
            .ThenBy(d => d.DevicePath, StringComparer.OrdinalIgnoreCase)
            .ToList());
    }

    public static TargetId KeyOf(DISPLAYCONFIG_PATH_TARGET_INFO target) =>
        new(target.adapterId.HighPart, target.adapterId.LowPart, target.id);

    internal static bool IsActive(DISPLAYCONFIG_PATH_INFO path) => (path.flags & PInvoke.DISPLAYCONFIG_PATH_ACTIVE) != 0;

    private static DisplayMode ReadMode(DISPLAYCONFIG_PATH_INFO path, ReadOnlySpan<DISPLAYCONFIG_MODE_INFO> modes)
    {
        var index = path.sourceInfo.sourceModeInfoIdx;
        if (index == InvalidModeIndex || index >= modes.Length ||
            modes[index].infoType != DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
        {
            throw new InvalidDataException($"Active path without a source mode (index {index} of {modes.Length}).");
        }

        var source = modes[index].Anonymous.sourceMode;
        var refresh = path.targetInfo.refreshRate;
        var rotation = (Rotation)path.targetInfo.rotation;

        // Windows stores the size before rotation, but the desktop uses the rotated one.
        var (width, height) = rotation is Rotation.Portrait or Rotation.PortraitFlipped
            ? (source.height, source.width)
            : (source.width, source.height);
        return new DisplayMode(
            source.position.x,
            source.position.y,
            (int)width,
            (int)height,
            new RefreshRate(refresh.Numerator, refresh.Denominator),
            rotation,
            (int)path.targetInfo.scaling,
            (int)source.pixelFormat,
            (int)path.targetInfo.scanLineOrdering,
            ReadSignal(path, modes),
            ReadImage(path, modes));
    }

    private static SignalInfo? ReadSignal(DISPLAYCONFIG_PATH_INFO path, ReadOnlySpan<DISPLAYCONFIG_MODE_INFO> modes)
    {
        var index = path.targetInfo.targetModeInfoIdx;
        if (index >= modes.Length || modes[index].infoType != DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_TARGET)
            return null;

        var s = modes[index].Anonymous.targetMode.targetVideoSignalInfo;
        return new SignalInfo(
            s.pixelRate,
            new RefreshRate(s.hSyncFreq.Numerator, s.hSyncFreq.Denominator),
            new RefreshRate(s.vSyncFreq.Numerator, s.vSyncFreq.Denominator),
            s.activeSize.cx, s.activeSize.cy, s.totalSize.cx, s.totalSize.cy,
            s.Anonymous.videoStandard, (int)s.scanLineOrdering);
    }

    private static DesktopImage? ReadImage(DISPLAYCONFIG_PATH_INFO path, ReadOnlySpan<DISPLAYCONFIG_MODE_INFO> modes)
    {
        var index = path.targetInfo.desktopModeInfoIdx;
        if (index >= modes.Length || modes[index].infoType != DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_DESKTOP_IMAGE)
            return null;

        var i = modes[index].Anonymous.desktopImageInfo;
        return new DesktopImage(i.PathSourceSize.x, i.PathSourceSize.y,
            new RectI(i.DesktopImageRegion.left, i.DesktopImageRegion.top, i.DesktopImageRegion.right, i.DesktopImageRegion.bottom),
            new RectI(i.DesktopImageClip.left, i.DesktopImageClip.top, i.DesktopImageClip.right, i.DesktopImageClip.bottom));
    }

    private static string ConnectorName(DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY technology) => technology switch
    {
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HDMI => "HDMI",
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EXTERNAL => "DisplayPort",
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_USB_TUNNEL => "USB-C",
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DVI => "DVI",
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HD15 => "VGA",
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_MIRACAST => "Wireless",
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_WIRED or
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_VIRTUAL => "Virtual",
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INTERNAL or
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_DISPLAYPORT_EMBEDDED or
        DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_LVDS => "Built-in",
        _ => "Other",
    };
}
