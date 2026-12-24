namespace DisplayUnplug.Core.Displays;

/// <summary>Displays that exist only in memory. Used by tests and by the demo mode.</summary>
public sealed class SimulatedDisplayApi : IDisplayApi
{
    private const int Rejected = 1610, NotFound = 1168;

    private sealed class Device
    {
        public required DisplayInfo Info;
        public required DisplayMode Preferred;
        public bool Connected = true;
        public ColorProfiles Profiles = new(null, null);
    }

    private readonly Lock _lock = new();
    private readonly List<Device> _devices = [];
    private Queue<DisplaySnapshot>? _late;

    public sealed record Call(IReadOnlyList<LayoutItem> Items, ApplyMode Mode);

    /// <summary>Accepted and rejected apply calls, without validation.</summary>
    public List<Call> Calls { get; } = [];

    public HashSet<ApplyMode> RejectedModes { get; } = [];

    /// <summary>Changes the modes Windows really sets, to imitate small deviations.</summary>
    public Func<string, DisplayMode, DisplayMode> Adjust { get; set; } = (_, mode) => mode;

    /// <summary>How many reads still return the old state after a change.</summary>
    public int LateReads { get; set; }

    /// <summary>Displays that never turn on although the call succeeds.</summary>
    public HashSet<string> Stubborn { get; } = [];

    /// <summary>How many reads fail, as they can while Windows is switching.</summary>
    public int FailingReads { get; set; }

    /// <summary>Reads that work before the failing ones.</summary>
    public int ReadsBeforeFailure { get; set; }

    public bool ColorFails { get; set; }

    public event Action? Changed;

    public void Add(string path, string name, string connector, int width, int height, double hz,
        PointI? position, bool hdr = false, bool hdrOn = false, Rotation rotation = Rotation.Landscape, string? serial = null)
    {
        var refresh = new RefreshRate((uint)Math.Round(hz * 1000), 1000);
        var signal = new SignalInfo(1, refresh, refresh, (uint)width, (uint)height, (uint)width, (uint)height, 0, 1);
        var mode = new DisplayMode(position?.X ?? 0, position?.Y ?? 0, width, height, refresh, rotation, Signal: signal);
        _devices.Add(new Device
        {
            Info = new DisplayInfo(path, name, connector, position is null ? null : mode, new HdrState(hdr, hdrOn),
                serial is null ? null : new EdidIdentity(name, serial)),
            Preferred = mode,
        });
    }

    /// <summary>Connects or disconnects a display. Like Windows, never leaves the user without a picture.</summary>
    public void SetConnected(string path, bool connected)
    {
        lock (_lock)
        {
            var device = Get(path)!;
            device.Connected = connected;
            if (!connected) device.Info = device.Info with { Mode = null };
            if (!_devices.Any(d => d.Connected && d.Info.IsActive)) Extend();
        }
        Changed?.Invoke();
    }

    /// <summary>Turns displays on or off as if the user did it in Windows Settings.</summary>
    public void SetActive(bool active, params string[] paths)
    {
        lock (_lock)
        {
            foreach (var path in paths)
            {
                var device = Get(path)!;
                device.Info = device.Info with { Mode = active ? device.Preferred with { X = Right(), Y = 0 } : null };
            }
            Rebase();
        }
        Changed?.Invoke();
    }

    public void Move(string path, int x, int y)
    {
        lock (_lock)
        {
            var device = Get(path)!;
            device.Info = device.Info with { Mode = device.Info.Mode! with { X = x, Y = y } };
        }
    }

    public DisplaySnapshot Read()
    {
        lock (_lock)
        {
            if (ReadsBeforeFailure > 0) ReadsBeforeFailure--;
            else if (FailingReads > 0)
            {
                FailingReads--;
                throw new System.ComponentModel.Win32Exception(31);
            }
            if (_late is { Count: > 0 } late) return late.Dequeue();
            return Snapshot();
        }
    }

    public int Apply(IReadOnlyList<LayoutItem> items, ApplyMode mode, bool validateOnly)
    {
        lock (_lock)
        {
            if (!validateOnly) Calls.Add(new Call(items, mode));
            if (RejectedModes.Contains(mode) || items.Any(i => Get(i.DevicePath) is not { Connected: true })) return Rejected;
            if (validateOnly) return 0;

            if (LateReads > 0) _late = new Queue<DisplaySnapshot>(Enumerable.Repeat(Snapshot(), LateReads));
            foreach (var device in _devices)
            {
                var item = items.FirstOrDefault(i => i.DevicePath == device.Info.DevicePath);
                if (item is null || Stubborn.Contains(device.Info.DevicePath)) device.Info = device.Info with { Mode = null };
                else if (item.Mode is not null) device.Info = device.Info with { Mode = Adjust(item.DevicePath, item.Mode) };
                else if (!device.Info.IsActive) device.Info = device.Info with { Mode = device.Preferred with { X = Right(), Y = 0 } };
            }
            Rebase(items[0].DevicePath);
        }
        Changed?.Invoke();
        return 0;
    }

    public int SetHdr(string devicePath, bool enabled)
    {
        lock (_lock)
        {
            if (Get(devicePath) is not { } device) return NotFound;
            device.Info = device.Info with { Hdr = new HdrState(true, enabled) };
            return 0;
        }
    }

    public ColorProfiles? ReadColorProfiles(string devicePath)
    {
        if (ColorFails) throw new System.ComponentModel.Win32Exception(31);
        lock (_lock) return Get(devicePath) is { Info.IsActive: true } device ? device.Profiles : null;
    }

    public int SetColorProfile(string devicePath, bool hdr, string profile)
    {
        lock (_lock)
        {
            if (Get(devicePath) is not { } device) return NotFound;
            device.Profiles = hdr ? device.Profiles with { Hdr = profile } : device.Profiles with { Sdr = profile };
            return 0;
        }
    }

    private void Extend()
    {
        foreach (var device in _devices.Where(d => d.Connected))
            device.Info = device.Info with { Mode = device.Preferred with { X = Right(), Y = 0 } };
        Rebase();
    }

    /// <summary>Makes sure that a display is at (0,0).</summary>
    private void Rebase(string? primary = null)
    {
        var active = _devices.Where(d => d.Info.IsActive).ToList();
        if (active.Count == 0 || primary is null && active.Any(d => d.Info.IsPrimary)) return;
        var origin = (active.Find(d => d.Info.DevicePath == primary) ?? active[0]).Info.Mode!;
        foreach (var device in active)
        {
            var mode = device.Info.Mode!;
            device.Info = device.Info with { Mode = mode with { X = mode.X - origin.X, Y = mode.Y - origin.Y } };
        }
    }

    private int Right() => _devices.Where(d => d.Info.IsActive).Select(d => d.Info.Mode!.X + d.Info.Mode.Width).DefaultIfEmpty(0).Max();

    private Device? Get(string path) => _devices.Find(d => d.Info.DevicePath == path);

    private DisplaySnapshot Snapshot() => new(_devices.Where(d => d.Connected).Select(d => d.Info).ToList());
}
