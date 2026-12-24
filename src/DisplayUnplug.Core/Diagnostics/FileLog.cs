using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace DisplayUnplug.Core.Diagnostics;

public enum LogLevel { Info, Warning, Error }

/// <summary>
/// JSON Lines log written on a background task. A logging failure never reaches the caller.
/// </summary>
public sealed class FileLog : IDisposable
{
    private static readonly TimeSpan FlushTimeout = TimeSpan.FromSeconds(1);

    // Keeps non-ASCII display names readable. The file is never embedded in HTML.
    private static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Channel<Item> _queue = Channel.CreateUnbounded<Item>(new() { SingleReader = true });
    private readonly string _folder;
    private readonly string _name;
    private readonly long _maxFileBytes;
    private readonly int _maxFiles;
    private readonly Task _writer;

    // A line to write, a flush request, or neither: delete everything.
    private sealed record Item(string? Line, ManualResetEventSlim? Flushed);

    /// <param name="name">File name prefix, one per program, so two programs never share a file.</param>
    public FileLog(string folder, string name, long maxFileBytes = 1024 * 1024, int maxFiles = 5)
    {
        _folder = folder;
        _name = name;
        _maxFileBytes = maxFileBytes;
        _maxFiles = maxFiles;
        _writer = Task.Run(WriteLoop);
    }

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DisplayUnplug", "logs");

    public string CurrentFile => FilePath(0);

    /// <summary>All log files, oldest first.</summary>
    public IReadOnlyList<string> Files => Enumerable.Range(0, _maxFiles).Reverse().Select(FilePath).Where(File.Exists).ToList();

    /// <summary>Deletes all lines written so far.</summary>
    public void Clear()
    {
        _queue.Writer.TryWrite(new Item(null, null));
        Flush();
    }

    /// <param name="flush">Waits until the line is on disk. Errors always do.</param>
    public void Write(LogLevel level, string category, string message,
        JsonObject? data = null, string? operation = null, bool flush = false)
    {
        try
        {
            var entry = new JsonObject
            {
                ["time"] = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                ["level"] = level.ToString(),
                ["category"] = category,
                ["operation"] = operation,
                ["message"] = Redactor.Text(message),
                ["data"] = Redact(data),
            };
            _queue.Writer.TryWrite(new Item(entry.ToJsonString(Json), null));
            if (flush || level == LogLevel.Error) Flush();
        }
        catch (Exception)
        {
            // Logging must never break a display operation.
        }
    }

    public void Flush()
    {
        var flushed = new ManualResetEventSlim();
        if (_queue.Writer.TryWrite(new Item(null, flushed))) flushed.Wait(FlushTimeout);
    }

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _writer.Wait(FlushTimeout);
    }

    private string FilePath(int age) => Path.Combine(_folder, age == 0 ? $"{_name}.jsonl" : $"{_name}.{age}.jsonl");

    private async Task WriteLoop()
    {
        FileStream? stream = null;
        await foreach (var item in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                if (item.Line is not null)
                {
                    stream ??= Open();
                    var bytes = Encoding.UTF8.GetBytes(item.Line + "\n");
                    if (stream.Length > 0 && stream.Length + bytes.Length > _maxFileBytes)
                    {
                        stream.Dispose();
                        stream = null;
                        Rotate();
                        stream = Open();
                    }
                    stream.Write(bytes);

                    // Hands the line to Windows, so that it survives when the process is killed.
                    stream.Flush();
                }
                else if (item.Flushed is not null)
                {
                    stream?.Flush(flushToDisk: true);
                }
                else
                {
                    stream?.Dispose();
                    stream = null;
                    foreach (var file in Files) File.Delete(file);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // Drop the line and reopen the file for the next one.
                try { stream?.Dispose(); } catch (IOException) { }
                stream = null;
            }
            item.Flushed?.Set();
        }

        try { stream?.Dispose(); } catch (IOException) { }
    }

    private FileStream Open()
    {
        Directory.CreateDirectory(_folder);
        return new FileStream(CurrentFile, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete);
    }

    private void Rotate()
    {
        File.Delete(FilePath(_maxFiles - 1));
        for (var age = _maxFiles - 2; age >= 0; age--)
        {
            if (File.Exists(FilePath(age))) File.Move(FilePath(age), FilePath(age + 1), overwrite: true);
        }
    }

    private static JsonNode? Redact(JsonNode? node) => node switch
    {
        JsonObject o => new JsonObject(o.Select(p => KeyValuePair.Create(p.Key, Redact(p.Value)))),
        JsonArray a => new JsonArray(a.Select(Redact).ToArray()),
        JsonValue v when v.TryGetValue<string>(out var s) => JsonValue.Create(Redactor.Text(s)),
        _ => node?.DeepClone(),
    };
}
