using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;

namespace DisplayUnplug.Core.Tests;

public sealed class GuardTests : IDisposable
{
    private readonly Desk _desk = new();

    public void Dispose() => _desk.Dispose();

    private async Task HideTvAsync()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        _desk.Clock.Advance(3600);
    }

    private Task SystemEvent() => _desk.Guard.NotifyAsync(systemCause: true);

    /// <summary>A change without a device event, like Win+P or Windows Settings.</summary>
    private async Task UserEvent()
    {
        await _desk.Guard.NotifyAsync(systemCause: false);
        _desk.Clock.Advance(0.5);
    }

    [Fact]
    public async Task A_hidden_tv_that_reconnects_is_hidden_at_once()
    {
        await HideTvAsync();
        _desk.Api.SetConnected(Desk.Tv, false);
        await SystemEvent();
        _desk.Api.SetConnected(Desk.Tv, true);
        _desk.Api.SetActive(true, Desk.Tv);
        await SystemEvent();
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Right], _desk.Active);
        Assert.Equal([Desk.Tv], _desk.HiddenAgain);
        Assert.Equal(Desk.Middle, _desk.Primary);
    }

    [Fact]
    public async Task An_unstable_connection_is_hidden_after_it_calms_down()
    {
        await HideTvAsync();
        async Task Reconnect()
        {
            _desk.Api.SetConnected(Desk.Tv, false);
            await SystemEvent();
            _desk.Api.SetConnected(Desk.Tv, true);
            _desk.Api.SetActive(true, Desk.Tv);
            await SystemEvent();
        }
        for (var i = 0; i < 3; i++) await Reconnect();
        Assert.DoesNotContain(Desk.Tv, _desk.Active);
        await Reconnect();
        Assert.Contains(Desk.Tv, _desk.Active);
        _desk.Clock.Advance(2);
        await Desk.Until(() => !_desk.Active.Contains(Desk.Tv));
        Assert.Single(_desk.HiddenAgain);
    }

    [Fact]
    public async Task One_display_turned_on_in_settings_is_hidden_once_and_then_accepted()
    {
        await HideTvAsync();
        _desk.Api.SetActive(true, Desk.Tv);
        await UserEvent();
        await Desk.Until(() => _desk.HiddenAgain.Count > 0);
        Assert.DoesNotContain(Desk.Tv, _desk.Active);
        _desk.Clock.Advance(20);
        _desk.Api.SetActive(true, Desk.Tv);
        await UserEvent();
        await Desk.Until(() => _desk.Accepted.Count > 0);
        Assert.Contains(Desk.Tv, _desk.Active);
        Assert.False(_desk.Known(Desk.Tv).Hidden);
    }

    [Fact]
    public async Task Win_p_extend_always_brings_the_picture_back()
    {
        await _desk.OnlyTvAsync();
        _desk.Api.SetActive(true, Desk.Left, Desk.Middle, Desk.Right);
        await UserEvent();
        await Desk.Until(() => _desk.Accepted.Count == 3);
        Assert.Equal(4, _desk.Active.Length);

        await _desk.Coordinator.MarkCleanExitAsync();
        _desk.Start();
        await _desk.StartAsync();
        Assert.Equal(4, _desk.Active.Length);
    }

    [Fact]
    public async Task Monitors_stay_on_while_the_only_tv_is_gone_and_a_short_absence_is_undone()
    {
        await _desk.OnlyTvAsync();
        _desk.Api.SetConnected(Desk.Tv, false);
        await SystemEvent();
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Right], _desk.Active);
        Assert.Empty(_desk.HiddenAgain);

        _desk.Clock.Advance(60);
        _desk.Desktop.LastInput = _desk.Clock.Now;
        _desk.Api.SetConnected(Desk.Tv, true);
        await SystemEvent();
        Assert.DoesNotContain(Desk.Tv, _desk.Active);
        _desk.Clock.Advance(2);
        await Desk.Until(() => _desk.Active is [Desk.Tv]);
        Assert.Equal(Desk.Tv, _desk.Primary);
        Assert.Empty(_desk.Asked);
    }

    private async Task WorkOnMonitorsAsync()
    {
        await _desk.OnlyTvAsync();
        _desk.Api.SetConnected(Desk.Tv, false);
        await SystemEvent();
        _desk.Desktop.LastInput = _desk.Clock.Now.AddSeconds(60);
        _desk.Clock.Advance(60);
        await Desk.Settle();
        _desk.Clock.Advance(300);
        await Desk.Settle();
    }

    [Fact]
    public async Task After_longer_work_on_the_monitors_the_user_is_asked()
    {
        await WorkOnMonitorsAsync();
        _desk.Api.SetConnected(Desk.Tv, true);
        await SystemEvent();
        _desk.Clock.Advance(2);
        await Desk.Until(() => _desk.Asked.Count > 0);
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Right], _desk.Active);
        Assert.True(_desk.Known(Desk.Middle).Hidden);

        // More events do not ask again.
        await SystemEvent();
        Assert.Equal([Desk.Tv], _desk.Asked);

        await _desk.Do(new DisplayAction.SwitchBack());
        Assert.Equal([Desk.Tv], _desk.Active);
        Assert.NotNull(_desk.Coordinator.View.ConfirmUntil);
    }

    [Fact]
    public async Task Stay_here_keeps_the_monitors_for_good()
    {
        await WorkOnMonitorsAsync();
        _desk.Api.SetConnected(Desk.Tv, true);
        await SystemEvent();
        _desk.Clock.Advance(2);
        await Desk.Until(() => _desk.Asked.Count > 0);
        await _desk.Do(new DisplayAction.StayHere());
        await SystemEvent();
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Right], _desk.Active);
        Assert.False(_desk.Known(Desk.Middle).Hidden);
        Assert.False(_desk.Known(Desk.Tv).ActivatePending);
    }

    [Fact]
    public async Task If_windows_switches_by_itself_the_monitors_in_use_come_back()
    {
        await WorkOnMonitorsAsync();
        _desk.Api.SetConnected(Desk.Tv, true);
        _desk.Api.SetActive(true, Desk.Tv);
        _desk.Api.SetActive(false, Desk.Left, Desk.Middle, Desk.Right);
        await SystemEvent();
        _desk.Clock.Advance(2);
        await Desk.Until(() => _desk.Asked.Count > 0);
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Right], _desk.Active);
    }

    [Fact]
    public async Task Another_hidden_display_is_hidden_even_while_the_question_is_open()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        await _desk.Coordinator.KeepAsync();
        _desk.Api.SetConnected(Desk.Left, false);
        await SystemEvent();
        _desk.Clock.Advance(3600);
        _desk.Api.SetConnected(Desk.Tv, false);
        await SystemEvent();
        _desk.Desktop.LastInput = _desk.Clock.Now.AddSeconds(60);
        _desk.Clock.Advance(60);
        await Desk.Settle();
        _desk.Clock.Advance(300);
        _desk.Api.SetConnected(Desk.Tv, true);
        await SystemEvent();
        _desk.Clock.Advance(2);
        await Desk.Until(() => _desk.Asked.Count > 0);

        _desk.Api.SetConnected(Desk.Left, true);
        _desk.Api.SetActive(true, Desk.Left);
        await SystemEvent();
        Assert.Equal([Desk.Middle, Desk.Right], _desk.Active);
    }

    [Fact]
    public async Task Monitors_waking_from_a_long_standby_do_not_ask_on_a_tv_that_is_off()
    {
        await HideTvAsync();
        foreach (var path in new[] { Desk.Left, Desk.Middle, Desk.Right }) _desk.Api.SetConnected(path, false);
        await SystemEvent();
        Assert.Equal([Desk.Tv], _desk.Active);

        _desk.Clock.Advance(7200);
        await Desk.Settle();
        _desk.Desktop.LastInput = _desk.Clock.Now;
        _desk.Clock.Advance(3);
        foreach (var path in new[] { Desk.Left, Desk.Middle, Desk.Right }) _desk.Api.SetConnected(path, true);
        await SystemEvent();
        _desk.Clock.Advance(2);
        await Desk.Until(() => _desk.Active.Length == 3);
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Right], _desk.Active);
        Assert.Equal(Desk.Middle, _desk.Primary);
        Assert.True(_desk.Known(Desk.Tv).Hidden);
        Assert.Empty(_desk.Asked);
    }

    /// <summary>Windows brings back the layout it remembers for all four displays.</summary>
    private void WindowsSwitchesToMonitors()
    {
        _desk.Api.SetActive(true, Desk.Left, Desk.Middle, Desk.Right);
        _desk.Api.SetActive(false, Desk.Tv);
    }

    private async Task ConnectMiddleAsync()
    {
        _desk.Api.SetConnected(Desk.Middle, false);
        await SystemEvent();
        _desk.Api.SetConnected(Desk.Middle, true);
        WindowsSwitchesToMonitors();
        await SystemEvent();
    }

    [Fact]
    public async Task A_hidden_monitor_that_makes_windows_switch_the_layout_does_not_replace_the_tv()
    {
        await _desk.OnlyTvAsync();
        await ConnectMiddleAsync();
        Assert.Equal([Desk.Tv], _desk.Active);
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Right], _desk.HiddenAgain.Order());

        // Windows tries again without a new connection.
        _desk.Clock.Advance(1);
        WindowsSwitchesToMonitors();
        await _desk.Guard.NotifyAsync(systemCause: false);
        Assert.Equal([Desk.Tv], _desk.Active);
        Assert.True(_desk.Known(Desk.Middle).Hidden);
        Assert.False(_desk.Known(Desk.Tv).ActivatePending);
        Assert.Empty(_desk.Accepted);
        Assert.Empty(_desk.Asked);
    }

    [Fact]
    public async Task The_tv_comes_back_after_an_unstable_monitor_calms_down()
    {
        await _desk.OnlyTvAsync();
        for (var i = 0; i < 3; i++) await ConnectMiddleAsync();
        Assert.Equal([Desk.Tv], _desk.Active);
        await ConnectMiddleAsync();
        Assert.DoesNotContain(Desk.Tv, _desk.Active);
        _desk.Clock.Advance(2);
        await Desk.Until(() => _desk.Active is [Desk.Tv]);
    }

    [Fact]
    public async Task A_correction_keeps_the_refresh_rate_used_before()
    {
        _desk.Api.Adjust = (path, mode) => path == Desk.Tv ? mode with { Refresh = new(60000, 1000) } : mode;
        await _desk.OnlyTvAsync();
        _desk.Api.Adjust = (_, mode) => mode;

        _desk.Api.SetActive(true, Desk.Middle, Desk.Tv);
        Assert.Equal(120, _desk.Api.Read().Find(Desk.Tv)!.Mode!.Refresh.Hz);
        await SystemEvent();
        Assert.Equal([Desk.Tv], _desk.Active);
        Assert.Equal(60, _desk.Api.Read().Find(Desk.Tv)!.Mode!.Refresh.Hz);
    }

    [Fact]
    public async Task A_switch_made_by_the_user_is_not_undone()
    {
        await _desk.OnlyTvAsync();
        _desk.Api.SetActive(true, Desk.Middle);
        _desk.Api.SetActive(false, Desk.Tv);
        await UserEvent();
        await Desk.Settle();
        Assert.Equal([Desk.Middle], _desk.Active);
    }

    [Fact]
    public async Task A_display_the_user_turned_off_in_windows_stays_off()
    {
        await _desk.StartAsync();
        _desk.Clock.Advance(60);
        _desk.Api.SetActive(false, Desk.Right);
        await UserEvent();
        await Desk.Settle();
        Assert.DoesNotContain(Desk.Right, _desk.Active);
    }

    [Fact]
    public async Task A_new_display_is_visible_and_not_touched()
    {
        await HideTvAsync();
        _desk.Api.Add("new", "New", "HDMI", 1920, 1080, 60, new(6000, 0));
        await SystemEvent();
        Assert.Contains("new", _desk.Active);
        Assert.False(_desk.Known("new").Hidden);
    }

    [Fact]
    public async Task Nothing_happens_while_paused_or_during_the_confirmation()
    {
        await HideTvAsync();
        await _desk.Guard.PauseAsync(true);
        _desk.Api.SetActive(true, Desk.Tv);
        await SystemEvent();
        Assert.Contains(Desk.Tv, _desk.Active);
        await _desk.Guard.PauseAsync(false);
        Assert.DoesNotContain(Desk.Tv, _desk.Active);

        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Middle));
        _desk.Api.SetActive(true, Desk.Tv);
        await SystemEvent();
        Assert.Contains(Desk.Tv, _desk.Active);
        await _desk.Coordinator.KeepAsync();
        await Desk.Until(() => _desk.Active is [Desk.Middle]);
    }

    [Fact]
    public async Task Rules_survive_a_restart()
    {
        await HideTvAsync();
        await _desk.Coordinator.MarkCleanExitAsync();
        _desk.Api.SetActive(true, Desk.Tv);
        _desk.Start();
        await _desk.StartAsync();
        Assert.DoesNotContain(Desk.Tv, _desk.Active);
    }

    [Fact]
    public async Task After_a_crash_with_everything_on_the_displays_stay_on()
    {
        await HideTvAsync();
        _desk.Api.SetActive(true, Desk.Tv);
        _desk.Start();
        await _desk.StartAsync();
        Assert.Equal(4, _desk.Active.Length);
        Assert.False(_desk.Known(Desk.Tv).Hidden);
    }

    [Fact]
    public async Task The_guard_can_be_turned_off()
    {
        await HideTvAsync();
        _desk.Guard.Enabled = false;
        _desk.Api.SetActive(true, Desk.Tv);
        await SystemEvent();
        Assert.Contains(Desk.Tv, _desk.Active);
    }

    [Fact]
    public async Task A_correction_windows_refuses_is_not_repeated_in_a_loop()
    {
        await HideTvAsync();
        _desk.Api.SetActive(true, Desk.Tv);
        _desk.Api.RejectedModes.UnionWith(Enum.GetValues<ApplyMode>());
        _desk.Api.Calls.Clear();
        await SystemEvent();
        var calls = _desk.Api.Calls.Count;
        for (var i = 0; i < 5; i++) await SystemEvent();
        Assert.Equal(calls, _desk.Api.Calls.Count);
        _desk.Api.RejectedModes.Clear();
        _desk.Clock.Advance(31);
        await Desk.Until(() => !_desk.Active.Contains(Desk.Tv));
    }
}
