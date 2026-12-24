using System.ComponentModel;
using System.Text.Json.Nodes;
using DisplayUnplug.Core.Diagnostics;
using DisplayUnplug.Core.Displays;

namespace DisplayUnplug.Core.Planning;

/// <param name="Mode">Null when the display was never active while the app ran.</param>
public sealed record GoalItem(string DevicePath, string Name, PointI Canvas, DisplayMode? Mode, bool? Hdr = null, ColorProfiles? Profiles = null);

/// <summary>Displays that should be on. All others are turned off.</summary>
/// <param name="Exact">Use the positions as they are, e.g. to restore a layout Windows already had.</param>
public sealed record LayoutGoal(IReadOnlyList<GoalItem> Items, string Primary, bool Exact = false);

public enum ApplyStatus { Applied, Rejected, NoAccess }

/// <param name="Changed">The layout may differ from the one before the call, even if it was rejected.</param>
/// <param name="Differences">Small things Windows did not accept. They never cause a rollback.</param>
public sealed record ApplyOutcome(ApplyStatus Status, bool Changed, DisplaySnapshot? After, IReadOnlyList<AppError> Differences);

/// <summary>Applies a layout with three strategies and checks what Windows really did.</summary>
public sealed class LayoutApplier(IDisplayApi api, IClock clock, FileLog? log)
{
    private const int Success = 0, AccessDenied = 5, InvalidParameter = 87;
    private const double RefreshTolerance = 0.1;

    private static readonly TimeSpan SettleTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SoftTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromMilliseconds(250);

    private enum Match { Full, SoftDifference, Wrong }

    public async Task<ApplyOutcome> ApplyAsync(LayoutGoal goal, string operation)
    {
        var changed = false;
        var modesKnown = goal.Items.All(i => i.Mode?.Signal is not null);
        foreach (var strategy in modesKnown ? new[] { "S1", "S2", "S3" } : ["S3"])
        {
            var code = strategy switch
            {
                "S1" => Call(strategy, Layout(goal), ApplyMode.Exact, operation, validate: true),
                "S2" => Call(strategy, Layout(goal), ApplyMode.AllowChanges, operation, validate: true),
                _ => TurnOn(goal, operation),
            };
            if (code == AccessDenied) return new(ApplyStatus.NoAccess, changed, null, []);
            if (code != Success) continue;

            changed = true;
            var (match, now) = await SettleAsync(goal);
            if (strategy == "S3" && match != Match.Wrong)
            {
                // Windows picked modes and positions. Now that sizes are known, set ours.
                Call("S3 modes", Layout(goal, now), ApplyMode.AllowChanges, operation, validate: false);
                (match, now) = await SettleAsync(goal);
            }
            LogCheck(goal, now, match, strategy, operation);
            if (match == Match.Wrong) continue;

            if (match == Match.SoftDifference && strategy != "S3")
            {
                Call(strategy + " correction", Layout(goal, now), ApplyMode.AllowChanges, operation, validate: false);
                (match, now) = await SettleAsync(goal);
                LogCheck(goal, now, match, strategy + " correction", operation);

                // The correction itself must not have broken the layout.
                if (match == Match.Wrong) continue;
            }

            // The layout is right by now, so nothing here may cause a rollback.
            try
            {
                RestoreColor(goal, now, operation);
                now = api.Read();
            }
            catch (Win32Exception e)
            {
                log?.Write(LogLevel.Warning, "color", "Colors could not be checked", new() { ["error"] = e.Message }, operation);
            }
            return new(ApplyStatus.Applied, true, now, Differences(goal, now));
        }
        return new(ApplyStatus.Rejected, changed, null, []);
    }

    /// <summary>Asks Windows about the exact layout without changing anything.</summary>
    public int Validate(LayoutGoal goal, bool allowChanges) =>
        api.Apply(Layout(goal), allowChanges ? ApplyMode.AllowChanges : ApplyMode.Exact, validateOnly: true);

    private int TurnOn(LayoutGoal goal, string operation)
    {
        var items = goal.Items.OrderByDescending(i => i.DevicePath == goal.Primary).Select(i => new LayoutItem(i.DevicePath, null)).ToList();
        var code = Call("S3", items, ApplyMode.Topology, operation, validate: false);
        return code is Success or AccessDenied ? code : Call("S3 without database", items, ApplyMode.TopologyWithoutDatabase, operation, validate: false);
    }

    private int Call(string strategy, IReadOnlyList<LayoutItem> items, ApplyMode mode, string operation, bool validate)
    {
        var data = new JsonObject
        {
            ["strategy"] = strategy,
            ["mode"] = mode.ToString(),
            ["layout"] = new JsonArray(items.Select(i => (JsonNode)new JsonObject
            {
                ["id"] = Redactor.DevicePath(i.DevicePath),
                ["mode"] = i.Mode is { } m ? $"{m.Width}x{m.Height} at {m.X},{m.Y}, {m.Refresh.Numerator}/{m.Refresh.Denominator}, {m.Rotation}" : null,
            }).ToArray()),
        };

        if (validate)
        {
            var check = api.Apply(items, mode, validateOnly: true);
            if (check != Success)
            {
                Result(check, "Windows would not accept the layout");
                return check;
            }
        }

        // On disk before the call, so that a crash leaves a trace.
        log?.Write(LogLevel.Info, "apply", "Applying layout", (JsonObject)data.DeepClone(), operation, flush: true);
        var started = clock.Now;
        var code = api.Apply(items, mode, validateOnly: false);
        data["milliseconds"] = (int)(clock.Now - started).TotalMilliseconds;
        Result(code, code == Success ? "Layout accepted" : "Layout rejected");
        return code;

        void Result(int result, string message)
        {
            data["result"] = result;
            data["resultText"] = result == Success ? "OK" : new Win32Exception(result).Message;
            var level = result == Success ? LogLevel.Info : result == InvalidParameter ? LogLevel.Error : LogLevel.Warning;
            log?.Write(level, "apply", message, data, operation);
        }
    }

