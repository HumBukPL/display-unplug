using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;

namespace DisplayUnplug.Core.Tests;

/// <summary>Bad timing, failing disks and other things that happen on real computers.</summary>
public sealed class RobustnessTests : IDisposable
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private readonly Desk _desk = new();

    public void Dispose() => _desk.Dispose();

    [Fact]
    public async Task A_tv_is_missed_even_if_windows_shows_no_display_for_a_moment()
    {
        await _desk.OnlyTvAsync();
        // The TV is gone and the monitors are not on yet.
        _desk.Api.SetConnected(Desk.Tv, false);
        _desk.Api.SetActive(false, Desk.Left, Desk.Middle, Desk.Right);
        await _desk.Guard.NotifyAsync(systemCause: true);
        Assert.Empty(_desk.Active);
        _desk.Api.SetActive(true, Desk.Left, Desk.Middle, Desk.Right);
        await _desk.Guard.NotifyAsync(systemCause: true);

        _desk.Clock.Advance(20);
        _desk.Api.SetConnected(Desk.Tv, true);
        await _desk.Guard.NotifyAsync(systemCause: true);
        _desk.Clock.Advance(2);
        await Desk.Until(() => _desk.Active is [Desk.Tv]);
    }

    [Fact]
    public async Task A_read_that_fails_while_windows_is_switching_does_not_undo_the_change()
    {
        await _desk.StartAsync();
        _desk.Api.ReadsBeforeFailure = 1;
        _desk.Api.FailingReads = 3;
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        Assert.DoesNotContain(Desk.Tv, _desk.Active);
        Assert.Empty(_desk.Reports);
    }

    [Fact]
    public async Task A_color_problem_does_not_undo_the_change()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        // No capture, so that only the restoring part fails.
        _desk.Desktop.GameRunning = true;
        _desk.Api.SetHdr(Desk.Tv, false);
        _desk.Api.ColorFails = true;
        await _desk.Do(new DisplayAction.Activate(Desk.Tv));
        Assert.Contains(Desk.Tv, _desk.Active);
    }

    [Fact]
    public async Task A_color_problem_does_not_block_an_action()
    {
        await _desk.StartAsync();
        _desk.Api.ColorFails = true;
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        Assert.DoesNotContain(Desk.Tv, _desk.Active);
    }

    /// <summary>A folder in place of a file makes every save fail.</summary>
    private void BreakDisk()
    {
        foreach (var name in new[] { "displays.json", "configurations.json", "pending-rollback.json" })
            Directory.CreateDirectory(Path.Combine(_desk.Folder, name + ".tmp"));
    }

    [Fact]
    public async Task A_full_disk_does_not_skip_the_confirmation()
    {
        await _desk.StartAsync();
        BreakDisk();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        Assert.Equal([Desk.Tv], _desk.Active);
        Assert.NotNull(_desk.Coordinator.View.ConfirmUntil);
        Assert.Contains(_desk.Reports, r => r.Id == "save-failed");
    }

    [Fact]
    public async Task Rescue_works_with_a_full_disk()
    {
        await _desk.OnlyTvAsync();
        BreakDisk();
        await _desk.Do(new DisplayAction.ActivateAll());
        Assert.Equal(4, _desk.Active.Length);
    }

    [Fact]
    public async Task A_display_seen_for_the_first_time_during_a_change_does_not_block_the_app()
    {
        await _desk.StartAsync();
        await _desk.Coordinator.SaveConfigurationAsync();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        _desk.Api.Add("new", "New", "HDMI", 1920, 1080, 60, new(9840, 0));
        await _desk.Coordinator.RevertAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        await _desk.Do(new DisplayAction.ActivateAll()).WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.Equal(5, _desk.Active.Length);
    }

    [Fact]
    public async Task Going_back_works_when_only_an_unknown_display_is_left()
    {
        await _desk.OnlyTvAsync();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Middle));
        _desk.Api.SetConnected(Desk.Tv, false);
        _desk.Api.Add("new", "New", "HDMI", 1920, 1080, 60, new(9840, 0));
        await _desk.Coordinator.RevertAsync().WaitAsync(Limit, TestContext.Current.CancellationToken);
        Assert.NotEmpty(_desk.Active);
        Assert.True(_desk.Known(Desk.Tv).ActivatePending);
    }

    [Fact]
    public async Task A_failed_rescue_goes_back_to_the_layout_before_the_dark_one()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Right));
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        // The graphics card cannot run all displays at once.
        _desk.Api.Stubborn.Add(Desk.Right);
        await _desk.Do(new DisplayAction.ActivateAll());
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Tv], _desk.Active);
        Assert.Contains(_desk.Reports, r => r.Id == "gpu-limit");
    }

    [Fact]
    public async Task Rescue_works_when_no_display_is_active()
    {
        await _desk.StartAsync();
        _desk.Api.SetActive(false, Desk.Left, Desk.Middle, Desk.Right, Desk.Tv);
        await _desk.Do(new DisplayAction.ActivateAll());
        Assert.Equal(4, _desk.Active.Length);
        Assert.Equal(Desk.Middle, _desk.Primary);
    }

    [Fact]
    public async Task A_turned_off_guard_hides_nothing_when_a_wanted_display_connects()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Right));
        _desk.Api.SetConnected(Desk.Tv, false);
        await _desk.Do(new DisplayAction.Activate(Desk.Tv));
        _desk.Guard.Enabled = false;
        _desk.Api.SetActive(true, Desk.Right);
        _desk.Api.SetConnected(Desk.Tv, true);
        await _desk.Guard.NotifyAsync(systemCause: true);
        Assert.Contains(Desk.Tv, _desk.Active);
        Assert.Contains(Desk.Right, _desk.Active);
    }

    [Fact]
    public async Task A_failed_guard_read_is_repeated_without_bothering_the_user()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        _desk.Clock.Advance(3600);
        _desk.Api.SetActive(true, Desk.Tv);
        _desk.Api.FailingReads = 1;
        await _desk.Guard.NotifyAsync(systemCause: true);
        _desk.Clock.Advance(3);
        await Desk.Until(() => !_desk.Active.Contains(Desk.Tv));
        Assert.Empty(_desk.Reports);
    }

    [Fact]
    public async Task A_new_connection_is_checked_at_once_after_a_failed_correction()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        _desk.Clock.Advance(3600);
        foreach (var mode in Enum.GetValues<ApplyMode>()) _desk.Api.RejectedModes.Add(mode);
        _desk.Api.SetActive(true, Desk.Tv);
        await _desk.Guard.NotifyAsync(systemCause: true);
        Assert.Contains(Desk.Tv, _desk.Active);

        _desk.Api.RejectedModes.Clear();
        _desk.Api.SetConnected(Desk.Tv, false);
        await _desk.Guard.NotifyAsync(systemCause: true);
        _desk.Api.SetConnected(Desk.Tv, true);
        _desk.Api.SetActive(true, Desk.Tv);
        await _desk.Guard.NotifyAsync(systemCause: true);
        Assert.DoesNotContain(Desk.Tv, _desk.Active);
    }

    [Fact]
    public async Task Win_p_right_after_a_confirmation_is_respected()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        _desk.Clock.Advance(14);
        await _desk.Coordinator.KeepAsync();
        await Desk.Settle();
        _desk.Clock.Advance(1);
        await Desk.Settle();
        _desk.Api.SetActive(true, Desk.Left, Desk.Middle, Desk.Right);
        await _desk.Guard.NotifyAsync(systemCause: false);
        _desk.Clock.Advance(0.5);
        await Desk.Until(() => _desk.Accepted.Count > 0);
        Assert.Equal(4, _desk.Active.Length);
    }

    [Fact]
    public async Task A_primary_display_chosen_in_windows_is_remembered()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        _desk.Api.Move(Desk.Left, -1080 - 3440, -106);
        _desk.Api.Move(Desk.Middle, -3440, 0);
        _desk.Api.Move(Desk.Right, 0, 0);
        await _desk.Coordinator.RefreshAsync();
        Assert.Equal(Desk.Right, _desk.Coordinator.View.State.PreferredPrimary);
    }

    [Fact]
    public async Task A_configuration_brings_back_a_forgotten_display()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        await _desk.Coordinator.SaveConfigurationAsync();
        _desk.Api.SetConnected(Desk.Tv, false);
        await _desk.Coordinator.RefreshAsync();
        await _desk.Coordinator.ForgetAsync(Desk.Tv);
        await _desk.Do(new DisplayAction.Hide(Desk.Right));
        await _desk.Do(new DisplayAction.Apply(_desk.Coordinator.View.Configurations[0]));
        Assert.True(_desk.Known(Desk.Tv).Hidden);
    }

    [Fact]
    public async Task Undo_after_a_change_of_rules_does_not_undo_an_older_change()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Right));
        _desk.Api.SetConnected(Desk.Tv, false);
        await _desk.Do(new DisplayAction.Activate(Desk.Tv));
        await _desk.Coordinator.UndoAsync();
        Assert.Equal([Desk.Left, Desk.Middle], _desk.Active);
        Assert.False(_desk.Known(Desk.Tv).ActivatePending);
    }

    [Fact]
    public async Task Unlocking_checks_the_displays_even_if_the_lock_was_never_seen()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        _desk.Clock.Advance(3600);
        // Windows refuses every change on a locked screen.
        foreach (var mode in Enum.GetValues<ApplyMode>()) _desk.Api.RejectedModes.Add(mode);
        _desk.Api.SetActive(true, Desk.Tv);
        await _desk.Guard.NotifyAsync(systemCause: true);
        _desk.Api.RejectedModes.Clear();
        await _desk.Guard.PauseAsync(false);
        Assert.DoesNotContain(Desk.Tv, _desk.Active);
    }
}
