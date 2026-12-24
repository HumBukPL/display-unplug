using DisplayUnplug.Core.Displays;

namespace DisplayUnplug;

/// <summary>Sample displays for --demo: try the app without touching real ones.</summary>
internal static class Demo
{
    public static SimulatedDisplayApi CreateDisplays()
    {
        var api = new SimulatedDisplayApi();
        api.Add("demo1", "Dell P2419H", "DisplayPort", 1080, 1920, 60, new(-1080, -240), rotation: Rotation.Portrait);
        api.Add("demo2", "Dell AW3423DW", "DisplayPort", 3440, 1440, 175, new(0, 0), hdr: true);
        api.Add("demo3", "Dell S2721DGF", "DisplayPort", 2560, 1440, 165, new(3440, 0), hdr: true);
        api.Add("demo4", "LG TV", "HDMI", 3840, 2160, 120, new(6000, -360), hdr: true, hdrOn: true);
        return api;
    }
}
