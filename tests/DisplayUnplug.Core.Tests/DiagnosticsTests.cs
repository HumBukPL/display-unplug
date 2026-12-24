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

public sealed class ActivityLogTests
{
    [Fact]
    public void Lines_of_one_operation_become_one_row_and_clear_removes_them()
    {
        var folder = Path.Combine(Path.GetTempPath(), "DisplayUnplug.Tests", Guid.NewGuid().ToString("N"));
        using (var log = new FileLog(folder, "test"))
        {
            log.Write(LogLevel.Info, "displays", "Display list");
            log.Write(LogLevel.Info, "apply", "Layout accepted", new JsonObject { ["strategy"] = "S1" }, "op1");
            log.Write(LogLevel.Info, ActivityLog.Result, "TV hidden", null, "op1");
            log.Write(LogLevel.Warning, "guard", "The correction failed", null, "op2");
            log.Flush();

            var rows = ActivityLog.Read(log.Files);
            Assert.Equal(["TV hidden", "The correction failed"], rows.Select(r => r.Text).Order(StringComparer.Ordinal));
            Assert.Contains("strategy: S1", rows.Single(r => r.Operation == "op1").Details);
            Assert.Contains("Display list", ActivityLog.Report("info", log.Files));

            log.Clear();
            Assert.Empty(ActivityLog.Read(log.Files));
        }
        Directory.Delete(folder, recursive: true);
    }
}

public sealed class FileLogCrashTests
{
    [Fact]
    public void Lines_reach_the_file_without_a_flush()
    {
        var folder = Directory.CreateTempSubdirectory("DisplayUnplug.Tests").FullName;
        using (var log = new FileLog(folder, "app"))
        {
            log.Write(LogLevel.Info, "app", "Started");
            Assert.True(SpinWait.SpinUntil(() => File.Exists(log.CurrentFile) && new FileInfo(log.CurrentFile).Length > 0, TimeSpan.FromSeconds(5)));
        }
        Directory.Delete(folder, recursive: true);
    }
}
