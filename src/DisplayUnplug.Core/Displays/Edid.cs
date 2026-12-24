using System.Text;
using Microsoft.Win32;

namespace DisplayUnplug.Core.Displays;

internal sealed record EdidInfo(EdidIdentity Identity, bool DolbyVision);

internal static class Edid
{
    private const int BlockSize = 128;

    /// <summary>Reads the EDID Windows stored for a display. Null when there is none.</summary>
    public static EdidInfo? Read(string devicePath)
    {
        // \\?\DISPLAY#MODEL#INSTANCE#{interface}
        var parts = devicePath.Split('#');
        if (parts.Length < 3) return null;

        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(
                $@"SYSTEM\CurrentControlSet\Enum\DISPLAY\{parts[1]}\{parts[2]}\Device Parameters");
            return key?.GetValue("EDID") is byte[] edid
                ? new EdidInfo(new EdidIdentity(parts[1], ParseSerial(edid)), HasDolbyVision(edid))
                : new EdidInfo(new EdidIdentity(parts[1], null), false);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            return new EdidInfo(new EdidIdentity(parts[1], null), false);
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

    /// <summary>Looks for the Dolby Vision video block in the CTA-861 extensions.</summary>
    internal static bool HasDolbyVision(ReadOnlySpan<byte> edid)
    {
        const int cta = 0x02, extended = 7, vendorVideo = 0x01;

        for (var start = BlockSize; start + BlockSize <= edid.Length; start += BlockSize)
        {
            var block = edid.Slice(start, BlockSize);
            if (block[0] != cta) continue;

            // Data blocks fill the space from byte 4 up to the detailed timings.
            var end = Math.Min((int)block[2], BlockSize - 1);
            for (var i = 4; i < end;)
            {
                var length = block[i] & 0x1F;
                var data = block.Slice(i + 1, Math.Min(length, BlockSize - i - 1));

                // Dolby Atmos has the same vendor number, but is an audio block (0x11).
                if (block[i] >> 5 == extended && data.Length >= 4 && data[0] == vendorVideo
                    && data[1] == 0x46 && data[2] == 0xD0 && data[3] == 0x00) return true;
                i += length + 1;
            }
        }
        return false;
    }
}
