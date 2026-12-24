using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace DisplayUnplug.Services;

/// <summary>Hidden top-level window for display events and shortcuts. Message-only windows get no broadcasts.</summary>
internal sealed class MessageWindow : IDisposable
{
    private const int DeviceArrival = 0x8000, DeviceRemoved = 0x8004, DeviceInterface = 5;
    private const int ResumeAutomatic = 0x12, ResumeByUser = 0x7, PowerSettingChange = 0x8013;
    private const int ConsoleConnect = 1, RemoteConnect = 3, SessionLock = 7, SessionUnlock = 8;

    private static readonly Guid MonitorInterface = new("e6f07b5f-ee97-4a90-b076-33f57bf4eaa7");
    private static readonly Guid ConsoleDisplayState = new("6fe69556-704a-47a0-8f24-c28d936fda47");

    private readonly HwndSource _source;
    private readonly nint _device, _power;
    private readonly bool _session;
    private bool _asleep, _locked, _remote;

    public MessageWindow()
    {
        _source = new HwndSource(new HwndSourceParameters("DisplayUnplug events") { WindowStyle = 0, Width = 0, Height = 0 });
        _source.AddHook(OnMessage);

        var filter = new Native.DeviceInterfaceFilter
        {
            Size = Marshal.SizeOf<Native.DeviceInterfaceFilter>(),
            DeviceType = DeviceInterface,
            Class = MonitorInterface,
        };
        _device = Native.RegisterDeviceNotification(_source.Handle, ref filter, 0);
        _power = Native.RegisterPowerSettingNotification(_source.Handle, ConsoleDisplayState, 0);
        _session = Native.WTSRegisterSessionNotification(_source.Handle, 0);
    }

    public nint Handle => _source.Handle;

    /// <summary>The argument is true when the cause cannot be the user.</summary>
    public event Action<bool>? DisplaysChanged;

    /// <summary>Displays sleep, or the session is locked or remote.</summary>
    public event Action<bool>? PausedChanged;

    public event Action<int>? HotkeyPressed;

    public void Dispose()
    {
        if (_device != 0) Native.UnregisterDeviceNotification(_device);
        if (_power != 0) Native.UnregisterPowerSettingNotification(_power);
        if (_session) Native.WTSUnRegisterSessionNotification(_source.Handle);
        _source.Dispose();
    }

    private nint OnMessage(nint window, int message, nint wParam, nint lParam, ref bool handled)
    {
        switch (message)
        {
            case Native.WM_DISPLAYCHANGE:
                DisplaysChanged?.Invoke(false);
                break;

            // USB drives announce themselves to every window, so check that it is a monitor.
            case Native.WM_DEVICECHANGE when wParam is DeviceArrival or DeviceRemoved
                && Marshal.PtrToStructure<Native.DeviceInterfaceHeader>(lParam) is { DeviceType: DeviceInterface } device && device.Class == MonitorInterface:
            case Native.WM_POWERBROADCAST when wParam is ResumeAutomatic or ResumeByUser:
                DisplaysChanged?.Invoke(true);
                break;

            case Native.WM_POWERBROADCAST when wParam == PowerSettingChange:
                // POWERBROADCAST_SETTING: GUID, data length, data. 0 = off, 1 = on, 2 = dimmed.
                if (Marshal.PtrToStructure<Guid>(lParam) == ConsoleDisplayState)
                    Pause(ref _asleep, Marshal.ReadInt32(lParam, 20) == 0);
                break;

            case Native.WM_WTSSESSION_CHANGE:
                if (wParam is SessionLock or SessionUnlock) Pause(ref _locked, wParam == SessionLock);
                if (wParam is RemoteConnect or ConsoleConnect) Pause(ref _remote, wParam == RemoteConnect);
                break;

            case Native.WM_HOTKEY:
                HotkeyPressed?.Invoke((int)wParam);
                handled = true;
                break;
        }
        return 0;
    }

    private void Pause(ref bool reason, bool value)
    {
        if (reason == value && value) return;
        reason = value;
        PausedChanged?.Invoke(_asleep || _locked || _remote);
    }
}
