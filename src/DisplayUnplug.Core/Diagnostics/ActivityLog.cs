using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DisplayUnplug.Core.Diagnostics;

/// <summary>One action of the app or the guard, with its technical steps.</summary>
public sealed record Activity(DateTimeOffset Time, LogLevel Level, string Text, string Details, string? Operation);

/// <summary>Turns log files into a list a person can read.</summary>
public static class ActivityLog
{
    /// <summary>Category of the lines written as plain sentences for the user.</summary>
    public const string Result = "result";

    private const int MaxLines = 2000;

    private sealed record Entry(DateTimeOffset Time, LogLevel Level, string Category, string? Operation, string Message, JsonObject? Data);

    /// <summary>Newest first.</summary>
    public static IReadOnlyList<Activity> Read(IEnumerable<string> files)
    {
        var entries = ReadEntries(files);
        return entries
            .Select((e, i) => (Entry: e, Key: e.Operation ?? $"line{i}"))
            .GroupBy(e => e.Key, e => e.Entry)
            .Select(ToActivity)
            .OfType<Activity>()
            .OrderByDescending(a => a.Time)
            .ToList();
    }

    /// <summary>Text for a bug report. The log is already free of identifying data.</summary>
    public static string Report(string systemInfo, IEnumerable<string> files, int count = 200)
    {
        var text = new StringBuilder("DisplayUnplug report\n").AppendLine(systemInfo).AppendLine();
        foreach (var entry in ReadEntries(files).TakeLast(count))
            text.AppendLine($"{entry.Time.UtcDateTime:yyyy-MM-dd HH:mm:ss.fff} {entry.Level} {Line(entry)}{(entry.Operation is null ? "" : $" [{entry.Operation}]")}");
        return text.ToString();
    }

    private static List<Entry> ReadEntries(IEnumerable<string> files)
    {
        var lines = new List<string>();
        foreach (var file in files)
        {
            try
            {
                using var reader = new StreamReader(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                while (reader.ReadLine() is { } line) lines.Add(line);
            }
            catch (IOException)
            {
                // Rotated away in the meantime.
            }
        }
        return lines.TakeLast(MaxLines).Select(Parse).OfType<Entry>().ToList();
    }

    private static Entry? Parse(string line)
    {
        try
        {
            var node = JsonNode.Parse(line)!;
            return new Entry(
                DateTimeOffset.Parse((string)node["time"]!, CultureInfo.InvariantCulture),
                Enum.Parse<LogLevel>((string)node["level"]!),
                (string)node["category"]!, (string?)node["operation"], (string)node["message"]!, node["data"] as JsonObject);
        }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException or NullReferenceException or InvalidOperationException)
        {
            return null;
        }
    }

    private static Activity? ToActivity(IGrouping<string, Entry> group)
    {
        var entries = group.ToList();
        var results = entries.Where(e => e.Category == Result).ToList();

        // Lines without a result are internal. Show them only when something went wrong.
        if (results.Count == 0 && entries.All(e => e.Level == LogLevel.Info)) return null;

        var title = results.MaxBy(e => e.Level) ?? entries.MaxBy(e => e.Level)!;
        return new Activity(entries[^1].Time, title.Level, title.Message,
            string.Join('\n', entries.Where(e => e != title || e.Data is not null).Select(Line)), entries[0].Operation);
    }

    private static string Line(Entry entry) =>
        entry.Data is { Count: > 0 } data
            ? $"{entry.Category}: {entry.Message} ({string.Join(", ", data.Where(p => p.Value is not null).Select(p => $"{p.Key}: {Value(p.Value!)}"))})"
            : $"{entry.Category}: {entry.Message}";

    private static string Value(JsonNode node) => node switch
    {
        JsonArray array => string.Join("; ", array.Select(i => i is null ? "" : Value(i))),
        JsonObject o => string.Join(" ", o.Where(p => p.Value is not null).Select(p => p.Key is "id" or "name" or "position" or "size" or "mode" ? $"{p.Value}" : $"{p.Key}={p.Value}")),
        _ => node.ToString(),
    };
}
