using DisplayUnplug.Core.Audio;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Tests;

public sealed class AudioTests : IDisposable
{
    private sealed class FakeAudio : IAudioOutput
    {
        public string? Name { get; set; } = "Speakers";
        public event Action? Changed;
        public string? Read() => Name;
        public void Switch(string? name) { Name = name; Changed?.Invoke(); }
    }

    private readonly Desk _desk = new();
    private readonly FakeAudio _audio = new();
    private readonly AudioTracker _tracker;

    public AudioTests() => _tracker = new AudioTracker(_audio, _desk.Coordinator, _desk.Clock);

    public void Dispose()
    {
        _tracker.Dispose();
        _desk.Dispose();
    }

    private Configuration Find(Guid id) => _desk.Coordinator.View.Configurations.Single(c => c.Id == id);

    [Fact]
    public async Task A_new_configuration_stores_the_current_output()
    {
        await _desk.StartAsync();
        await _tracker.StartAsync();
        var id = await _desk.Coordinator.SaveConfigurationAsync();
        Assert.Equal("Speakers", Find(id).Audio);
        Assert.Equal("Speakers", _desk.Store.LoadConfigurations().Items.Single().Audio);
    }

    [Fact]
    public async Task An_older_configuration_without_audio_learns_it_while_active()
    {
        await _desk.StartAsync();
        var id = await _desk.Coordinator.SaveConfigurationAsync();
        Assert.Null(Find(id).Audio);
        await _tracker.StartAsync();
        _desk.Clock.Advance(4);
        await Desk.Until(() => Find(id).Audio == "Speakers");
    }

    [Fact]
    public async Task Each_configuration_keeps_its_own_output_after_switching()
    {
        await _desk.StartAsync();
        await _tracker.StartAsync();
        var desk = await _desk.Coordinator.SaveConfigurationAsync();
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        await _desk.Coordinator.KeepAsync();
        var tv = await _desk.Coordinator.SaveConfigurationAsync();
        _audio.Switch("TV");
        await Desk.Until(() => _desk.Coordinator.View.Audio == "TV");
        _desk.Clock.Advance(4);
        await Desk.Until(() => Find(tv).Audio == "TV");
        Assert.Equal("Speakers", Find(desk).Audio);
    }

    [Fact]
    public async Task Sound_that_moves_just_before_the_picture_is_not_stored_in_the_old_configuration()
    {
        await _desk.StartAsync();
        await _tracker.StartAsync();
        var desk = await _desk.Coordinator.SaveConfigurationAsync();
        _audio.Switch("TV");
        await Desk.Until(() => _desk.Coordinator.View.Audio == "TV");
        await _desk.Do(new DisplayAction.HideAllExcept(Desk.Tv));
        await _desk.Coordinator.KeepAsync();
        _desk.Clock.Advance(4);
        await Desk.Settle();
        Assert.Equal("Speakers", Find(desk).Audio);
    }

    [Fact]
    public async Task No_output_is_shown_but_does_not_erase_the_stored_one()
    {
        await _desk.StartAsync();
        await _tracker.StartAsync();
        var id = await _desk.Coordinator.SaveConfigurationAsync();
        _audio.Switch(null);
        await Desk.Until(() => _desk.Coordinator.View.Audio is null);
        _desk.Clock.Advance(4);
        await Desk.Settle();
        Assert.Equal("Speakers", Find(id).Audio);
    }
}
