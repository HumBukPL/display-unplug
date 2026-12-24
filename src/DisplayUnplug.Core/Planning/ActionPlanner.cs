using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Planning;

public abstract record DisplayAction
{
    public sealed record Hide(string DevicePath) : DisplayAction;
    public sealed record Activate(string DevicePath) : DisplayAction;
    public sealed record HideAllExcept(string DevicePath) : DisplayAction;
    public sealed record ActivateAll : DisplayAction;
    public sealed record SetPrimary(string DevicePath) : DisplayAction;
    /// <summary>Hides displays the user turned on outside the app.</summary>
    public sealed record HideAgain(IReadOnlyList<string> DevicePaths) : DisplayAction;

    /// <summary>Goes back to a display that returned after a longer absence.</summary>
    public sealed record SwitchBack : DisplayAction;

    /// <summary>Keeps the displays that are on now instead of switching back.</summary>
    public sealed record StayHere : DisplayAction;

    public sealed record Apply(Configuration Configuration) : DisplayAction;
}

/// <param name="Goal">Null when Windows does not have to change anything.</param>
/// <param name="Refusal">Set when the action cannot be done at all.</param>
public sealed record ActionPlan(DisplayState State, LayoutGoal? Goal, bool NeedsConfirmation, AppError? Refusal = null, AppError? Notice = null);

/// <summary>What each action means for the rules and the layout. Pure function.</summary>
public static class ActionPlanner
{
    public static ActionPlan Plan(DisplayAction action, DisplayState state, DisplaySnapshot now)
    {
        var active = now.Active.Select(d => d.DevicePath).ToList();
        var primary = now.Primary?.DevicePath ?? active.FirstOrDefault() ?? state.PreferredPrimary ?? "";
        switch (action)
        {
            case DisplayAction.Hide(var path):
            {
                if (active.Count == 1 && active[0] == path)
                    return Refuse(state, "last-display", "This display must stay on", "At least one display must stay active.");
                var rules = state.Change(path, d => d with { Hidden = true, ActivatePending = false, LostAt = null });
                if (!active.Remove(path)) return new(rules, null, false);
                var hidesPrimary = path == primary;
                return Create(rules, now, active, hidesPrimary ? Nearest(state, path, active) : primary, confirm: hidesPrimary, setsPrimary: hidesPrimary);
            }

            case DisplayAction.Activate(var path):
            {
                var name = state.Find(path)?.Name ?? "Display";
                if (!now.IsConnected(path))
                {
                    return new(state.Change(path, d => d with { Hidden = false, ActivatePending = true, LostAt = null }),
                        null, false, Notice: AppError.WaitingFor(name));
                }
                var rules = state.Change(path, d => d with { Hidden = false, ActivatePending = false, LostAt = null });
                return Create(rules, now, active.Append(path).Distinct(), primary, confirm: false);
            }

            case DisplayAction.HideAllExcept(var path):
            {
                if (!now.IsConnected(path))
                    return Refuse(state, "not-connected", $"{state.Find(path)?.Name} is not connected", "Connect it and try again.");
                var rules = state.Change(d => d with { Hidden = d.DevicePath != path, ActivatePending = false, LostAt = null });
                return Create(rules, now, [path], path, confirm: true, setsPrimary: true);
            }

            case DisplayAction.ActivateAll:
                return Create(ClearRules(state), now, now.Displays.Select(d => d.DevicePath), primary, confirm: false);

            case DisplayAction.SetPrimary(var path):
                return now.IsActive(path)
                    ? Create(state, now, active, path, confirm: false, setsPrimary: true)
                    : Refuse(state, "not-active", "This display is not active", "Activate it first.");

            case DisplayAction.HideAgain(var paths):
            {
                var rest = active.Except(paths).ToList();
                if (rest.Count == 0) return Refuse(state, "last-display", "These displays must stay on", "At least one display must stay active.");
                var rules = state.Change(d => paths.Contains(d.DevicePath) ? d with { Hidden = true, ActivatePending = false, LostAt = null } : d);
                var hidesPrimary = paths.Contains(primary);
                return Create(rules, now, rest, hidesPrimary ? Nearest(state, primary, rest) : primary, confirm: hidesPrimary, setsPrimary: hidesPrimary);
            }

            case DisplayAction.SwitchBack:
            {
                var back = state.Displays.Where(d => !d.Hidden && now.IsConnected(d.DevicePath)
                    && (d.ActivatePending || now.IsActive(d.DevicePath))).Select(d => d.DevicePath).ToList();
                if (back.Count == 0) return Refuse(state, "not-connected", "The display is no longer connected", "Nothing was changed.");
                var rules = state.Change(d => back.Contains(d.DevicePath) ? d with { ActivatePending = false, LostAt = null } : d);
                var target = state.PreferredPrimary is { } p && back.Contains(p) ? p : back[0];
                return Create(rules, now, back, target, confirm: true, useSaved: back.ToHashSet());
            }

            case DisplayAction.StayHere:
                return new(state.Change(d => d with
                {
                    Hidden = d.Hidden && !now.IsActive(d.DevicePath),
                    ActivatePending = false,
                    LostAt = null,
                }) with { PreferredPrimary = primary }, null, false);

            case DisplayAction.Apply(var configuration):
                return PlanConfiguration(configuration, state, now, active);

            default:
                throw new ArgumentOutOfRangeException(nameof(action));
        }
    }

