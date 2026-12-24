using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Windows.Win32;
using Windows.Win32.Graphics.Gdi;

namespace DisplayUnplug.Core.Diagnostics;

public static class SystemInfo
{
    public static JsonObject Read(string appVersion) => new()
    {
        ["app"] = appVersion,
        ["windows"] = Environment.OSVersion.Version.ToString(),
        ["gpus"] = new JsonArray(ReadGpus().Select(g => (JsonNode)JsonValue.Create(g)).ToArray()),
    };

    /// <summary>Name and driver version of every graphics adapter.</summary>
    private static List<string> ReadGpus()
    {
        const string machinePrefix = @"\Registry\Machine\";
        var gpus = new List<string>();
        var device = new DISPLAY_DEVICEW { cb = (uint)Unsafe.SizeOf<DISPLAY_DEVICEW>() };
        for (uint i = 0; PInvoke.EnumDisplayDevices(null, i, ref device, 0); i++)
        {
            var key = device.DeviceKey.ToString();
            string? driver = null;
            if (key.StartsWith(machinePrefix, StringComparison.OrdinalIgnoreCase))
            {
                using var registry = Registry.LocalMachine.OpenSubKey(key[machinePrefix.Length..]);
                driver = registry?.GetValue("DriverVersion") as string;
            }

            // One adapter is listed once per output.
            var gpu = $"{device.DeviceString} {driver ?? "unknown driver"}";
            if (!gpus.Contains(gpu)) gpus.Add(gpu);
        }
        return gpus;
    }
}
