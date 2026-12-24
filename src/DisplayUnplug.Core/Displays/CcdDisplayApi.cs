using System.ComponentModel;
using System.Runtime.CompilerServices;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;

namespace DisplayUnplug.Core.Displays;

/// <summary>Reads displays through the Windows CCD API.</summary>
public sealed class CcdDisplayApi : IDisplayApi
{
    private const QUERY_DISPLAY_CONFIG_FLAGS QueryFlags =
        QUERY_DISPLAY_CONFIG_FLAGS.QDC_ALL_PATHS | QUERY_DISPLAY_CONFIG_FLAGS.QDC_VIRTUAL_MODE_AWARE;

    private const int MaxQueryAttempts = 10;

    public DisplaySnapshot Read()
    {
        for (var attempt = 1; ; attempt++)
        {
            Check(PInvoke.GetDisplayConfigBufferSizes(QueryFlags, out var pathCount, out var modeCount));
            var paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            var modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            var result = PInvoke.QueryDisplayConfig(QueryFlags, ref pathCount, paths, ref modeCount, modes);

            // The layout changed between the two calls.
            if (result == WIN32_ERROR.ERROR_INSUFFICIENT_BUFFER && attempt < MaxQueryAttempts) continue;

            Check(result);
            return SnapshotBuilder.Build(paths.AsSpan(0, (int)pathCount), modes.AsSpan(0, (int)modeCount), GetDetails);
        }
    }

    private static TargetDetails GetDetails(DISPLAYCONFIG_PATH_TARGET_INFO target)
    {
        var name = new DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            header = Header<DISPLAYCONFIG_TARGET_DEVICE_NAME>(
                DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, target),
        };
        Check((WIN32_ERROR)PInvoke.DisplayConfigGetDeviceInfo(ref name.header));

        var friendlyName = name.monitorFriendlyDeviceName.ToString().Trim();
        return new TargetDetails(
            name.monitorDevicePath.ToString(),
            friendlyName.Length > 0 ? friendlyName : "Unknown display",
            ReadHdr(target));
    }

    /// <summary>Tries the Windows 11 24H2 query first, then the older one.</summary>
    private static HdrState? ReadHdr(DISPLAYCONFIG_PATH_TARGET_INFO target)
    {
        var current = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2
        {
            header = Header<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO_2>(
                DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2, target),
        };
        if (PInvoke.DisplayConfigGetDeviceInfo(ref current.header) == 0)
            return new HdrState(current.highDynamicRangeSupported, current.highDynamicRangeUserEnabled);

        var older = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
        {
            header = Header<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(
                DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO, target),
        };
        return PInvoke.DisplayConfigGetDeviceInfo(ref older.header) == 0
            ? new HdrState(older.advancedColorSupported, older.advancedColorEnabled)
            : null;
    }

    private static DISPLAYCONFIG_DEVICE_INFO_HEADER Header<T>(
        DISPLAYCONFIG_DEVICE_INFO_TYPE type, DISPLAYCONFIG_PATH_TARGET_INFO target) where T : unmanaged => new()
        {
            type = type,
            size = (uint)Unsafe.SizeOf<T>(),
            adapterId = target.adapterId,
            id = target.id,
        };

    private static void Check(WIN32_ERROR result)
    {
        if (result != WIN32_ERROR.ERROR_SUCCESS) throw new Win32Exception((int)result);
    }
}
