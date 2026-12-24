using DisplayUnplug.Core.Displays;

namespace DisplayUnplug.Core.Planning;

public sealed record LayoutRect(string Id, int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;

    internal bool Overlaps(LayoutRect other) =>
        X < other.Right && other.X < Right && Y < other.Bottom && other.Y < Bottom;

    internal bool Touches(LayoutRect other) =>
        !Overlaps(other) && X <= other.Right && other.X <= Right && Y <= other.Bottom && other.Y <= Bottom;

    internal long DistanceTo(LayoutRect other)
    {
        long dx = Math.Max(0, Math.Max(other.X - Right, X - other.Right));
        long dy = Math.Max(0, Math.Max(other.Y - Bottom, Y - other.Bottom));
        return dx * dx + dy * dy;
    }
}

/// <summary>Turns canvas positions into a layout Windows accepts: no gaps, no overlaps, primary at (0,0).</summary>
public static class LayoutPlanner
{
    private const long OrderPenalty = 1L << 50;

    public static IReadOnlyDictionary<string, PointI> Arrange(IReadOnlyList<LayoutRect> displays, string primary)
    {
        var start = displays.Single(d => d.Id == primary);
        var placed = new List<(LayoutRect Wanted, LayoutRect Now)> { (start, start) };
        var remaining = displays.Where(d => d.Id != primary).ToList();

        while (remaining.Count > 0)
        {
            var next = remaining
                .OrderBy(r => placed.Min(p => r.DistanceTo(p.Now)))
                .ThenBy(r => r.X).ThenBy(r => r.Y).ThenBy(r => r.Id, StringComparer.Ordinal)
                .First();
            remaining.Remove(next);
            placed.Add((next, Place(next, placed)));
        }

        return placed.ToDictionary(p => p.Now.Id, p => new PointI(p.Now.X - start.X, p.Now.Y - start.Y));
    }

    private static LayoutRect Place(LayoutRect wanted, List<(LayoutRect Wanted, LayoutRect Now)> placed)
    {
        bool Fits(LayoutRect r) => !placed.Any(p => r.Overlaps(p.Now));
        if (Fits(wanted) && placed.Any(p => wanted.Touches(p.Now))) return wanted;

        // Try every side of every placed display and take the smallest move that keeps the order.
        return placed
            .SelectMany(p => Sides(wanted, p.Now))
            .Where(Fits)
            .OrderBy(c => Cost(c, wanted, placed))
            .ThenBy(c => c.X).ThenBy(c => c.Y)
            .First();
    }

    private static IEnumerable<LayoutRect> Sides(LayoutRect r, LayoutRect next)
    {
        // Share at least half of the shorter edge, so the mouse can cross.
        var minY = Math.Min(r.Height, next.Height) / 2;
        var minX = Math.Min(r.Width, next.Width) / 2;
        var y = Math.Clamp(r.Y, next.Y - r.Height + minY, next.Bottom - minY);
        var x = Math.Clamp(r.X, next.X - r.Width + minX, next.Right - minX);
        yield return r with { X = next.X - r.Width, Y = y };
        yield return r with { X = next.Right, Y = y };
        yield return r with { X = x, Y = next.Y - r.Height };
        yield return r with { X = x, Y = next.Bottom };
    }

    private static long Cost(LayoutRect candidate, LayoutRect wanted, List<(LayoutRect Wanted, LayoutRect Now)> placed)
    {
        long dx = candidate.X - wanted.X, dy = candidate.Y - wanted.Y;
        var cost = dx * dx + dy * dy;
        foreach (var (before, now) in placed)
        {
            if (Flipped(wanted.X, wanted.Right, before.X, before.Right, candidate.X + candidate.Right, now.X + now.Right)) cost += OrderPenalty;
            if (Flipped(wanted.Y, wanted.Bottom, before.Y, before.Bottom, candidate.Y + candidate.Bottom, now.Y + now.Bottom)) cost += OrderPenalty;
        }
        return cost;
    }

    /// <summary>True when two displays that were fully side by side on an axis would swap places.</summary>
    private static bool Flipped(int start, int end, int otherStart, int otherEnd, int center, int otherCenter) =>
        (end <= otherStart && center > otherCenter) || (start >= otherEnd && center < otherCenter);
}
