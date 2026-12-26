using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Tests;

public class DolbyVisionTests
{
    // Header (tag and length), extended tag, vendor number, content.
    private static readonly byte[] Audio = [0x23, 0x09, 0x07, 0x07];
    private static readonly byte[] Vision = [0xEB, 0x01, 0x46, 0xD0, 0x00, 1, 2, 3, 4, 5, 6, 7];
    private static readonly byte[] Atmos = [0xE7, 0x11, 0x46, 0xD0, 0x00, 1, 2, 3];
    private static readonly byte[] Hdr10Plus = [0xE5, 0x01, 0x8B, 0x84, 0x90, 1];

    private static byte[] Create(byte tag, params byte[][] blocks)
    {
        var edid = new byte[256];
        var data = blocks.SelectMany(b => b).ToArray();
        edid[128] = tag;
        edid[130] = (byte)(4 + data.Length);
        data.CopyTo(edid, 132);
        return edid;
    }

    [Fact]
    public void Finds_the_video_block_among_others() => Assert.True(Edid.HasDolbyVision(Create(2, Audio, Hdr10Plus, Atmos, Vision)));

    [Fact]
    public void Dolby_sound_and_other_formats_are_not_Dolby_Vision() => Assert.False(Edid.HasDolbyVision(Create(2, Audio, Hdr10Plus, Atmos)));

    [Fact]
    public void Ignores_other_extensions_and_damaged_data()
    {
        Assert.False(Edid.HasDolbyVision(Create(0x70, Vision)));
        Assert.False(Edid.HasDolbyVision([]));
        Assert.False(Edid.HasDolbyVision(new byte[200]));
        var random = new Random(1);
        for (var i = 0; i < 2000; i++)
        {
            var edid = new byte[384];
            random.NextBytes(edid);
            edid[128] = edid[256] = 2;
            Edid.HasDolbyVision(edid);
        }
    }

    [Fact]
    public void Is_remembered_for_a_disconnected_display()
    {
        var tv = new DisplayInfo("tv", "TV", "HDMI", null, null, null, DolbyVision: true);
        var state = StateTracker.Merge(DisplayState.Empty, new([tv]), out _);
        state = StateTracker.Merge(state, new([]), out _);
        Assert.True(state.Find("tv")!.DolbyVision);
    }
}

public class OldStateTests
{
    [Fact]
    public void A_remembered_display_without_an_identity_is_removed()
    {
        var tv = new DisplayInfo("tv", "TV", "HDMI", null, null);
        var state = new DisplayState([new KnownDisplay("tv", null, "TV", "HDMI", default), new KnownDisplay("", null, "TV", "HDMI", default)]);
        Assert.Equal("tv", Assert.Single(StateTracker.Merge(state, new([tv]), out _).Displays).DevicePath);
    }

    [Fact]
    public void Files_from_the_first_version_still_load()
    {
        var folder = Path.Combine(Path.GetTempPath(), "DisplayUnplug.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "displays.json"), """
                {"Displays":[{"DevicePath":"tv","Edid":null,"Name":"TV","Connector":"HDMI","Canvas":{"X":0,"Y":0},"Hidden":true,
                "LastSettings":{"Mode":{"X":0,"Y":0,"Width":3840,"Height":2160,"Refresh":{"Numerator":120,"Denominator":1},"Rotation":"Landscape"},
                "Hdr":true,"Profiles":{"Sdr":null,"Hdr":"old.icc"}}}],"CleanExit":true,"SchemaVersion":1}
                """);
            var store = new Store(folder);
            var tv = store.LoadDisplays().Find("tv")!;
            Assert.False(store.WasReset);
            Assert.True(tv.Hidden);
            Assert.True(tv.LastSettings!.Hdr);
            Assert.False(tv.DolbyVision);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
