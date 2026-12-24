using System.Windows;
using System.Windows.Interop;

namespace DisplayUnplug.Services;

/// <summary>Positions windows in real pixels, because WPF units depend on the scale of each display.</summary>
internal static class Placement
{
    private const uint NoSize = 0x1, NoZOrder = 0x4, NoActivate = 0x10;
    private const uint NearestMonitor = 2;

    /// <summary>Moves a new window to the primary display before it is shown, so that it never appears on a dark one.</summary>
    public static void Prepare(Window window)
    {
        new WindowInteropHelper(window).EnsureHandle();
        Center(window);
    }

    /// <summary>Center of the display that contains the point.</summary>
    public static void Center(Window window, int x = 0, int y = 0) => Move(window, x, y, area =>
        (rect) => (area.Left + (area.Width - rect.Width) / 2, area.Top + (area.Height - rect.Height) / 2));

    /// <summary>Bottom right corner of the primary display.</summary>
    public static void Corner(Window window) => Move(window, 0, 0, area =>
        (rect) => (area.Right - rect.Width, area.Bottom - rect.Height));

    private static void Move(Window window, int x, int y, Func<Native.Rect, Func<Native.Rect, (int X, int Y)>> target)
    {
        // The window may have been closed before it was drawn.
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == 0) return;

        var info = new Native.MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<Native.MonitorInfo>() };
        var point = ((long)y << 32) | (uint)x;
        if (!Native.GetMonitorInfo(Native.MonitorFromPoint(point, NearestMonitor), ref info)) return;

        // The first move can change the scale and therefore the size, so position it twice.
        for (var i = 0; i < 2; i++)
        {
            if (!Native.GetWindowRect(handle, out var rect)) return;
            var (left, top) = target(info.WorkArea)(rect);
            Native.SetWindowPos(handle, 0, left, top, 0, 0, NoSize | NoZOrder | NoActivate);
        }
    }
}
