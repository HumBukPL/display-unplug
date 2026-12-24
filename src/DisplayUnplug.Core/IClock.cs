namespace DisplayUnplug.Core;

/// <summary>Time source, replaced in tests so that they never wait.</summary>
public interface IClock
{
    DateTimeOffset Now { get; }
    Task Delay(TimeSpan time, CancellationToken cancel = default);
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.UtcNow;
    public Task Delay(TimeSpan time, CancellationToken cancel = default) => Task.Delay(time, cancel);
}
