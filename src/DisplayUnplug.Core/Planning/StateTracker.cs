using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Planning;

/// <summary>Keeps the remembered displays in step with what Windows reports. Pure functions.</summary>
public static class StateTracker
{
    /// <summary>Adds new displays, recognizes moved ones and copies positions the user changed in Windows.</summary>
    /// <param name="renamed">Old and new device paths of displays found on another port.</param>
    public static DisplayState Merge(DisplayState state, DisplaySnapshot now, out IReadOnlyDictionary<string, string> renamed)
    {
        // Earlier builds could remember a display without an identity.
        var known = state.Displays.Where(d => d.DevicePath.Length > 0).ToList();
        var moved = new Dictionary<string, string>();
        foreach (var display in now.Displays)
        {
            var index = known.FindIndex(k => k.DevicePath == display.DevicePath);
            if (index < 0)
            {
                index = FindMoved(known, display, now);
                if (index >= 0) moved[known[index].DevicePath] = display.DevicePath;
            }

            if (index >= 0)
            {
                known[index] = known[index] with
                {
                    DevicePath = display.DevicePath,
                    Edid = display.Edid ?? known[index].Edid,
                    Name = display.Name,
                    Connector = display.Connector,
                    DolbyVision = display.DolbyVision,
                };
            }
            else
            {
                known.Add(new KnownDisplay(display.DevicePath, display.Edid, display.Name, display.Connector,
                    NewPosition(display, known, now), DolbyVision: display.DolbyVision));
            }
        }

        renamed = moved;
        var primary = state.PreferredPrimary;
        if (primary is not null && moved.TryGetValue(primary, out var newPrimary)) primary = newPrimary;
        var applied = moved.Count == 0 ? state.LastApplied
            : state.LastApplied?.ToDictionary(p => moved.GetValueOrDefault(p.Key, p.Key), p => p.Value);
        var result = state with { Displays = known, PreferredPrimary = primary, LastApplied = applied };
        return moved.Count > 0 ? result : CopyUserPositions(result, now);
    }

    /// <summary>A disconnected display with the same model and serial number, only when there is no doubt.</summary>
    private static int FindMoved(List<KnownDisplay> known, DisplayInfo display, DisplaySnapshot now)
    {
        if (display.Edid is not { Serial: not null } edid) return -1;
        if (now.Displays.Count(d => d.Edid == edid) != 1) return -1;
        var candidates = known.Where(k => k.Edid == edid && !now.IsConnected(k.DevicePath)).ToList();
        return candidates.Count == 1 ? known.IndexOf(candidates[0]) : -1;
    }

    private static PointI NewPosition(DisplayInfo display, List<KnownDisplay> known, DisplaySnapshot now)
    {
        if (display.Mode is { } mode)
        {
            // Windows positions are relative to the primary display, the canvas is not.
            var anchor = now.Primary is { } p ? known.Find(k => k.DevicePath == p.DevicePath)?.Canvas ?? default : default;
            return new PointI(anchor.X + mode.X, anchor.Y + mode.Y);
        }
        var right = known.Select(k => (Edge: k.Canvas.X + k.Size.Width, k.Canvas.Y))
            .Concat(now.Active.Select(d => (d.Mode!.X + d.Mode.Width, d.Mode.Y)))
            .DefaultIfEmpty().MaxBy(e => e.Item1);
        return new PointI(right.Item1, right.Item2);
    }

    private static DisplayState CopyUserPositions(DisplayState state, DisplaySnapshot now)
    {
        var active = now.Active.ToList();
        if (now.Primary is not { } primary) return state;

        if (state.LastApplied is { } applied)
        {
            // Another set of displays means that Windows changed the layout, not that the user moved anything.
            if (applied.Count != active.Count || !active.All(d => applied.ContainsKey(d.DevicePath))) return state;
            var origin = applied[primary.DevicePath];
            if (active.All(d => new PointI(applied[d.DevicePath].X - origin.X, applied[d.DevicePath].Y - origin.Y) == new PointI(d.Mode!.X, d.Mode.Y)))
            {
                // Nothing moved, but another display may have been made primary.
                return origin == default ? state : state with { LastApplied = Positions(now), PreferredPrimary = primary.DevicePath };
            }
        }

        var anchor = state.Find(primary.DevicePath)!.Canvas;
        return state.Change(k => now.Find(k.DevicePath)?.Mode is { } m ? k with { Canvas = new(anchor.X + m.X, anchor.Y + m.Y) } : k)
            with { LastApplied = Positions(now), PreferredPrimary = primary.DevicePath };
    }

    public static IReadOnlyDictionary<string, PointI> Positions(DisplaySnapshot now) =>
        now.Active.ToDictionary(d => d.DevicePath, d => new PointI(d.Mode!.X, d.Mode.Y));

    /// <summary>Remembers the settings of active displays, so they can come back after hiding.</summary>
    public static DisplayState Capture(DisplayState state, DisplaySnapshot now) =>
        state.Change(k => now.Find(k.DevicePath) is { Mode: { } mode } display
            ? k with { LastSettings = new SavedSettings(mode, display.Hdr is { Supported: true } h ? h.Enabled : null) }
            : k);

    /// <summary>The goal that turns on exactly these displays with their own settings.</summary>
    /// <param name="useSaved">Displays whose current mode may be one Windows picked by itself.</param>
    public static LayoutGoal Goal(DisplayState state, DisplaySnapshot now, IEnumerable<string> active, string primary, IReadOnlySet<string>? useSaved = null) =>
        new(active.Select(path =>
        {
            var known = state.Find(path)!;
            var saved = known.LastSettings;
            var current = now.Find(path);
            if (current?.Mode is { } mode && (saved is null || useSaved?.Contains(path) != true))
                return new GoalItem(path, known.Name, known.Canvas, mode);
            return new GoalItem(path, known.Name, known.Canvas, saved?.Mode, saved?.Hdr);
        }).ToList(), primary);

    /// <summary>The layout exactly as it is now, for going back to it.</summary>
    public static LayoutGoal Exact(DisplaySnapshot now, DisplayState state)
    {
        var active = now.Active.ToList();
        return new LayoutGoal(active.Select(d => new GoalItem(d.DevicePath, d.Name, new(d.Mode!.X, d.Mode.Y), d.Mode,
            d.Hdr is { Supported: true } h ? h.Enabled : null)).ToList(),
            (now.Primary ?? active.FirstOrDefault())?.DevicePath ?? "", Exact: true);
    }
}
