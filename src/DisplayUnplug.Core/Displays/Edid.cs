using System.Text;
using Microsoft.Win32;

namespace DisplayUnplug.Core.Displays;

internal static class Edid
{
    /// <summary>Reads the EDID Windows stored for a display. Null when there is none.</summary>
    public static EdidIdentity? Read(string devicePath)
    {
        // \\?\DISPLAY#MODEL#INSTANCE#{interface}
        var parts = devicePath.Split('#');
        if (parts.Length < 3) return null;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
            return new EdidIdentity(parts[1], key?.GetValue("EDID") is byte[] edid ? ParseSerial(edid) : null);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return new EdidIdentity(parts[1], null);
        }
    }

    internal static string? ParseSerial(ReadOnlySpan<byte> edid)
    {
        if (edid.Length < 128) return null;

        // Four 18-byte descriptors. Tag 0xFF holds the serial number as text.
        for (var offset = 54; offset <= 108; offset += 18)
        {
            var block = edid.Slice(offset, 18);
            if (block[0] != 0 || block[1] != 0 || block[3] != 0xFF) continue;
            var text = Encoding.ASCII.GetString(block[5..]).Split('\n')[0].Trim(' ', '\0');
            if (text.Length > 0) return text;
        }

        var number = BitConverter.ToUInt32(edid.Slice(12, 4));
        return number == 0 ? null : number.ToString("X8");
    }
}
