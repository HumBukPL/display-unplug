using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using DisplayUnplug.Core;
using DisplayUnplug.Core.Audio;
using DisplayUnplug.Core.Diagnostics;
using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = Encoding.UTF8;

const string Usage = """
    Usage: DisplayUnplug.DevTool <command>
      list               Show connected displays. Changes nothing.
      check              Ask Windows which layouts it would accept. Changes nothing.
      backup <file>      Save the current layout. Changes nothing.
      restore <file>     Bring back a saved layout.
      hide <number>      Hide a display. The number comes from "list".
      activate <number>  Turn a display on.
      only <number>      Hide all displays except one.

    restore, hide, activate and only go back after 15 seconds unless you press Enter.
    If you lose the picture: Win+P, then Extend.
    """;

using var log = new FileLog(FileLog.DefaultFolder, "devtool");
var version = Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "unknown";
log.Write(LogLevel.Info, "app", "DevTool started", SystemInfo.Read(version));

var api = new CcdDisplayApi();
var applier = new LayoutApplier(api, new SystemClock(), log);
try
{
    var now = api.Read();
    log.Write(LogLevel.Info, "displays", "Display list", DisplayLogData.From(now));
    var state = StateTracker.Capture(StateTracker.Merge(DisplayState.Empty, now, out _), now);
    switch (args)
    {
        case ["list"]:
            for (var i = 0; i < now.Displays.Count; i++) Print(now.Displays[i], i + 1);
            Console.WriteLine($"Sound output: {new WindowsAudio(log).Read() ?? "none"}");
            Console.WriteLine($"Log: {log.CurrentFile}");
            return 0;

        case ["check"]:
            Check(state, now);
            return 0;

        case ["backup", var file]:
            new Store(Path.GetFullPath(file) + ".backup").Save(Backup(now, state));
            Console.WriteLine($"Saved to {Path.GetFullPath(file)}.backup");
            return 0;

        case ["restore", var file]:
            if (new Store(Path.GetFullPath(file) + ".backup").LoadRollback() is not { } saved) return Fail("No backup there.");
            return await ChangeAsync(new LayoutGoal(saved.Layout.Where(d => now.IsConnected(d.DevicePath)).Select(d =>
                new GoalItem(d.DevicePath, d.Name, d.Canvas, d.Settings!.Mode, d.Settings.Hdr)).ToList(), saved.Primary), now, state);

        case ["hide" or "activate" or "only", var text] when int.TryParse(text, out var number) && number >= 1 && number <= now.Displays.Count:
            var path = now.Displays[number - 1].DevicePath;
            DisplayAction action = args[0] switch
            {
                "hide" => new DisplayAction.Hide(path),
                "activate" => new DisplayAction.Activate(path),
                _ => new DisplayAction.HideAllExcept(path),
            };
            var plan = ActionPlanner.Plan(action, state, now);
            if (plan.Refusal is { } refusal) return Fail($"{refusal.Title}. {refusal.Text}");
            if (plan.Goal is null) return Fail("Nothing to change.");
            return await ChangeAsync(plan.Goal, now, state);

        default:
            Console.WriteLine(Usage);
            return args.Length == 0 ? 0 : 2;
    }
}
catch (Exception e) when (e is Win32Exception or InvalidDataException)
{
    log.Write(LogLevel.Error, "displays", "DevTool failed", new() { ["error"] = e.ToString() });
    return Fail(e.Message);
}

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

static PendingRollback Backup(DisplaySnapshot now, DisplayState state)
{
    var exact = StateTracker.Exact(now, state);
    return new PendingRollback(state, exact.Items.Select(i => new ConfigurationDisplay(
        i.DevicePath, i.Name, true, i.Canvas, new SavedSettings(i.Mode!, i.Hdr))).ToList(), exact.Primary);
}

async Task<int> ChangeAsync(LayoutGoal goal, DisplaySnapshot before, DisplayState state)
{
    var exact = StateTracker.Exact(before, state);
    var outcome = await applier.ApplyAsync(goal, "devtool");
    Console.WriteLine($"Result: {outcome.Status}");
    foreach (var difference in outcome.Differences) Console.WriteLine($"  {difference.Title}. {difference.Text}");
    if (outcome.Status == ApplyStatus.Applied)
    {
        Console.WriteLine("Press Enter within 15 seconds to keep this layout.");
        var answer = Task.Run(Console.ReadLine);
        if (await Task.WhenAny(answer, Task.Delay(DisplayCoordinator.ConfirmTime)) == answer && await answer is not null) return 0;
    }
    if (!outcome.Changed) return 1;
    var back = await applier.ApplyAsync(exact, "devtool-back");
    Console.WriteLine($"Previous layout: {back.Status}");
    return back.Status == ApplyStatus.Applied ? 0 : 1;
}

void Check(DisplayState state, DisplaySnapshot now)
{
    Ask("Current layout", StateTracker.Exact(now, state));
    foreach (var display in now.Active)
    {
        Try($"Hide {display.Name}", new DisplayAction.Hide(display.DevicePath));
        Try($"Only {display.Name}", new DisplayAction.HideAllExcept(display.DevicePath));
        Try($"{display.Name} as primary", new DisplayAction.SetPrimary(display.DevicePath));
    }

    void Try(string title, DisplayAction action)
    {
        if (ActionPlanner.Plan(action, state, now).Goal is { } goal) Ask(title, goal);
    }

    void Ask(string title, LayoutGoal goal)
    {
        static string Text(int code) => code == 0 ? "OK" : $"{code} {new Win32Exception(code).Message}";
        Console.WriteLine($"{title,-32} exact: {Text(applier.Validate(goal, allowChanges: false)),-6} with changes: {Text(applier.Validate(goal, allowChanges: true))}");
    }
}

static void Print(DisplayInfo display, int index)
{
    var status = display.IsPrimary ? "active, primary" : display.IsActive ? "active" : "inactive";
    Console.WriteLine($"{index}. {display.Name} ({display.Connector}) - {status}");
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
    Console.WriteLine($"   Dolby Vision {(display.DolbyVision ? "supported" : "not supported")}");
    Console.WriteLine($"   HDR {hdr}");
    Console.WriteLine();
}
