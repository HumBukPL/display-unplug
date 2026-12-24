using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace DisplayUnplug.Core.Diagnostics;

/// <summary>Removes identifying data from anything that goes to the log.</summary>
public static partial class Redactor
{
    private static readonly string UserFolder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <summary>Keeps the model part of a device path and replaces the rest with a short hash.</summary>
    public static string DevicePath(string path)
    {
        var parts = path.Split('#');
        var model = parts.Length > 1 ? parts[1] : "display";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant()));
        return $"{model}~{Convert.ToHexStringLower(hash.AsSpan(0, 4))}";
    }

    public static string Text(string text) => Text(text, UserFolder);

    internal static string Text(string text, string userFolder)
    {
        text = DevicePathPattern().Replace(text, match => DevicePath(match.Value));
        return userFolder.Length == 0
            ? text
            : text.Replace(userFolder, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
    }

    [GeneratedRegex(@"\\\\\?\\DISPLAY#[^\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex DevicePathPattern();
}