    public static DisplayState ClearRules(DisplayState state) =>
        state.Change(d => d with { Hidden = false, ActivatePending = false, LostAt = null });

    private static ActionPlan PlanConfiguration(Configuration configuration, DisplayState state, DisplaySnapshot now, List<string> active)
    {
        var wanted = configuration.Displays.ToDictionary(d => d.DevicePath);
        var present = configuration.Displays.Where(d => d.Active && now.IsConnected(d.DevicePath)).ToList();
        if (present.Count == 0)
        {
            return Refuse(state, "configuration-missing", $"\"{configuration.Name}\" cannot be applied",
                "None of its active displays is connected. Nothing was changed.");
        }

        // A display the user removed from the list is known again.
        state = state with
        {
            Displays = [.. state.Displays, .. configuration.Displays.Where(d => state.Find(d.DevicePath) is null)
                .Select(d => new KnownDisplay(d.DevicePath, null, d.Name, "", d.Canvas))],
        };
        var rules = state.Change(d => !wanted.TryGetValue(d.DevicePath, out var c) ? d : d with
        {
            Hidden = !c.Active,
            ActivatePending = c.Active && !now.IsConnected(d.DevicePath),
            LostAt = null,
            Canvas = c.Canvas,
            LastSettings = c.Settings ?? d.LastSettings,
        });

        // Displays the configuration does not know stay as they are.
        var target = present.Select(d => d.DevicePath).Concat(active.Where(p => !wanted.ContainsKey(p))).ToList();
        var primary = target.Contains(configuration.Primary) ? configuration.Primary : Nearest(rules, configuration.Primary, target);
        var plan = Create(rules, now, target, primary, confirm: active.Any(p => !target.Contains(p)), setsPrimary: true,
            useSaved: present.Select(d => d.DevicePath).ToHashSet());

        var missing = configuration.Displays.Where(d => d.Active && !now.IsConnected(d.DevicePath)).Select(d => d.Name).ToList();
        return missing.Count == 0 ? plan : plan with { Notice = AppError.WaitingFor(string.Join(", ", missing)) };
    }

    private static ActionPlan Create(DisplayState state, DisplaySnapshot now, IEnumerable<string> active, string primary,
        bool confirm, bool setsPrimary = false, IReadOnlySet<string>? useSaved = null)
    {
        var target = active.ToList();
        if (target.Count == 0) return Refuse(state, "no-display", "No display is connected", "Check the cables and try again.");
        if (!target.Contains(primary)) primary = target[0];
        if (setsPrimary) state = state with { PreferredPrimary = primary };
        var goal = StateTracker.Goal(state, now, target, primary, useSaved);

        // An active display may still be switched off, so a new primary is a risk only if it was not on before.
        var risky = now.Active.Any() && (confirm || !now.IsActive(primary));
        return IsAlreadyDone(goal, now) ? new(state, null, false) : new(state, goal, risky);
    }

    internal static bool IsAlreadyDone(LayoutGoal goal, DisplaySnapshot now)
    {
        if (now.Primary?.DevicePath != goal.Primary || now.Active.Count() != goal.Items.Count) return false;
        if (goal.Items.Any(i => !now.IsActive(i.DevicePath) || i.Mode is null)) return false;
        var positions = goal.Exact ? goal.Items.ToDictionary(i => i.DevicePath, i => new PointI(i.Mode!.X, i.Mode.Y)) : LayoutPlanner.Arrange(goal.Items.Select(i =>
            new LayoutRect(i.DevicePath, i.Canvas.X, i.Canvas.Y, i.Mode!.Width, i.Mode.Height)).ToList(), goal.Primary);
        return goal.Items.All(i => now.Find(i.DevicePath) is { Mode: { } mode } display
            && LayoutApplier.SameMode(i.Mode! with { X = positions[i.DevicePath].X, Y = positions[i.DevicePath].Y }, mode)
            && (i.Hdr is null || display.Hdr is not { Supported: true } hdr || hdr.Enabled == i.Hdr));
    }

    /// <summary>The closest candidate on the canvas, measured between centers.</summary>
    public static string Nearest(DisplayState state, string from, IReadOnlyList<string> candidates)
    {
        static (long X, long Y) Center(KnownDisplay d) => (d.Canvas.X + d.Size.Width / 2, d.Canvas.Y + d.Size.Height / 2);
        if (state.Find(from) is not { } origin) return candidates[0];
        var (x, y) = Center(origin);
        return candidates.MinBy(c => Center(state.Find(c)!) is var (cx, cy) ? (cx - x) * (cx - x) + (cy - y) * (cy - y) : 0)!;
    }

    private static ActionPlan Refuse(DisplayState state, string id, string title, string text) =>
        new(state, null, false, new AppError(id, ErrorSeverity.Warning, title, text));
}
