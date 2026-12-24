using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Guard;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Tests;

/// <summary>Short waits pass at once. Longer ones end when the test moves the time.</summary>
internal sealed class FakeClock : IClock
{
    private readonly Lock _lock = new();
    private readonly List<(DateTimeOffset Due, TaskCompletionSource Done)> _timers = [];
    private DateTimeOffset _now = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    public DateTimeOffset Now { get { lock (_lock) return _now; } }

    public Task Delay(TimeSpan time, CancellationToken cancel = default)
    {
        lock (_lock)
        {
            if (time <= TimeSpan.FromMilliseconds(250))
            {
                _now += time;
                return Task.CompletedTask;
            }
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cancel.Register(() => done.TrySetCanceled(cancel));
            _timers.Add((_now + time, done));
            return done.Task;
        }
    }

    public void Advance(double seconds)
    {
        List<TaskCompletionSource> due;
        lock (_lock)
        {
            _now += TimeSpan.FromSeconds(seconds);
            due = _timers.Where(t => t.Due <= _now).Select(t => t.Done).ToList();
            _timers.RemoveAll(t => t.Due <= _now);
        }
        due.ForEach(d => d.TrySetResult());
    }
}

internal sealed class FakeDesktop : IDesktop
{
    public bool GameRunning { get; set; }
    public bool FullscreenApp { get; set; }
    public DateTimeOffset LastInput { get; set; }
}

/// <summary>Three monitors at a desk and a TV on the right, all simulated.</summary>
internal sealed class Desk : IDisposable
{
    public const string Left = "left", Middle = "middle", Right = "right", Tv = "tv";

    public SimulatedDisplayApi Api { get; } = new();
    public FakeClock Clock { get; } = new();
    public FakeDesktop Desktop { get; } = new();
    public string Folder { get; } = Path.Combine(Path.GetTempPath(), "DisplayUnplug.Tests", Guid.NewGuid().ToString("N"));
    public Store Store { get; private set; }
    public DisplayCoordinator Coordinator { get; private set; }
    public GuardService Guard { get; private set; }
    public List<AppError> Reports { get; } = [];
    public List<string> HiddenAgain { get; } = [];
    public List<string> Accepted { get; } = [];
    public List<string> Asked { get; } = [];

    public Desk()
    {
        // The left monitor is in portrait and higher than the others.
        Api.Add(Left, "Left", "DisplayPort", 1080, 1920, 144, new(-1080, -106), rotation: Rotation.Portrait, serial: "L1");
        Api.Add(Middle, "Middle", "DisplayPort", 3440, 1440, 175, new(0, 0), hdr: true, hdrOn: true, serial: "M1");
        Api.Add(Right, "Right", "DisplayPort", 2560, 1440, 180, new(3440, 0), hdr: true, serial: "R1");
        Api.Add(Tv, "TV", "HDMI", 3840, 2160, 120, new(6000, 0), hdr: true, hdrOn: true, serial: "T1");
        Start();
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(Store), nameof(Coordinator), nameof(Guard))]
    public void Start()
    {
        Store = new Store(Folder);
        Coordinator = new DisplayCoordinator(Api, Store, Clock, Desktop, null);
        Coordinator.Reported += Reports.Add;
        Guard = new GuardService(Coordinator, Clock, Desktop, null);
        Guard.HiddenAgain += HiddenAgain.AddRange;
        Guard.AcceptedByUser += Accepted.AddRange;
        Guard.ReturnedAfterAbsence += Asked.Add;
    }

    public async Task StartAsync()
    {
        await Coordinator.StartAsync();
        await Guard.StartAsync();
    }

    public Task Do(DisplayAction action) => Coordinator.RunAsync(action, "Done", "Failed");

    public async Task OnlyTvAsync()
    {
        await StartAsync();
        await Do(new DisplayAction.HideAllExcept(Tv));
        await Coordinator.KeepAsync();
        Clock.Advance(3600);
        Assert.Equal([Tv], Active);
    }

    public string[] Active => [.. Api.Read().Active.Select(d => d.DevicePath).Order()];

    public string? Primary => Api.Read().Primary?.DevicePath;

    public KnownDisplay Known(string path) => Coordinator.View.State.Find(path)!;

    public static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 300 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "The expected state was not reached.");
    }

    /// <summary>Gives background work a chance to do something it should not do.</summary>
    public static Task Settle() => Task.Delay(100);

    public void Dispose()
    {
        // A background check may still be writing.
        for (var i = 0; Directory.Exists(Folder); i++)
        {
            try { Directory.Delete(Folder, recursive: true); }
            catch (IOException) when (i < 100) { Thread.Sleep(10); }
        }
    }
}
