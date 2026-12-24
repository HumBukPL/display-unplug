using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;

namespace DisplayUnplug.Core.Tests;

public class ApplyTests
{
    private static async Task<(ApplyOutcome Outcome, Desk Desk)> HideMiddle(Action<Desk> prepare)
    {
        var desk = new Desk();
        prepare(desk);
        var now = desk.Api.Read();
        var state = StateTracker.Merge(Storage.DisplayState.Empty, now, out _);
        var goal = StateTracker.Goal(state, now, [Desk.Left, Desk.Right], Desk.Left);
        var outcome = await new LayoutApplier(desk.Api, desk.Clock, null).ApplyAsync(goal, "test");
        desk.Dispose();
        return (outcome, desk);
    }

    [Fact]
    public async Task Exact_layout_needs_one_call_without_a_gap()
    {
        var (outcome, desk) = await HideMiddle(_ => { });
        Assert.Equal(ApplyStatus.Applied, outcome.Status);
        var call = Assert.Single(desk.Api.Calls);
        Assert.Equal(ApplyMode.Exact, call.Mode);
        Assert.Equal(1080, call.Items.Single(i => i.DevicePath == Desk.Right).Mode!.X);
    }

    [Fact]
    public async Task Rejected_validation_moves_to_the_next_strategy()
    {
        var (outcome, desk) = await HideMiddle(d => d.Api.RejectedModes.Add(ApplyMode.Exact));
        Assert.Equal(ApplyStatus.Applied, outcome.Status);
        Assert.Equal([ApplyMode.AllowChanges], desk.Api.Calls.Select(c => c.Mode));
    }

    [Fact]
    public async Task Topology_is_the_last_resort_also_without_a_database_entry()
    {
        var (outcome, desk) = await HideMiddle(d =>
        {
            d.Api.RejectedModes.UnionWith([ApplyMode.Exact, ApplyMode.AllowChanges, ApplyMode.Topology]);
        });
        Assert.Equal(ApplyStatus.Applied, outcome.Status);
        Assert.Equal([Desk.Left, Desk.Right], desk.Active);
    }

    [Fact]
    public async Task Failure_is_reported_only_after_every_strategy()
    {
        var (outcome, desk) = await HideMiddle(d => d.Api.RejectedModes.UnionWith(Enum.GetValues<ApplyMode>()));
        Assert.Equal(ApplyStatus.Rejected, outcome.Status);
        Assert.False(outcome.Changed);
        Assert.Equal(4, desk.Active.Length);
    }

    [Theory]
    [InlineData(1, 0, 0)]    // one pixel
    [InlineData(0, 3, 0)]    // 0.003 Hz
    [InlineData(0, 60000, 1)] // a much lower refresh rate, worth a warning
    public async Task A_small_difference_never_causes_a_rollback(int pixels, int milliHertz, int warnings)
    {
        var (outcome, desk) = await HideMiddle(d => d.Api.Adjust = (path, mode) => path != Desk.Right ? mode : mode with
        {
            X = mode.X + pixels,
            Refresh = new(mode.Refresh.Numerator - (uint)milliHertz, 1000),
        });
        Assert.Equal(ApplyStatus.Applied, outcome.Status);
        Assert.Equal([Desk.Left, Desk.Right], desk.Active);
        Assert.Equal(warnings, outcome.Differences.Count);
    }

    [Fact]
    public async Task Late_results_are_waited_for()
    {
        var (outcome, desk) = await HideMiddle(d => d.Api.LateReads = 30);
        Assert.Equal(ApplyStatus.Applied, outcome.Status);
        Assert.Single(desk.Api.Calls);
    }

    [Fact]
    public async Task Wrong_displays_mean_failure()
    {
        var (outcome, _) = await HideMiddle(d => d.Api.Stubborn.Add(Desk.Right));
        Assert.Equal(ApplyStatus.Rejected, outcome.Status);
        Assert.True(outcome.Changed);
    }
}
