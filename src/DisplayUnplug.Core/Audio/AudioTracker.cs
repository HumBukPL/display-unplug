namespace DisplayUnplug.Core.Audio;

/// <summary>Tells which sound output Windows uses. Never changes it.</summary>
public interface IAudioOutput
{
    /// <summary>Raised on any thread. The handler must return at once.</summary>
    event Action? Changed;

    /// <summary>Name of the default output. Null when there is none. Called in the background, one call at a time.</summary>
    string? Read();
}

/// <summary>Shows the current sound output and remembers which one belongs to each configuration.</summary>
public sealed class AudioTracker(IAudioOutput audio, DisplayCoordinator coordinator, IClock clock) : IDisposable
{
    /// <summary>A TV brings or takes its output a moment before or after the picture, so wait until both are settled.</summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _reading = new(1, 1);
    private readonly Lock _lock = new();
    private CancellationTokenSource _settle = new();
    private string _active = "";
    private bool _disposed;

    public Task StartAsync()
    {
        audio.Changed += OnAudioChanged;
        coordinator.Changed += OnLayoutChanged;
        RememberSoon();
        return Task.Run(UpdateAsync);
    }

    public void Dispose()
    {
        audio.Changed -= OnAudioChanged;
        coordinator.Changed -= OnLayoutChanged;
        lock (_lock)
        {
            _disposed = true;
            _settle.Cancel();
        }
    }

    private void OnAudioChanged()
    {
        RememberSoon();
        _ = Task.Run(UpdateAsync);
    }

    private void OnLayoutChanged()
    {
        var view = coordinator.View;
        var active = $"{string.Join(',', view.ActiveConfigurations.Order())} {view.ConfirmUntil}";
        lock (_lock)
        {
            if (active == _active) return;
            _active = active;
        }
        RememberSoon();
    }

    private async Task UpdateAsync()
    {
        // One at a time, so that an older answer never replaces a newer one.
        await _reading.WaitAsync().ConfigureAwait(false);
        try
        {
            var name = audio.Read();
            if (name != coordinator.View.Audio) await coordinator.SetAudioAsync(name).ConfigureAwait(false);
        }
        finally
        {
            _reading.Release();
        }
    }

    private void RememberSoon()
    {
        CancellationToken cancel;
        lock (_lock)
        {
            if (_disposed) return;
            _settle.Cancel();
            _settle = new CancellationTokenSource();
            cancel = _settle.Token;
        }
        _ = RememberAsync(cancel);
    }

    private async Task RememberAsync(CancellationToken cancel)
    {
        try
        {
            await clock.Delay(SettleTime, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await UpdateAsync().ConfigureAwait(false);
        if (!cancel.IsCancellationRequested) await coordinator.RememberAudioAsync().ConfigureAwait(false);
    }
}
