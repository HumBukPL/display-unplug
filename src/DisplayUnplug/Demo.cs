using DisplayUnplug.Core.Audio;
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
        api.Add("demo4", "LG TV", "HDMI", 3840, 2160, 120, new(6000, -360), hdr: true, hdrOn: true, dolbyVision: true);
        return api;
    }
}

/// <summary>The TV plays the sound when it is the primary display, the speakers otherwise.</summary>
internal sealed class DemoAudio(SimulatedDisplayApi displays) : IAudioOutput
{
    public event Action? Changed { add => displays.Changed += value; remove => displays.Changed -= value; }

    public string? Read() => displays.Read().Primary is { DolbyVision: true } tv ? $"{tv.Name} (HDMI Audio)" : "Speakers (USB Audio)";
}
