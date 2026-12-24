using System.Runtime.InteropServices;

namespace DisplayUnplug.Services;

/// <summary>The few window-related system calls the app needs.</summary>
internal static partial class Native
{
    public const int WM_DISPLAYCHANGE = 0x7E, WM_DEVICECHANGE = 0x219, WM_POWERBROADCAST = 0x218,
        WM_WTSSESSION_CHANGE = 0x2B1, WM_HOTKEY = 0x312;

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
        public readonly int Width => Right - Left;
        public readonly int Height => Bottom - Top;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MonitorInfo
    {
        public int Size;
        public Rect Monitor, WorkArea;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DeviceInterfaceFilter
    {
        public int Size, DeviceType, Reserved;
        public Guid Class;
        public short Name;
    }

    /// <summary>The start of every device message.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct DeviceInterfaceHeader
    {
        public int Size, DeviceType, Reserved;
        public Guid Class;
    }

    [LibraryImport("user32.dll")]
    public static partial int GetKeyboardLayoutList(int count, [Out] nint[]? layouts);

    [LibraryImport("user32.dll")]
    public static partial int ToUnicodeEx(uint key, uint scanCode, byte[] state, [Out] ushort[] text, int length, uint flags, nint layout);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool RegisterHotKey(nint window, int id, uint modifiers, uint key);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterHotKey(nint window, int id);

    [LibraryImport("user32.dll", EntryPoint = "RegisterDeviceNotificationW", SetLastError = true)]
    public static partial nint RegisterDeviceNotification(nint window, ref DeviceInterfaceFilter filter, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterDeviceNotification(nint handle);

    [LibraryImport("user32.dll", SetLastError = true)]
    public static partial nint RegisterPowerSettingNotification(nint window, in Guid setting, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool UnregisterPowerSettingNotification(nint handle);

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WTSRegisterSessionNotification(nint window, uint flags);

    [LibraryImport("wtsapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool WTSUnRegisterSessionNotification(nint window);

    [LibraryImport("user32.dll")]
    public static partial nint MonitorFromPoint(long point, uint flags);

    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool GetWindowRect(nint window, out Rect rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
