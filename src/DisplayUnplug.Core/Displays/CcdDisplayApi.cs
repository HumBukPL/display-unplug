using System.Collections.Concurrent;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Windows.Win32;
using Windows.Win32.Devices.Display;
using Windows.Win32.Foundation;
using Windows.Win32.UI.ColorSystem;

namespace DisplayUnplug.Core.Displays;

/// <summary>Reads and changes displays through the Windows CCD API.</summary>
public sealed class CcdDisplayApi : IDisplayApi
{
    private const QUERY_DISPLAY_CONFIG_FLAGS QueryFlags =
        QUERY_DISPLAY_CONFIG_FLAGS.QDC_ALL_PATHS | QUERY_DISPLAY_CONFIG_FLAGS.QDC_VIRTUAL_MODE_AWARE;

    private const int MaxQueryAttempts = 10;
    private const int MaxReadAttempts = 3;
    private const int ReadRetryDelay = 100;

    private readonly ConcurrentDictionary<string, EdidIdentity?> _edids = new();

    public DisplaySnapshot Read()
    {
        // A display can disappear between the list and the question about its name.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var (paths, modes) = Query();
                return SnapshotBuilder.Build(paths, modes, GetDetails);
            }
            catch (Exception e) when (e is InvalidDataException or Win32Exception { NativeErrorCode: not (int)WIN32_ERROR.ERROR_ACCESS_DENIED })
            {
                if (attempt == MaxReadAttempts) throw e as Win32Exception ?? new Win32Exception((int)WIN32_ERROR.ERROR_GEN_FAILURE, e.Message);
                Thread.Sleep(ReadRetryDelay);
            }
        }
    }

    public int Apply(IReadOnlyList<LayoutItem> items, ApplyMode mode, bool validateOnly)
    {
        if (items.Count == 0) throw new ArgumentException("At least one display must stay on.", nameof(items));

        var (available, _) = Query();
        var targets = MapTargets(available);

        // A display was unplugged after planning.
        if (items.Any(i => !targets.ContainsKey(i.DevicePath))) return (int)WIN32_ERROR.ERROR_BAD_CONFIGURATION;

        var wanted = items.Select(i => (SnapshotBuilder.KeyOf(targets[i.DevicePath].targetInfo), i.Mode)).ToList();
        var topologyOnly = mode is ApplyMode.Topology or ApplyMode.TopologyWithoutDatabase;
        if (TargetStateBuilder.Build(available, wanted, topologyOnly) is not var (paths, modes)) return (int)WIN32_ERROR.ERROR_BAD_CONFIGURATION;

        // SDC_SAVE_TO_DATABASE is only valid together with SDC_APPLY.
        var flags = SET_DISPLAY_CONFIG_FLAGS.SDC_VIRTUAL_MODE_AWARE
            | (validateOnly ? SET_DISPLAY_CONFIG_FLAGS.SDC_VALIDATE : SET_DISPLAY_CONFIG_FLAGS.SDC_APPLY);
        if (mode == ApplyMode.Topology)
        {
            flags |= SET_DISPLAY_CONFIG_FLAGS.SDC_TOPOLOGY_SUPPLIED | SET_DISPLAY_CONFIG_FLAGS.SDC_ALLOW_PATH_ORDER_CHANGES;
        }
        else
        {
            flags |= SET_DISPLAY_CONFIG_FLAGS.SDC_USE_SUPPLIED_DISPLAY_CONFIG;
            if (!validateOnly) flags |= SET_DISPLAY_CONFIG_FLAGS.SDC_SAVE_TO_DATABASE;
            if (mode == ApplyMode.AllowChanges) flags |= SET_DISPLAY_CONFIG_FLAGS.SDC_ALLOW_CHANGES;
        }
        return PInvoke.SetDisplayConfig(paths, modes, flags);
    }

    public int SetHdr(string devicePath, bool enabled)
    {
        if (!MapTargets(Query().Paths).TryGetValue(devicePath, out var path)) return (int)WIN32_ERROR.ERROR_NOT_FOUND;

        var current = new DISPLAYCONFIG_SET_HDR_STATE
        {
            header = Header<DISPLAYCONFIG_SET_HDR_STATE>(
                DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_SET_HDR_STATE, path.targetInfo),
        };
        current.Anonymous.value = enabled ? 1u : 0u;
        if (PInvoke.DisplayConfigSetDeviceInfo(current.header) == 0) return 0;

        var older = new DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE
        {
            header = Header<DISPLAYCONFIG_SET_ADVANCED_COLOR_STATE>(
                DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_SET_ADVANCED_COLOR_STATE, path.targetInfo),
        };
        older.Anonymous.value = enabled ? 1u : 0u;
        return PInvoke.DisplayConfigSetDeviceInfo(older.header);
    }

    public ColorProfiles? ReadColorProfiles(string devicePath)
    {
        if (!MapTargets(Query().Paths).TryGetValue(devicePath, out var path) || !SnapshotBuilder.IsActive(path)) return null;
        return new ColorProfiles(ReadProfile(path, hdr: false), ReadProfile(path, hdr: true));
    }

    public unsafe int SetColorProfile(string devicePath, bool hdr, string profile)
    {
        if (!MapTargets(Query().Paths).TryGetValue(devicePath, out var path)) return (int)WIN32_ERROR.ERROR_NOT_FOUND;
        return PInvoke.ColorProfileSetDisplayDefaultAssociation(
            WCS_PROFILE_MANAGEMENT_SCOPE.WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER,
            profile, COLORPROFILETYPE.CPT_ICC, Subtype(hdr), path.sourceInfo.adapterId, path.sourceInfo.id).Value;
    }

    private static unsafe string? ReadProfile(DISPLAYCONFIG_PATH_INFO path, bool hdr)
    {
        var result = PInvoke.ColorProfileGetDisplayDefault(
            WCS_PROFILE_MANAGEMENT_SCOPE.WCS_PROFILE_MANAGEMENT_SCOPE_CURRENT_USER,
            path.sourceInfo.adapterId, path.sourceInfo.id, COLORPROFILETYPE.CPT_ICC, Subtype(hdr), out var name);
        if (result.Failed || name.Value is null) return null;

        var text = name.ToString();
        PInvoke.LocalFree(new HLOCAL(name.Value));
        return text.Length == 0 ? null : text;
    }

    private static COLORPROFILESUBTYPE Subtype(bool hdr) => hdr
        ? COLORPROFILESUBTYPE.CPST_EXTENDED_DISPLAY_COLOR_MODE
        : COLORPROFILESUBTYPE.CPST_STANDARD_DISPLAY_COLOR_MODE;

    private static (DISPLAYCONFIG_PATH_INFO[] Paths, DISPLAYCONFIG_MODE_INFO[] Modes) Query()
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
            return (paths[..(int)pathCount], modes[..(int)modeCount]);
        }
    }

    /// <summary>Device path to its path, preferring the active one.</summary>
    private static Dictionary<string, DISPLAYCONFIG_PATH_INFO> MapTargets(DISPLAYCONFIG_PATH_INFO[] paths)
    {
        var names = new Dictionary<TargetId, string>();
        var result = new Dictionary<string, DISPLAYCONFIG_PATH_INFO>();
        foreach (var path in paths.Where(p => p.targetInfo.targetAvailable).OrderByDescending(SnapshotBuilder.IsActive))
        {
            var key = SnapshotBuilder.KeyOf(path.targetInfo);
            if (names.ContainsKey(key)) continue;
            names[key] = GetName(path.targetInfo).monitorDevicePath.ToString();
            result.TryAdd(names[key], path);
        }
        return result;
    }

    private TargetDetails GetDetails(DISPLAYCONFIG_PATH_TARGET_INFO target)
    {
        var name = GetName(target);
        var devicePath = name.monitorDevicePath.ToString();
        var friendlyName = name.monitorFriendlyDeviceName.ToString().Trim();
        return new TargetDetails(
            devicePath,
            friendlyName.Length > 0 ? friendlyName : "Unknown display",
            ReadHdr(target),
            _edids.GetOrAdd(devicePath, Edid.Read));
    }

    private static DISPLAYCONFIG_TARGET_DEVICE_NAME GetName(DISPLAYCONFIG_PATH_TARGET_INFO target)
    {
        var name = new DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            header = Header<DISPLAYCONFIG_TARGET_DEVICE_NAME>(
                DISPLAYCONFIG_DEVICE_INFO_TYPE.DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME, target),
        };
        Check((WIN32_ERROR)PInvoke.DisplayConfigGetDeviceInfo(ref name.header));
        return name;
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
