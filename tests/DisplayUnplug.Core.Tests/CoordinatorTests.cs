using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Tests;

public sealed class CoordinatorTests : IDisposable
{
    private readonly Desk _desk = new();

    public void Dispose() => _desk.Dispose();

    private string RollbackFile => Path.Combine(_desk.Folder, "pending-rollback.json");

    [Fact]
    public async Task Hide_and_activate_bring_back_the_original_layout()
    {
        await _desk.StartAsync();
        var before = _desk.Api.Read();
        await _desk.Do(new DisplayAction.Hide(Desk.Right));
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Tv], _desk.Active);
        Assert.True(_desk.Known(Desk.Right).Hidden);
        Assert.Equal(3440, _desk.Api.Read().Find(Desk.Tv)!.Mode!.X);
        Assert.Null(_desk.Coordinator.View.ConfirmUntil);

        await _desk.Do(new DisplayAction.Activate(Desk.Right));
        Assert.Equal(before.Displays, _desk.Api.Read().Displays);
        Assert.Empty(_desk.Reports);
        Assert.False(File.Exists(RollbackFile));
    }

    [Fact]
    public async Task Activate_restores_hdr_and_color_profiles()
    {
        await _desk.StartAsync();
        _desk.Api.SetColorProfile(Desk.Tv, hdr: true, "tv.icm");
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        _desk.Api.SetHdr(Desk.Tv, false);
        _desk.Api.SetColorProfile(Desk.Tv, hdr: true, "other.icm");
        await _desk.Do(new DisplayAction.Activate(Desk.Tv));
        Assert.True(_desk.Api.Read().Find(Desk.Tv)!.Hdr!.Enabled);
        Assert.Equal("tv.icm", _desk.Api.ReadColorProfiles(Desk.Tv)!.Hdr);
    }

    [Fact]
    public async Task Hiding_the_primary_picks_the_nearest_and_asks()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Middle));
        Assert.Equal(Desk.Left, _desk.Primary);
        Assert.NotNull(_desk.Coordinator.View.ConfirmUntil);
        Assert.True(File.Exists(RollbackFile));

        await _desk.Coordinator.KeepAsync();
        Assert.Null(_desk.Coordinator.View.ConfirmUntil);
        Assert.False(File.Exists(RollbackFile));
        Assert.Equal([Desk.Left, Desk.Right, Desk.Tv], _desk.Active);
    }

    [Fact]
    public async Task Without_an_answer_everything_goes_back()
    {
        await _desk.StartAsync();
        var before = _desk.Api.Read();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        Assert.Equal([Desk.Tv], _desk.Active);
        _desk.Clock.Advance(15);
        await Desk.Until(() => _desk.Coordinator.View.ConfirmUntil is null);
        Assert.Equal(before.Displays, _desk.Api.Read().Displays);
        Assert.False(_desk.Known(Desk.Middle).Hidden);
        Assert.False(File.Exists(RollbackFile));
    }

    [Fact]
    public async Task Hide_all_except_a_hidden_display_is_one_call()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        _desk.Api.SetConnected(Desk.Left, false);
        _desk.Api.Calls.Clear();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        Assert.Single(_desk.Api.Calls);
        Assert.Equal(Desk.Tv, _desk.Primary);
        Assert.True(_desk.Known(Desk.Left).Hidden);
    }

    [Fact]
    public async Task The_last_display_cannot_be_hidden()
    {
        await _desk.OnlyTvAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        Assert.Equal([Desk.Tv], _desk.Active);
        Assert.Equal("last-display", Assert.Single(_desk.Reports).Id);
    }

    [Fact]
    public async Task Rescue_works_during_the_confirmation()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        await _desk.Do(new DisplayAction.ActivateAll());
        Assert.Equal(4, _desk.Active.Length);
        Assert.Null(_desk.Coordinator.View.ConfirmUntil);
        Assert.DoesNotContain(_desk.Coordinator.View.State.Displays, d => d.Hidden);
    }

    [Fact]
    public async Task Set_as_primary_keeps_the_arrangement()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.SetPrimary(Desk.Right));
        Assert.Equal(Desk.Right, _desk.Primary);
        Assert.Equal(-3440, _desk.Api.Read().Find(Desk.Middle)!.Mode!.X);
        Assert.Null(_desk.Coordinator.View.ConfirmUntil);
    }

    [Fact]
    public async Task Undo_goes_back_one_step()
    {
        await _desk.StartAsync();
        var before = _desk.Api.Read();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        await _desk.Coordinator.UndoAsync();
        Assert.Equal(before.Displays, _desk.Api.Read().Displays);
        Assert.False(_desk.Known(Desk.Tv).Hidden);
        Assert.False(_desk.Coordinator.View.CanUndo);
    }

    [Fact]
    public async Task A_rejected_change_keeps_the_layout_and_the_rules()
    {
        await _desk.StartAsync();
        var before = _desk.Api.Read();
        _desk.Api.RejectedModes.UnionWith(Enum.GetValues<ApplyMode>());
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        Assert.Equal(before.Displays, _desk.Api.Read().Displays);
        Assert.False(_desk.Known(Desk.Tv).Hidden);
        Assert.Equal("rejected", Assert.Single(_desk.Reports).Id);
        Assert.False(File.Exists(RollbackFile));
    }

    [Fact]
    public async Task A_change_that_went_wrong_is_rolled_back()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        _desk.Api.Stubborn.Add(Desk.Tv);
        await _desk.Do(new DisplayAction.Activate(Desk.Tv));
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Right], _desk.Active);
        Assert.True(_desk.Known(Desk.Tv).Hidden);
        Assert.Equal("rejected", Assert.Single(_desk.Reports).Id);
    }

    [Fact]
    public async Task The_layout_is_restored_after_the_app_was_killed()
    {
        await _desk.StartAsync();
        var before = _desk.Api.Read();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        _desk.Start();
        await _desk.StartAsync();
        Assert.Equal(before.Displays, _desk.Api.Read().Displays);
        Assert.False(File.Exists(RollbackFile));
        Assert.Equal("crashed", Assert.Single(_desk.Reports).Id);
    }

    [Fact]
    public async Task A_disconnected_display_turns_on_when_it_returns()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        _desk.Api.SetConnected(Desk.Tv, false);
        await _desk.Do(new DisplayAction.Activate(Desk.Tv));
        Assert.Equal("not-connected", Assert.Single(_desk.Reports).Id);
        _desk.Api.SetConnected(Desk.Tv, true);
        await _desk.Guard.NotifyAsync(systemCause: true);
        Assert.Equal(4, _desk.Active.Length);
        Assert.False(_desk.Known(Desk.Tv).ActivatePending);
    }

    [Fact]
    public async Task A_game_resolution_is_not_remembered()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.SetPrimary(Desk.Right));
        await _desk.Do(new DisplayAction.SetPrimary(Desk.Middle));
        _desk.Desktop.GameRunning = true;
        _desk.Api.Adjust = (path, mode) => path == Desk.Tv ? mode with { Width = 1280, Height = 720 } : mode;
        await _desk.Do(new DisplayAction.SetPrimary(Desk.Right));
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        Assert.Equal(3840, _desk.Known(Desk.Tv).LastSettings!.Mode.Width);
    }

    [Fact]
    public async Task Moves_made_in_windows_reach_the_canvas_but_compacted_ones_do_not()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Middle));
        await _desk.Coordinator.KeepAsync();
        await _desk.Coordinator.RefreshAsync();
        Assert.Equal(3440, _desk.Known(Desk.Right).Canvas.X);

        _desk.Api.Move(Desk.Right, 1080, 300);
        await _desk.Coordinator.RefreshAsync();
        Assert.Equal(_desk.Known(Desk.Left).Canvas.Y + 300, _desk.Known(Desk.Right).Canvas.Y);
    }

    [Fact]
    public async Task A_display_on_another_port_keeps_its_rules()
    {
        await _desk.StartAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        await _desk.Coordinator.SaveConfigurationAsync();
        _desk.Api.SetConnected(Desk.Tv, false);
        _desk.Api.Add("tv-other-port", "TV", "HDMI", 3840, 2160, 120, null, serial: "T1");
        await _desk.Coordinator.RefreshAsync();
        Assert.Equal(4, _desk.Coordinator.View.State.Displays.Count);
        Assert.True(_desk.Known("tv-other-port").Hidden);
        Assert.Contains(_desk.Coordinator.View.Configurations[0].Displays, d => d.DevicePath == "tv-other-port");
    }

    [Fact]
    public async Task Configurations_can_be_saved_renamed_applied_and_reloaded()
    {
        await _desk.StartAsync();
        var all = await _desk.Coordinator.SaveConfigurationAsync();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        await _desk.Coordinator.KeepAsync();
        var racing = await _desk.Coordinator.SaveConfigurationAsync();
        Assert.Equal(["Configuration 1", "Configuration 2"], _desk.Coordinator.View.Configurations.Select(c => c.Name));
        await _desk.Coordinator.RenameConfigurationAsync(racing, "Racing");
        Assert.Equal([racing], _desk.Coordinator.View.ActiveConfigurations);

        await _desk.Coordinator.MarkCleanExitAsync();
        _desk.Start();
        await _desk.StartAsync();
        Assert.Equal("Racing", _desk.Coordinator.View.Configurations[1].Name);
        await _desk.Do(new DisplayAction.Apply(_desk.Coordinator.View.Configurations[0]));
        Assert.Equal(4, _desk.Active.Length);
        Assert.Equal(Desk.Middle, _desk.Primary);
        Assert.Equal([all], _desk.Coordinator.View.ActiveConfigurations);

        // Turning on side displays is not a risk, hiding some is.
        Assert.NotNull(_desk.Coordinator.View.ConfirmUntil);
        await _desk.Coordinator.KeepAsync();
        await _desk.Do(new DisplayAction.Apply(_desk.Coordinator.View.Configurations[1]));
        Assert.NotNull(_desk.Coordinator.View.ConfirmUntil);
    }

    [Fact]
    public async Task A_configuration_with_a_missing_display_applies_the_rest()
    {
        await _desk.StartAsync();
        await _desk.Coordinator.SaveConfigurationAsync();
        await _desk.Do(new DisplayAction.Hide(Desk.Right));
        _desk.Api.SetConnected(Desk.Tv, false);
        await _desk.Do(new DisplayAction.Apply(_desk.Coordinator.View.Configurations[0]));
        Assert.Equal([Desk.Left, Desk.Middle, Desk.Right], _desk.Active);
        Assert.True(_desk.Known(Desk.Tv).ActivatePending);
        Assert.Equal("not-connected", Assert.Single(_desk.Reports).Id);
    }

    [Fact]
    public async Task A_configuration_without_any_present_display_is_refused()
    {
        await _desk.OnlyTvAsync();
        await _desk.Coordinator.SaveConfigurationAsync();
        _desk.Api.SetConnected(Desk.Tv, false);
        var before = _desk.Active;
        await _desk.Do(new DisplayAction.Apply(_desk.Coordinator.View.Configurations[0]));
        Assert.Equal(before, _desk.Active);
        Assert.Equal("configuration-missing", Assert.Single(_desk.Reports).Id);
    }

    [Fact]
    public async Task A_display_unknown_to_the_configuration_is_left_alone()
    {
        await _desk.StartAsync();
        await _desk.Coordinator.SaveConfigurationAsync();
        _desk.Api.Add("new", "New", "HDMI", 1920, 1080, 60, new(9840, 0));
        await _desk.Do(new DisplayAction.Hide(Desk.Tv));
        await _desk.Do(new DisplayAction.Apply(_desk.Coordinator.View.Configurations[0]));
        Assert.Contains("new", _desk.Active);
        Assert.Equal(5, _desk.Active.Length);
    }

    [Fact]
    public async Task A_damaged_file_is_kept_and_reported()
    {
        Directory.CreateDirectory(_desk.Folder);
        File.WriteAllText(Path.Combine(_desk.Folder, "displays.json"), "{ broken");
        await _desk.StartAsync();
        Assert.Equal("settings-reset", Assert.Single(_desk.Reports).Id);
        Assert.True(File.Exists(Path.Combine(_desk.Folder, "displays.json.bak")));
        Assert.Equal(4, _desk.Coordinator.View.State.Displays.Count);
    }

    [Fact]
    public void Serial_number_is_read_from_the_text_descriptor_or_the_number()
    {
        var edid = new byte[128];
        edid[12] = 0x2A;
        Assert.Equal("0000002A", Edid.ParseSerial(edid));
        edid[54 + 18 + 3] = 0xFF;
        "SN42\n"u8.CopyTo(edid.AsSpan(54 + 18 + 5));
        Assert.Equal("SN42", Edid.ParseSerial(edid));
        Assert.Null(Edid.ParseSerial(new byte[128]));
    }
}
