using System.Text.Json.Nodes;
using DisplayUnplug.Core.Diagnostics;

namespace DisplayUnplug.Core.Tests;

public sealed class DiagnosticsTests : IDisposable
{
    private const string DevicePath = @"\\?\DISPLAY#ABC1234#5&11111111&0&UID256#{00000000-0000-0000-0000-000000000000}";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "DisplayUnplug.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Device_path_keeps_only_the_model_and_a_hash()
    {
        var text = Redactor.Text($"Lost {DevicePath} now");
        Assert.Matches("^Lost ABC1234~[0-9a-f]{8} now$", text);
        Assert.Equal(Redactor.DevicePath(DevicePath), Redactor.DevicePath(DevicePath.ToLowerInvariant()).Replace("abc", "ABC"));
    }

    [Fact]
    public void User_folder_is_replaced() =>
        Assert.Equal(@"%USERPROFILE%\file", Redactor.Text(@"c:\users\Someone\file", @"C:\Users\someone"));

    [Fact]
    public void Error_is_on_disk_right_after_the_call_and_data_is_redacted()
    {
        using var log = new FileLog(_folder, "test");
        log.Write(LogLevel.Error, "apply", "Failed", new JsonObject { ["list"] = new JsonArray(DevicePath) }, operation: "op1");

        using var reader = new StreamReader(new FileStream(log.CurrentFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
        var entry = JsonNode.Parse(reader.ReadLine()!)!;
        Assert.Equal("Error", (string?)entry["level"]);
        Assert.Equal("op1", (string?)entry["operation"]);
        Assert.StartsWith("ABC1234~", (string?)entry["data"]!["list"]![0]);
    }

    [Fact]
    public void Old_files_are_deleted()
    {
        using (var log = new FileLog(_folder, "test", maxFileBytes: 300, maxFiles: 3))
        {
            for (var i = 0; i < 40; i++) log.Write(LogLevel.Info, "test", $"Line {i}");
        }

        var files = Directory.GetFiles(_folder);
        Assert.Equal(3, files.Length);
        Assert.All(files, f => Assert.True(new FileInfo(f).Length <= 300));
        Assert.Contains("Line 39", File.ReadAllText(Path.Combine(_folder, "test.jsonl")));
    }

    [Fact]
    public void A_folder_that_cannot_be_created_does_not_throw()
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "occupied");
        File.WriteAllText(file, "");
        using var log = new FileLog(file, "test");
        log.Write(LogLevel.Error, "test", "Nowhere to go");
    }
}
