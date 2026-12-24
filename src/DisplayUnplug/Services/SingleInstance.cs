namespace DisplayUnplug.Services;

/// <summary>Only one copy runs. A second one passes its request to the first and ends.</summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show, _activateAll;
    private RegisteredWaitHandle? _showWait, _activateWait;

    public SingleInstance(string name)
    {
        _mutex = new Mutex(initiallyOwned: false, $@"Local\{name}", out var created);
        IsFirst = created;
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Show");
        _activateAll = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.ActivateAll");
    }

    public bool IsFirst { get; }

    public void Send(bool activateAll) => (activateAll ? _activateAll : _show).Set();

    public void Listen(Action show, Action activateAll)
    {
        _showWait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(_activateAll, (_, _) => activateAll(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        _showWait?.Unregister(null);
        _activateWait?.Unregister(null);
        _show.Dispose();
        _activateAll.Dispose();
        _mutex.Dispose();
    }
}