    /// <summary>Final positions. A display without a saved mode uses the one Windows gave it.</summary>
    private static List<LayoutItem> Layout(LayoutGoal goal, DisplaySnapshot? now = null)
    {
        var modes = goal.Items.Select(i => (Item: i, Mode: i.Mode?.Signal is not null ? i.Mode : now?.Find(i.DevicePath)?.Mode))
            .Where(m => m.Mode is not null).ToList();
        var positions = goal.Exact
            ? modes.ToDictionary(m => m.Item.DevicePath, m => new PointI(m.Mode!.X, m.Mode.Y))
            : LayoutPlanner.Arrange(modes.Select(m => new LayoutRect(
                m.Item.DevicePath, m.Item.Canvas.X, m.Item.Canvas.Y, m.Mode!.Width, m.Mode.Height)).ToList(), goal.Primary);
        return modes
            .OrderByDescending(m => m.Item.DevicePath == goal.Primary)
            .Select(m => new LayoutItem(m.Item.DevicePath,
                m.Mode! with { X = positions[m.Item.DevicePath].X, Y = positions[m.Item.DevicePath].Y }))
            .ToList();
    }

    private async Task<(Match, DisplaySnapshot)> SettleAsync(LayoutGoal goal)
    {
        var started = clock.Now;
        while (true)
        {
            var waited = clock.Now - started;
            try
            {
                var now = api.Read();
                var match = Check(goal, now);
                if (match == Match.Full || waited >= (match == Match.Wrong ? SettleTimeout : SoftTimeout)) return (match, now);
            }
            catch (Win32Exception) when (waited < SettleTimeout)
            {
                // Reading can fail while Windows is switching.
            }
            await clock.Delay(CheckInterval).ConfigureAwait(false);
        }
    }

    private static Match Check(LayoutGoal goal, DisplaySnapshot now)
    {
        var active = now.Active.Select(d => d.DevicePath).ToHashSet();
        if (!active.SetEquals(goal.Items.Select(i => i.DevicePath)) || now.Find(goal.Primary) is not { IsPrimary: true })
            return Match.Wrong;

        return Layout(goal, now).All(i => SameMode(i.Mode!, now.Find(i.DevicePath)!.Mode!)) ? Match.Full : Match.SoftDifference;
    }

    public static bool SameMode(DisplayMode a, DisplayMode b) =>
        a.X == b.X && a.Y == b.Y && SameSignal(a, b);

    private static bool SameSignal(DisplayMode a, DisplayMode b) =>
        a.Width == b.Width && a.Height == b.Height && a.Rotation == b.Rotation && Math.Abs(a.Refresh.Hz - b.Refresh.Hz) <= RefreshTolerance;

    /// <summary>Restores HDR and color profiles, but only where they differ: every change flickers.</summary>
    private void RestoreColor(LayoutGoal goal, DisplaySnapshot now, string operation)
    {
        foreach (var item in goal.Items)
        {
            if (item.Hdr is { } hdr && now.Find(item.DevicePath)?.Hdr is { Supported: true } state && state.Enabled != hdr)
                Report("HDR", item, api.SetHdr(item.DevicePath, hdr), operation);

            if (item.Profiles is null || api.ReadColorProfiles(item.DevicePath) is not { } current) continue;
            if (item.Profiles.Sdr is { } sdr && sdr != current.Sdr)
                Report("SDR color profile", item, api.SetColorProfile(item.DevicePath, hdr: false, sdr), operation);
            if (item.Profiles.Hdr is { } hdrProfile && hdrProfile != current.Hdr)
                Report("HDR color profile", item, api.SetColorProfile(item.DevicePath, hdr: true, hdrProfile), operation);
        }
    }

    private void Report(string what, GoalItem item, int code, string operation)
    {
        if (code != Success)
            log?.Write(LogLevel.Warning, "color", $"{what} of {item.Name} could not be restored", new() { ["result"] = code }, operation);
    }

    private static List<AppError> Differences(LayoutGoal goal, DisplaySnapshot now)
    {
        var result = new List<AppError>();
        foreach (var item in goal.Items)
        {
            if (item.Mode is not { } wanted || now.Find(item.DevicePath)?.Mode is not { } got || SameSignal(wanted, got)) continue;
            var size = wanted.Width != got.Width || wanted.Height != got.Height;
            result.Add(new AppError("soft-difference", ErrorSeverity.Warning,
                size ? $"{item.Name} is on, but at {got.Width} x {got.Height}" : $"{item.Name} is on, but at {got.Refresh.Hz:0} Hz",
                size ? $"Windows did not accept {wanted.Width} x {wanted.Height}." : $"Windows did not accept {wanted.Refresh.Hz:0} Hz."));
        }
        return result;
    }

    private void LogCheck(LayoutGoal goal, DisplaySnapshot now, Match match, string strategy, string operation)
    {
        var data = DisplayLogData.From(now);
        data["strategy"] = strategy;
        data["match"] = match.ToString();
        data["wanted"] = new JsonArray(goal.Items.Select(i => (JsonNode)JsonValue.Create(Redactor.DevicePath(i.DevicePath))).ToArray());
        log?.Write(match == Match.Full ? LogLevel.Info : LogLevel.Warning, "verify", match switch
        {
            Match.Full => "Layout confirmed",
            Match.SoftDifference => "Layout applied with small differences",
            _ => "Wrong displays are active",
        }, data, operation);
    }
}
