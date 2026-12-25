using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Guard;

/// <param name="Before">The last state the guard saw. Null right after the app started.</param>
/// <param name="SystemCause">Something other than the user may have changed the displays in the last 10 s.</param>
/// <param name="ConnectedSince">When each display was last connected.</param>
/// <param name="Corrections">Earlier corrections, newest last.</param>
/// <param name="Fallback">Hidden displays Windows turned on because nothing else was left.</param>
/// <param name="FallbackUsed">The user worked on the fallback displays.</param>
/// <param name="AskedAbout">Display the user was already asked about.</param>
/// <param name="AfterCrash">First check, and the last session did not end cleanly.</param>
/// <param name="Enforce">False when the guard is off: hide nothing, only turn on what the user asked for.</param>
public sealed record GuardInput(
    DisplayState State, DisplaySnapshot Now, DisplaySnapshot? Before, DateTimeOffset Time, bool SystemCause,
    IReadOnlyDictionary<string, DateTimeOffset> ConnectedSince,
    IReadOnlyList<GuardCorrection> Corrections,
    IReadOnlySet<string> Fallback, bool FallbackUsed,
    string? AskedAbout = null, bool AfterCrash = false, bool Enforce = true);

public sealed record GuardCorrection(string DevicePath, DateTimeOffset Time, bool SystemCause);

/// <param name="Goal">Null when the layout stays as it is.</param>
/// <param name="HiddenAgain">Displays the goal turns off.</param>
/// <param name="AcceptedByUser">Displays the user turned on outside the app. They stay on.</param>
/// <param name="AskAbout">A display that came back while the user works on others.</param>
/// <param name="CheckAgainIn">Set while a connection is not stable yet.</param>
public sealed record GuardDecision(
    DisplayState State, LayoutGoal? Goal, string Reason,
    IReadOnlyList<string> HiddenAgain, IReadOnlyList<string> AcceptedByUser,
    string? AskAbout = null, TimeSpan? CheckAgainIn = null);

/// <summary>Decides what to do after displays changed. Pure function.</summary>
public static class GuardPolicy
{
    public static readonly TimeSpan StableTime = TimeSpan.FromSeconds(2);
    public static readonly TimeSpan ShortAbsence = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(60);
    private const int MaxQuickCorrections = 3;

    public static GuardDecision Decide(GuardInput input)
    {
        var (state, now, before) = (input.State, input.Now, input.Before);

        // 1. Displays that should be on but vanished. Also when nothing is on: Windows may need a moment to turn on others.
        if (before is not null && input.Enforce)
        {
            state = state.Change(d => !d.Hidden && before.IsActive(d.DevicePath) && !now.IsConnected(d.DevicePath)
                ? d with { ActivatePending = true, LostAt = input.Time } : d);
        }

        if (!now.Active.Any() && !state.Displays.Any(d => d.ActivatePending && now.IsConnected(d.DevicePath)))
            return Nothing(state, "No active display");

        var hiddenOn = state.Displays.Where(d => input.Enforce && d.Hidden && now.IsActive(d.DevicePath)).Select(d => d.DevicePath).ToList();
        if (input.AfterCrash && hiddenOn.Count > 0 && now.Displays.All(d => d.IsActive))
            return Accept(state, hiddenOn, "Everything was on after a crash");

        // 2. Changes made by the user in Windows.
        var systemCause = IsSystemCause(input);
        if (!systemCause)
        {
            var turnedOn = hiddenOn.Where(p => !before!.IsActive(p)).ToList();
            var repeated = turnedOn.Any(p => input.Corrections.Any(c =>
                c.DevicePath == p && !c.SystemCause && input.Time - c.Time <= RepeatWindow));
            if (turnedOn.Count >= 2 || repeated) return Accept(state, hiddenOn, "Turned on by the user");
        }

        // 3. Windows remembers a layout for each set of connected displays. A new display can bring back one that turns on
        // hidden displays and turns off the right ones. Those are still connected, so they count as back at once.
        if (systemCause && hiddenOn.Count > 0)
        {
            state = state.Change(d => !d.Hidden && !d.ActivatePending && before?.IsActive(d.DevicePath) == true
                && now.IsConnected(d.DevicePath) && !now.IsActive(d.DevicePath)
                    ? d with { ActivatePending = true, LostAt = input.Time } : d);
        }

        // 4. Displays that should be on and are back.
        var returned = state.Displays.Where(d => d.ActivatePending && now.IsConnected(d.DevicePath)).ToList();
        if (returned.Count > 0) return DecideReturn(input, state, returned, hiddenOn, systemCause);

        // 5. Hidden displays that turned on.
        if (hiddenOn.Count == 0) return Nothing(state, "Nothing to correct");
        var allowed = now.Active.Select(d => d.DevicePath).Except(hiddenOn).ToList();
        if (allowed.Count == 0) return Nothing(state, "Hiding would leave no picture");
        return Hide(input, state, allowed, hiddenOn, systemCause, "Hidden display turned on");
    }

