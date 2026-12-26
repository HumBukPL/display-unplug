using DisplayUnplug.Core.Displays;
using Windows.Win32.Devices.Display;

namespace DisplayUnplug.Core.Tests;

public class SnapshotBuilderTests
{
    private static DISPLAYCONFIG_PATH_INFO Path(uint target, bool active = false, bool available = true, ushort mode = 0xFFFF)
    {
        var path = new DISPLAYCONFIG_PATH_INFO { flags = active ? 1u : 0u };
        path.sourceInfo.sourceModeInfoIdx = mode;
        path.targetInfo.id = target;
        path.targetInfo.targetAvailable = available;
        path.targetInfo.rotation = DISPLAYCONFIG_ROTATION.DISPLAYCONFIG_ROTATION_ROTATE90;
        path.targetInfo.refreshRate = new DISPLAYCONFIG_RATIONAL { Numerator = 143981, Denominator = 1000 };
        path.targetInfo.outputTechnology = DISPLAYCONFIG_VIDEO_OUTPUT_TECHNOLOGY.DISPLAYCONFIG_OUTPUT_TECHNOLOGY_HDMI;
        return path;
    }

    private static DISPLAYCONFIG_MODE_INFO SourceMode(int x, uint width, uint height)
    {
        var mode = new DISPLAYCONFIG_MODE_INFO { infoType = DISPLAYCONFIG_MODE_INFO_TYPE.DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE };
        mode.sourceMode = new DISPLAYCONFIG_SOURCE_MODE { width = width, height = height, position = new() { x = x } };
        return mode;
    }

    private static IReadOnlyList<DisplayInfo> Build(DISPLAYCONFIG_PATH_INFO[] paths, params DISPLAYCONFIG_MODE_INFO[] modes) =>
        SnapshotBuilder.Build(paths, modes, t => new TargetDetails($"path{t.id}", $"Display {t.id}", null)).Displays;

    [Fact]
    public void Each_target_is_listed_once_and_unavailable_ones_are_skipped()
    {
        var displays = Build([Path(1), Path(1), Path(2), Path(3, available: false)]);
        Assert.Equal(["path1", "path2"], displays.Select(d => d.DevicePath));
    }

    [Fact]
    public void A_target_without_an_identity_is_skipped()
    {
        var displays = SnapshotBuilder.Build([Path(1), Path(2)], [], t => new TargetDetails(t.id == 2 ? "" : "path1", "TV", null)).Displays;
        Assert.Equal("path1", Assert.Single(displays).DevicePath);
    }

    [Fact]
    public void An_active_path_wins_over_an_earlier_inactive_one()
    {
        var display = Assert.Single(Build([Path(1), Path(1, active: true, mode: 0)], SourceMode(0, 1920, 1080)));
        Assert.True(display.IsActive);
    }

    [Fact]
    public void Active_display_has_its_mode_position_and_rotation()
    {
        var displays = Build([Path(1, active: true, mode: 1), Path(2, active: true, mode: 0), Path(3)],
            SourceMode(0, 2160, 3840), SourceMode(3840, 1920, 1080));

        Assert.Equal(["path2", "path1", "path3"], displays.Select(d => d.DevicePath));
        Assert.True(displays[0].IsPrimary);
        Assert.Equal(new DisplayMode(3840, 0, 1080, 1920, new RefreshRate(143981, 1000), Rotation.Portrait, 0, 0, 0), displays[1].Mode);
        Assert.Equal("HDMI", displays[1].Connector);
        Assert.False(displays[2].IsActive);
        Assert.False(displays[2].IsPrimary);
    }

    [Fact]
    public void Active_path_without_a_mode_is_an_error() =>
        Assert.Throws<InvalidDataException>(() => Build([Path(1, active: true)]));
}
