using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;

namespace DisplayUnplug.Core.Tests;

public class LayoutPlannerTests
{
    [Fact]
    public void A_valid_layout_is_not_changed()
    {
        var result = LayoutPlanner.Arrange([new("a", -1080, -106, 1080, 1920), new("b", 0, 0, 3440, 1440), new("c", 3440, 0, 2560, 1440)], "b");
        Assert.Equal(new PointI(-1080, -106), result["a"]);
        Assert.Equal(new PointI(3440, 0), result["c"]);
    }

    [Fact]
    public void A_gap_is_closed_and_the_primary_moves_to_the_origin()
    {
        var result = LayoutPlanner.Arrange([new("tv", 0, 0, 3840, 2160), new("right", 4920, 274, 2560, 1440), new("far", 7480, 0, 1000, 1000)], "right");
        Assert.Equal(new PointI(0, 0), result["right"]);
        Assert.Equal(new PointI(-3840, -274), result["tv"]);
        Assert.Equal(new PointI(2560, -274), result["far"]);
    }

    [Fact]
    public void Random_layouts_are_always_valid()
    {
        var random = new Random(1);
        for (var round = 0; round < 3000; round++)
        {
            var displays = Enumerable.Range(0, random.Next(1, 7)).Select(i => new LayoutRect($"d{i}",
                random.Next(-6000, 6000), random.Next(-3000, 3000), random.Next(4, 20) * 200, random.Next(4, 20) * 200)).ToList();
            var first = LayoutPlanner.Arrange(displays, "d0");
            var placed = displays.Select(d => d with { X = first[d.Id].X, Y = first[d.Id].Y }).ToList();

            Assert.Equal(new PointI(0, 0), first["d0"]);
            Assert.All(placed, a => Assert.DoesNotContain(placed, b => a.Id != b.Id && a.Overlaps(b)));
            AssertConnected(placed);
            Assert.Equal(first, LayoutPlanner.Arrange(displays, "d0"));
            Assert.Equal(first, LayoutPlanner.Arrange(placed, "d0"));
        }
    }

    [Fact]
    public void A_row_keeps_its_order_whatever_is_hidden()
    {
        var random = new Random(2);
        for (var round = 0; round < 500; round++)
        {
            var x = 0;
            var row = new List<LayoutRect>();
            for (var i = 0; i < 6; i++)
            {
                row.Add(new LayoutRect($"d{i}", x, random.Next(-300, 300), random.Next(5, 20) * 200, random.Next(5, 12) * 200));
                x = row[^1].Right;
            }
            var visible = row.Where(_ => random.Next(2) == 0).DefaultIfEmpty(row[0]).ToList();
            var result = LayoutPlanner.Arrange(visible, visible[random.Next(visible.Count)].Id);
            Assert.Equal(visible.Select(d => d.Id), visible.OrderBy(d => result[d.Id].X).Select(d => d.Id));
        }
    }

    private static void AssertConnected(List<LayoutRect> placed)
    {
        var reached = new HashSet<LayoutRect> { placed[0] };
        while (placed.Find(p => !reached.Contains(p) && reached.Any(p.Touches)) is { } next) reached.Add(next);
        Assert.Equal(placed.Count, reached.Count);
    }
}
