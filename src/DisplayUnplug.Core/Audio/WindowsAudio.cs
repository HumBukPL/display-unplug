using System.Runtime.InteropServices;
using DisplayUnplug.Core.Diagnostics;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Media.Audio;
using Windows.Win32.System.Com;

namespace DisplayUnplug.Core.Audio;

/// <summary>Reads the default sound output through Core Audio.</summary>
public sealed class WindowsAudio : IAudioOutput, IDisposable
{
    private const int NotFound = unchecked((int)0x80070490);

    private readonly FileLog? _log;
    private IMMDeviceEnumerator? _devices;
    private readonly Listener _listener;

    public WindowsAudio(FileLog? log)
    {
        _log = log;
        _listener = new Listener(this);
    }

    public event Action? Changed;

    public unsafe string? Read()
    {
        try
        {
            // Here and not in the constructor: this runs in the background, and again if the audio service was not ready.
            if (_devices is null)
            {
                var devices = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                devices.RegisterEndpointNotificationCallback(_listener);
                _devices = devices;
            }
            _devices.GetDefaultAudioEndpoint(EDataFlow.eRender, ERole.eMultimedia, out var device);
            device.OpenPropertyStore(STGM.STGM_READ, out var properties);
            properties.GetValue(PInvoke.PKEY_Device_FriendlyName, out var value);
            try
            {
                var name = value.Anonymous.Anonymous.Anonymous.pwszVal.ToString();
                return string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            }
            finally
            {
                PInvoke.PropVariantClear(ref value);
            }
        }
        catch (COMException e)
        {
            // Having no output at all is normal, e.g. when the only one was in the hidden TV.
            if (e.HResult != NotFound) Report(e);
            return null;
        }
    }

    public void Dispose()
    {
        try
        {
            _devices?.UnregisterEndpointNotificationCallback(_listener);
        }
        catch (COMException) { }
    }

    private void Report(COMException e) =>
        _log?.Write(LogLevel.Warning, "audio", "The sound output could not be read", new() { ["error"] = e.Message });

    private sealed class Listener(WindowsAudio owner) : IMMNotificationClient
    {
        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, PCWSTR id)
        {
            if (flow == EDataFlow.eRender && role == ERole.eMultimedia) owner.Changed?.Invoke();
        }

        public void OnDeviceStateChanged(PCWSTR id, DEVICE_STATE state) { }
        public void OnDeviceAdded(PCWSTR id) { }
        public void OnDeviceRemoved(PCWSTR id) { }
        public void OnPropertyValueChanged(PCWSTR id, PROPERTYKEY key) { }
    }
}
