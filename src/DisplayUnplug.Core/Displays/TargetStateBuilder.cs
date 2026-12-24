using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;

namespace DisplayUnplug.Core.Displays;

/// <summary>Builds SetDisplayConfig input from the current paths and the wanted displays. No system calls.</summary>
internal static class TargetStateBuilder
{
    private const uint SupportsVirtualMode = 0x8;
    private const uint InvalidModes = 0xFFFF_FFFF;

    /// <param name="available">Everything returned by QueryDisplayConfig for all paths.</param>
    /// <param name="items">Displays to turn on. All other displays are turned off by leaving them out.</param>
    /// <returns>Null when the graphics card has no free source for a display.</returns>
    public static (DISPLAYCONFIG_PATH_INFO[] Paths, DISPLAYCONFIG_MODE_INFO[] Modes)? Build(
        ReadOnlySpan<DISPLAYCONFIG_PATH_INFO> available,
        IReadOnlyList<(TargetId Target, DisplayMode? Mode)> items,
        bool topologyOnly)
    {
        if (ChoosePaths(available, items.Select(i => i.Target).ToList()) is not { } chosen) return null;
        var modes = new List<DISPLAYCONFIG_MODE_INFO>();
        for (var i = 0; i < chosen.Length; i++)
        {
            ref var path = ref chosen[i];
            path.flags = PInvoke.DISPLAYCONFIG_PATH_ACTIVE | SupportsVirtualMode;
            path.sourceInfo.modeInfoIdx = InvalidModes;
            path.targetInfo.modeInfoIdx = InvalidModes;
            if (topologyOnly)
            {
                // A separate clone group for each display means "extend".
                path.sourceInfo.cloneGroupId = (ushort)i;
            }
            else
            {
                AddModes(ref path, items[i].Mode ?? throw new ArgumentException("Exact modes need a mode for every display."), modes);
            }
        }
        return (chosen, modes.ToArray());
    }

    /// <summary>Picks one path per target so that every display on an adapter has its own source.</summary>
    private static DISPLAYCONFIG_PATH_INFO[]? ChoosePaths(ReadOnlySpan<DISPLAYCONFIG_PATH_INFO> available, List<TargetId> targets)
    {
        var chosen = new DISPLAYCONFIG_PATH_INFO?[targets.Count];
        var usedSources = new HashSet<(int, uint, uint)>();

        // Displays that stay on keep their source: that causes the least flicker.
        foreach (var activeOnly in new[] { true, false })
        {
            foreach (var path in available)
            {
                var index = targets.IndexOf(SnapshotBuilder.KeyOf(path.targetInfo));
                if (index < 0 || chosen[index] is not null || !path.targetInfo.targetAvailable) continue;
                if (activeOnly && !SnapshotBuilder.IsActive(path)) continue;

                var source = path.sourceInfo;
                if (usedSources.Add((source.adapterId.HighPart, source.adapterId.LowPart, source.id)))
                    chosen[index] = path;
            }
        }

        return chosen.All(p => p is not null) ? chosen.Select(p => p!.Value).ToArray() : null;
    }

    private static void AddModes(ref DISPLAYCONFIG_PATH_INFO path, DisplayMode mode, List<DISPLAYCONFIG_MODE_INFO> modes)
    {
        var signal = mode.Signal ?? throw new ArgumentException("Exact modes need the signal of every display.");

        path.targetInfo.rotation = (DISPLAYCONFIG_ROTATION)mode.Rotation;
        path.targetInfo.scaling = (DISPLAYCONFIG_SCALING)mode.Scaling;
        path.targetInfo.refreshRate = Rational(mode.Refresh);
        path.targetInfo.scanLineOrdering = (DISPLAYCONFIG_SCANLINE_ORDERING)mode.ScanLine;

        path.targetInfo.targetModeInfoIdx = (ushort)modes.Count;
        var target = new DISPLAYCONFIG_MODE_INFO
        {
            infoType = DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_TARGET,
            id = path.targetInfo.id,
            adapterId = path.targetInfo.adapterId,
        };
        ref var video = ref target.Anonymous.targetMode.targetVideoSignalInfo;
        video.pixelRate = signal.PixelRate;
        video.hSyncFreq = Rational(signal.HSync);
        video.vSyncFreq = Rational(signal.VSync);
        video.activeSize = new DISPLAYCONFIG_2DREGION { cx = signal.ActiveWidth, cy = signal.ActiveHeight };
        video.totalSize = new DISPLAYCONFIG_2DREGION { cx = signal.TotalWidth, cy = signal.TotalHeight };
        video.Anonymous.videoStandard = signal.VideoStandard;
        video.scanLineOrdering = (DISPLAYCONFIG_SCANLINE_ORDERING)signal.ScanLine;
        modes.Add(target);

        path.sourceInfo.sourceModeInfoIdx = (ushort)modes.Count;
        var source = new DISPLAYCONFIG_MODE_INFO
        {
            infoType = DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE,
            id = path.sourceInfo.id,
            adapterId = path.sourceInfo.adapterId,
        };
        // Windows wants the size before rotation.
        source.Anonymous.sourceMode = new DISPLAYCONFIG_SOURCE_MODE
        {
            width = (uint)(mode.IsPortrait ? mode.Height : mode.Width),
            height = (uint)(mode.IsPortrait ? mode.Width : mode.Height),
            pixelFormat = (DISPLAYCONFIG_PIXELFORMAT)mode.PixelFormat,
            position = new POINTL { x = mode.X, y = mode.Y },
        };
        modes.Add(source);

        if (mode.Image is not { } image) return;
        path.targetInfo.desktopModeInfoIdx = (ushort)modes.Count;
        var desktop = new DISPLAYCONFIG_MODE_INFO
        {
            infoType = DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_DESKTOP_IMAGE,
            id = path.targetInfo.id,
            adapterId = path.targetInfo.adapterId,
        };
        desktop.Anonymous.desktopImageInfo = new DISPLAYCONFIG_DESKTOP_IMAGE_INFO
        {
            PathSourceSize = new POINTL { x = image.Width, y = image.Height },
            DesktopImageRegion = Rect(image.Region),
            DesktopImageClip = Rect(image.Clip),
        };
        modes.Add(desktop);
    }

    private static DISPLAYCONFIG_RATIONAL Rational(RefreshRate rate) => new() { Numerator = rate.Numerator, Denominator = rate.Denominator };

    private static RECTL Rect(RectI r) => new() { left = r.Left, top = r.Top, right = r.Right, bottom = r.Bottom };
}
