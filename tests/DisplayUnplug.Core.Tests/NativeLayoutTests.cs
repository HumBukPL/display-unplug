using System.Runtime.CompilerServices;
using Windows.Win32.Devices.Display;
using Windows.Win32.Graphics.Gdi;

namespace DisplayUnplug.Core.Tests;

/// <summary>Sizes from the Windows SDK headers. A wrong size corrupts every display call.</summary>
public class NativeLayoutTests
{
    [Fact]
    public void Struct_sizes_match_the_sdk()
    {
        Assert.Equal(20, Unsafe.SizeOf<DISPLAYCONFIG_PATH_SOURCE_INFO>());
        Assert.Equal(48, Unsafe.SizeOf<DISPLAYCONFIG_PATH_TARGET_INFO>());
        Assert.Equal(72, Unsafe.SizeOf<DISPLAYCONFIG_PATH_INFO>());
        Assert.Equal(48, Unsafe.SizeOf<DISPLAYCONFIG_VIDEO_SIGNAL_INFO>());
        Assert.Equal(20, Unsafe.SizeOf<DISPLAYCONFIG_SOURCE_MODE>());
        Assert.Equal(40, Unsafe.SizeOf<DISPLAYCONFIG_DESKTOP_IMAGE_INFO>());
        Assert.Equal(64, Unsafe.SizeOf<DISPLAYCONFIG_MODE_INFO>());
        Assert.Equal(20, Unsafe.SizeOf<DISPLAYCONFIG_DEVICE_INFO_HEADER>());
        Assert.Equal(420, Unsafe.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>());
        Assert.Equal(32, Unsafe.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>());
        Assert.Equal(36, Unsafe.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>());
        Assert.Equal(840, Unsafe.SizeOf<DISPLAY_DEVICEW>());
    }

    [Fact]
    public void Virtual_mode_index_uses_the_high_word()
    {
        var source = new DISPLAYCONFIG_PATH_SOURCE_INFO();
        source.modeInfoIdx = 0x0003_FFFF;
        Assert.Equal(3, source.sourceModeInfoIdx);
        Assert.Equal(0xFFFF, source.cloneGroupId);
    }
}
