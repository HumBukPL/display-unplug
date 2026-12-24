using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using DisplayUnplug.Core.Diagnostics;
using DisplayUnplug.Core.Displays;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = Encoding.UTF8;

if (args is not ["list"])
{
    Console.WriteLine("Usage: DisplayUnplug.DevTool list");
    Console.WriteLine("  list   Show connected displays. Changes nothing.");
    return args.Length == 0 ? 0 : 2;
}

using var log = new FileLog(FileLog.DefaultFolder, "devtool");
var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown";
log.Write(LogLevel.Info, "app", "DevTool started", SystemInfo.Read(version));

try
{
    var snapshot = new CcdDisplayApi().Read();
    log.Write(LogLevel.Info, "displays", "Display list", DisplayLogData.From(snapshot));
    foreach (var (display, index) in snapshot.Displays.Select((d, i) => (d, i + 1)))
        Print(display, index);
    Console.WriteLine($"Log: {log.CurrentFile}");
    return 0;
}
catch (Exception e) when (e is Win32Exception or InvalidDataException)
{
    log.Write(LogLevel.Error, "displays", "Reading displays failed", new() { ["error"] = e.ToString() });
    Console.Error.WriteLine($"Reading displays failed: {e.Message}");
    return 1;
}

static void Print(DisplayInfo display, int index)
{
    var state = display.IsPrimary ? "active, primary" : display.IsActive ? "active" : "inactive";
    Console.WriteLine($"{index}. {display.Name} ({display.Connector}) - {state}");
    if (display.Mode is { } mode)
    {
        Console.WriteLine($"   {mode.Width} x {mode.Height}, {mode.Refresh.Hz:0.###} Hz, {mode.Rotation}");
        Console.WriteLine($"   Position {mode.X}, {mode.Y}");
    }
    var hdr = display.Hdr switch
    {
        null => "unknown",
        { Enabled: true } => "on",
        { Supported: true } => "off",
        _ => "not supported",
    };
    Console.WriteLine($"   HDR {hdr}");
    Console.WriteLine();
}