    /// <summary>A different set of connected displays is always a system cause.</summary>
    private static bool IsSystemCause(GuardInput input) => input.SystemCause || input.Before is null
        || !input.Before.Displays.Select(d => d.DevicePath).ToHashSet().SetEquals(input.Now.Displays.Select(d => d.DevicePath));

    private static GuardDecision DecideReturn(
        GuardInput input, DisplayState state, List<KnownDisplay> returned, List<string> hiddenOn, bool systemCause)
    {
        var now = input.Now;
        var fallback = input.Fallback.Where(now.IsConnected).ToList();

        // Displays announce themselves several times. Until that ends, keep the displays in use.
        var wait = returned
            .Where(d => d.LostAt is not null)
            .Select(d => StableTime - (input.Time - input.ConnectedSince.GetValueOrDefault(d.DevicePath)))
            .Append(systemCause ? UnstableTime(input, hiddenOn) : TimeSpan.Zero).Max();
        if (wait > TimeSpan.Zero)
        {
            var intruders = hiddenOn.Except(input.Fallback).ToList();
            var rest = now.Active.Select(d => d.DevicePath).Except(intruders).ToList();
            var waiting = intruders.Count > 0 && rest.Count > 0
                ? Hide(input, state, rest, intruders, systemCause, "Hidden display turned on")
                : Nothing(state, "Waiting for a stable connection");
            return waiting with { CheckAgainIn = wait };
        }

        var away = returned.Where(d => d.LostAt is { } lost && Absence(input, d.DevicePath, lost) > ShortAbsence).ToList();
        if (away.Count > 0 && input.FallbackUsed && fallback.Count > 0)
        {
            // The user may be working on the fallback displays: keep them and ask.
            var intruders = hiddenOn.Except(fallback).ToList();
            var active = now.Active.Select(d => d.DevicePath).ToList();
            var wentDark = !fallback.Any(now.IsActive);
            var keep = wentDark ? fallback : active.Except(intruders).ToList();
            var ask = away[0].DevicePath == input.AskedAbout ? null : away[0].DevicePath;
            var decision = wentDark || intruders.Count > 0
                ? Correct(input, state, keep, intruders, "Keeping the displays in use")
                : Nothing(state, "Asking before switching back");
            return decision with { AskAbout = ask };
        }

        var paths = returned.Select(d => d.DevicePath).ToHashSet();
        var restored = state.Change(d => paths.Contains(d.DevicePath) ? d with { ActivatePending = false, LostAt = null } : d);
        var wanted = now.Active.Select(d => d.DevicePath).Except(hiddenOn).Union(paths).ToList();
        return Correct(input, restored, wanted, hiddenOn, "Display is back", useSaved: paths);
    }

    private static TimeSpan Absence(GuardInput input, string path, DateTimeOffset lost) =>
        input.ConnectedSince.GetValueOrDefault(path, input.Time) - lost;

    private static GuardDecision Hide(
        GuardInput input, DisplayState state, List<string> keep, List<string> hide, bool systemCause, string reason)
    {
        if (systemCause && UnstableTime(input, hide) is var wait && wait > TimeSpan.Zero)
            return Nothing(state, "Connection is unstable") with { CheckAgainIn = wait };
        return Correct(input, state, keep, hide, reason);
    }

    /// <summary>A display that keeps reconnecting is hidden once its connection has calmed down.</summary>
    private static TimeSpan UnstableTime(GuardInput input, List<string> hide) => hide
        .Where(p => input.Corrections.Count(c => c.DevicePath == p && input.Time - c.Time <= RepeatWindow) >= MaxQuickCorrections)
        .Select(p => StableTime - (input.Time - input.ConnectedSince.GetValueOrDefault(p)))
        .DefaultIfEmpty(TimeSpan.Zero).Max();

    private static GuardDecision Correct(GuardInput input, DisplayState state, List<string> active, List<string> hide,
        string reason, IReadOnlySet<string>? useSaved = null)
    {
        var current = input.Now.Primary?.DevicePath;
        var primary = state.PreferredPrimary is { } p && active.Contains(p) ? p
            : current is not null && active.Contains(current) ? current
            : active[0];
        var same = active.ToHashSet().SetEquals(input.Now.Active.Select(d => d.DevicePath)) && primary == current;
        if (same) return Nothing(state, reason);

        var goal = StateTracker.Goal(state, input.Now, active, primary, useSaved);

        // Windows may also have changed the mode, e.g. to 60 Hz. Go back to the one used before.
        if (IsSystemCause(input))
            goal = goal with { Items = goal.Items.Select(i => input.Before?.Find(i.DevicePath)?.Mode is { } mode ? i with { Mode = mode } : i).ToList() };
        return new(state, goal, reason, hide, []);
    }

    private static GuardDecision Accept(DisplayState state, List<string> displays, string reason) =>
        new(state.Change(d => d with
        {
            Hidden = d.Hidden && !displays.Contains(d.DevicePath),
            ActivatePending = false,
            LostAt = null,
        }), null, reason, [], displays);

    private static GuardDecision Nothing(DisplayState state, string reason) => new(state, null, reason, [], []);
}
