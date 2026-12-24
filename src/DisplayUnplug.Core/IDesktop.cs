using System.Runtime.InteropServices;
using Windows.Win32;
using Windows.Win32.UI.Input.KeyboardAndMouse;
using Windows.Win32.UI.Shell;

namespace DisplayUnplug.Core;

/// <summary>What the user is doing right now.</summary>
public interface IDesktop
{
    /// <summary>A fullscreen game runs, so its resolution may be temporary and notifications must wait.</summary>
    bool GameRunning { get; }

    /// <summary>Last mouse or keyboard input.</summary>
    DateTimeOffset LastInput { get; }
}

public sealed class WindowsDesktop : IDesktop
{
    public bool GameRunning =>
        PInvoke.SHQueryUserNotificationState(out var state).Succeeded
        && state == QUERY_USER_NOTIFICATION_STATE.QUNS_RUNNING_D3D_FULL_SCREEN;

    public DateTimeOffset LastInput
    {
        get
        {
            var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
            if (!PInvoke.GetLastInputInfo(ref info)) return DateTimeOffset.MinValue;

            // Both values are 32-bit tick counts, so the subtraction also works after they wrap.
            var idle = unchecked((uint)Environment.TickCount - info.dwTime);
            return DateTimeOffset.UtcNow - TimeSpan.FromMilliseconds(idle);
        }
    }
}
