using System.Windows.Threading;
using DisplayUnplug.Core;
using DisplayUnplug.Views;

namespace DisplayUnplug.Services;

/// <summary>Shows one notification at a time and none during a fullscreen game.</summary>
internal sealed class ToastService
{
    private const int MaxWaiting = 5;

    private readonly IDesktop _desktop;
    private readonly Queue<Toast> _waiting = [];
    private readonly DispatcherTimer _afterGame = new() { Interval = TimeSpan.FromSeconds(5) };
    private ToastWindow? _open;

    public ToastService(IDesktop desktop)
    {
        _desktop = desktop;
        _afterGame.Tick += (_, _) => ShowNext();
    }

    /// <summary>True while notifications wait for a game to end.</summary>
    public event Action<bool>? HeldBackChanged;

    public void Show(Toast toast)
    {
        if (_waiting.Any(t => t.Title == toast.Title)) return;
        if (_waiting.Count == MaxWaiting) _waiting.Dequeue();
        _waiting.Enqueue(toast);
        ShowNext();
    }

    private void ShowNext()
    {
        if (_open is not null) return;
        var wait = _waiting.Count > 0 && _desktop.FullscreenApp;

        // The timer runs only while something waits.
        _afterGame.IsEnabled = wait;
        HeldBackChanged?.Invoke(wait);
        if (wait || !_waiting.TryDequeue(out var toast)) return;

        _open = new ToastWindow(toast);
        _open.Closed += (_, _) =>
        {
            _open = null;
            ShowNext();
        };
        _open.Show();
    }
}
