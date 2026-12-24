using DisplayUnplug.Core.Displays;
using Windows.Win32.Devices.Display;

namespace DisplayUnplug.Core.Tests;

public class TargetStateBuilderTests
{
    private static readonly DisplayMode Portrait = new(3840, 0, 1080, 1920, new(144, 1), Rotation.Portrait,
        Signal: new(1, new(1, 1), new(144, 1), 1920, 1080, 2000, 1100, 0, 1),
        Image: new(1920, 1080, new(0, 0, 1920, 1080), new(0, 0, 1920, 1080)));

    private static readonly DisplayMode Wide = new(0, 0, 3840, 2160, new(120, 1), Rotation.Landscape,
        Signal: new(1, new(1, 1), new(120, 1), 3840, 2160, 4000, 2200, 0, 1));

    /// <summary>Like QDC_ALL_PATHS: every target can use every source, active paths come first.</summary>
    private static DISPLAYCONFIG_PATH_INFO[] Available(params (uint Source, uint Target)[] active)
    {
        static DISPLAYCONFIG_PATH_INFO Path(uint source, uint target, bool on)
        {
            var path = new DISPLAYCONFIG_PATH_INFO { flags = on ? 1u : 0u };
            path.sourceInfo.id = source;
            path.targetInfo.id = target;
            path.targetInfo.targetAvailable = true;
            return path;
        }
        return [.. active.Select(a => Path(a.Source, a.Target, true)),
            .. from target in new uint[] { 10, 11, 12 } from source in new uint[] { 0, 1, 2, 3 }
               where !active.Contains((source, target)) select Path(source, target, false)];
    }

    private static TargetId Id(uint target) => new(0, 0, target);

    [Fact]
    public void Modes_survive_a_round_trip_including_rotation()
    {
        var available = Available((0, 10), (1, 11));
        var (paths, modes) = TargetStateBuilder.Build(available, [(Id(11), Wide), (Id(12), Portrait)], topologyOnly: false)!.Value;

        var result = SnapshotBuilder.Build(paths, modes, t => new TargetDetails($"{t.id}", "", null));
        Assert.Equal(Wide, result.Find("11")!.Mode);
        Assert.Equal(Portrait, result.Find("12")!.Mode);

        // Windows stores the size before rotation.
        var source = modes[paths[1].sourceInfo.sourceModeInfoIdx].sourceMode;
        Assert.Equal((1920u, 1080u), (source.width, source.height));
    }

    [Fact]
    public void Every_display_has_its_own_source_and_active_ones_keep_theirs()
    {
        var available = Available((2, 10), (0, 11));
        var (paths, _) = TargetStateBuilder.Build(available, [(Id(12), Wide), (Id(11), Wide), (Id(10), Wide)], topologyOnly: false)!.Value;
        Assert.Equal(3, paths.Select(p => p.sourceInfo.id).Distinct().Count());
        Assert.Equal(0u, paths[1].sourceInfo.id);
        Assert.Equal(2u, paths[2].sourceInfo.id);
    }

    [Fact]
    public void Topology_has_no_modes_and_separate_clone_groups()
    {
        var (paths, modes) = TargetStateBuilder.Build(Available((0, 10)), [(Id(10), null), (Id(11), null)], topologyOnly: true)!.Value;
        Assert.Empty(modes);
        Assert.All(paths, p => Assert.Equal(0xFFFF, p.sourceInfo.sourceModeInfoIdx));
        Assert.Equal([0, 1], paths.Select(p => (int)p.sourceInfo.cloneGroupId));
    }
}
