namespace DisplayUnplug.Services;

/// <summary>Only one copy runs. A second one passes its request to the first and ends.</summary>
internal sealed class SingleInstance : IDisposable
{
    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show, _activateAll, _exit;
    private RegisteredWaitHandle? _showWait, _activateWait, _exitWait;

    public SingleInstance(string name)
    {
        _mutex = new Mutex(initiallyOwned: false, $@"Local\{name}", out var created);
        IsFirst = created;
        _show = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Show");
        _activateAll = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.ActivateAll");
        // Set by the installer, see installer/DisplayUnplug.iss.
        _exit = new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.Exit");
    }

    public bool IsFirst { get; }

    public void Send(bool activateAll) => (activateAll ? _activateAll : _show).Set();

    public void Listen(Action show, Action activateAll, Action exit)
    {
        _showWait = ThreadPool.RegisterWaitForSingleObject(_show, (_, _) => show(), null, Timeout.Infinite, executeOnlyOnce: false);
        _activateWait = ThreadPool.RegisterWaitForSingleObject(_activateAll, (_, _) => activateAll(), null, Timeout.Infinite, executeOnlyOnce: false);
        _exitWait = ThreadPool.RegisterWaitForSingleObject(_exit, (_, _) => exit(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    public void Dispose()
    {
        _showWait?.Unregister(null);
        _activateWait?.Unregister(null);
        _exitWait?.Unregister(null);
        _show.Dispose();
        _activateAll.Dispose();
        _exit.Dispose();
        _mutex.Dispose();
    }
}
