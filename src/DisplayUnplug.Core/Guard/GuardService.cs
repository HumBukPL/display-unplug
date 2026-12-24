using System.Text.Json.Nodes;
using DisplayUnplug.Core.Diagnostics;
using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Guard;

/// <summary>Runs the guard policy after display events. Does nothing between events.</summary>
public sealed class GuardService
{
    private static readonly TimeSpan CauseWindow = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan InputCheckInterval = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WakeInput = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan SwitchOffInput = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30)];

    private readonly DisplayCoordinator _coordinator;
    private readonly IClock _clock;
    private readonly IDesktop _desktop;
    private readonly FileLog? _log;
    private readonly SemaphoreSlim _checking = new(1, 1);

    private DisplaySnapshot? _before;
    private DateTimeOffset _lastCause = DateTimeOffset.MinValue;
    private DateTimeOffset _retryAfter = DateTimeOffset.MinValue;
    private readonly Dictionary<string, DateTimeOffset> _connectedSince = [];
    private readonly List<GuardCorrection> _corrections = [];
    private HashSet<string> _fallback = [];
    private DateTimeOffset? _firstInput;
    private string? _askedAbout;
    private bool _afterCrash;
    private bool _confirming;
    private bool _causeWhileConfirming;
    private bool _watchingInput;
    private int _failures;
    private int _waiting;
    private int _version;

    public GuardService(DisplayCoordinator coordinator, IClock clock, IDesktop desktop, FileLog? log)
    {
        (_coordinator, _clock, _desktop, _log) = (coordinator, clock, desktop, log);
        _coordinator.LayoutApplied += after => _before = after;
        _coordinator.Changed += CheckAfterConfirmation;
    }

    /// <summary>Events are ignored while the user has to confirm a layout, so look again afterwards.</summary>
    private void CheckAfterConfirmation()
    {
        var confirming = _coordinator.View.ConfirmUntil is not null;
        var ended = _confirming && !confirming;
        _confirming = confirming;
        if (!ended) return;
        var cause = _causeWhileConfirming;
        _causeWhileConfirming = false;
        _ = NotifyAsync(cause);
    }

    /// <summary>When off, new displays are still noticed but nothing is changed.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Displays are asleep, or the session is locked or remote.</summary>
    public bool Paused { get; private set; }

    public event Action<IReadOnlyList<string>>? HiddenAgain;
    public event Action<IReadOnlyList<string>>? AcceptedByUser;
    public event Action<string>? ReturnedAfterAbsence;

    public Task StartAsync()
    {
        _afterCrash = _coordinator.CrashedLastTime;
        return NotifyAsync(systemCause: true);
    }

    public Task PauseAsync(bool paused)
    {
        // The end of a pause always counts: the app may have started on a locked screen.
        if (Paused && paused) return Task.CompletedTask;
        Paused = paused;
        _retryAfter = DateTimeOffset.MinValue;
        return paused ? Task.CompletedTask : NotifyAsync(systemCause: true);
    }

    /// <summary>Call after every display event.</summary>
    /// <param name="systemCause">The event cannot come from the user, e.g. a device arrival or a resume.</param>
    public async Task NotifyAsync(bool systemCause)
    {
        if (systemCause)
        {
            _lastCause = _clock.Now;
            if (_confirming) _causeWhileConfirming = true;
        }

        // One waiting check is enough: it reads the newest state anyway.
        if (Interlocked.Exchange(ref _waiting, 1) == 1) return;
        await CheckAsync(settled: false).ConfigureAwait(false);
    }

    private async Task CheckAsync(bool settled)
    {
        await _checking.WaitAsync().ConfigureAwait(false);
        Interlocked.Exchange(ref _waiting, 0);
        TimeSpan? again = null;
        var settleFirst = false;
        try
        {
            if (Paused) return;
            _version++;
            GuardDecision? decision = null;
            GuardInput? input = null;
            var result = await _coordinator.GuardAsync((state, now) =>
            {
                var time = _clock.Now;
                var cause = time - _lastCause <= CauseWindow;
                var sameDisplays = _before is not null && Paths(_before).SetEquals(Paths(now));

                // Without a system cause it may be Win+P, which can turn on displays one by one.
                if (!settled && !cause && sameDisplays)
                {
                    settleFirst = true;
                    return null;
                }

                if (TrackConnections(now, time))
                {
                    _failures = 0;
                    _retryAfter = DateTimeOffset.MinValue;
                }

                // Off means no corrections, but "turn on when connected" was asked for by the user.
                if (!Enabled && !state.Displays.Any(d => d.ActivatePending && d.LostAt is null && now.IsConnected(d.DevicePath)))
                {
                    _before = now;
                    return null;
                }
                if (time < _retryAfter)
                {
                    again = _retryAfter - time;
                    return null;
                }

                input = CreateInput(state, now, time, cause);
                decision = GuardPolicy.Decide(input);
                return decision;
            }).ConfigureAwait(false);

            if (result == false)
            {
                // Then wait for the next event. A change of connected displays starts from the beginning.
                var delay = RetryDelays[Math.Min(_failures, RetryDelays.Length - 1)];
                _retryAfter = _clock.Now + delay;
                again = _failures++ < RetryDelays.Length ? delay : null;
                return;
            }
            if (decision is null || input is null) return;
            _afterCrash = false;
            again = decision.CheckAgainIn;
            Remember(decision, input);
        }
        finally
        {
            _checking.Release();
            if (settleFirst) _ = CheckLaterAsync(SettleTime, settled: true);
            else if (again is { } delay) _ = CheckLaterAsync(delay, settled: true);
        }
    }

    private async Task CheckLaterAsync(TimeSpan delay, bool settled)
    {
        var version = _version;
        await _clock.Delay(delay).ConfigureAwait(false);

        // A newer check has already seen a newer state.
        if (version == _version) await CheckAsync(settled).ConfigureAwait(false);
    }

    private GuardInput CreateInput(DisplayState state, DisplaySnapshot now, DateTimeOffset time, bool cause)
    {
        SampleInput(state);
        var used = _firstInput is { } first && state.Displays.Any(d => d.LostAt is not null
            && first <= _connectedSince.GetValueOrDefault(d.DevicePath, time) - WakeInput);
        return new GuardInput(state, now, _before, time, cause,
            new Dictionary<string, DateTimeOffset>(_connectedSince), _corrections.ToList(),
            _fallback, used, _askedAbout, _afterCrash, Enabled);
    }

    private void Remember(GuardDecision decision, GuardInput input)
    {
        // After a correction the coordinator has already reported the new layout.
        if (decision.Goal is null) _before = input.Now;
        _failures = 0;
        _corrections.RemoveAll(c => input.Time - c.Time > GuardPolicy.RepeatWindow);
        foreach (var path in decision.HiddenAgain) _corrections.Add(new(path, input.Time, input.SystemCause));

        TrackFallback(decision.State, input.Now, decision.Goal is null);
        if (decision.AskAbout is not null) _askedAbout = decision.AskAbout;

        if (decision.HiddenAgain.Count > 0 || decision.AcceptedByUser.Count > 0 || decision.AskAbout is not null)
        {
            _log?.Write(LogLevel.Info, "guard", decision.Reason, new JsonObject
            {
                ["systemCause"] = input.SystemCause,
                ["hidden"] = Ids(decision.HiddenAgain),
                ["accepted"] = Ids(decision.AcceptedByUser),
                ["ask"] = decision.AskAbout is { } ask ? Redactor.DevicePath(ask) : null,
            });
        }

        // The first corrections of an unstable connection are worth a message, the rest is noise.
        var news = decision.HiddenAgain.Where(p => _corrections.Count(c => c.DevicePath == p) == 1).ToList();
        if (news.Count > 0) HiddenAgain?.Invoke(news);
        if (decision.AcceptedByUser.Count > 0) AcceptedByUser?.Invoke(decision.AcceptedByUser);
        if (decision.AskAbout is not null) ReturnedAfterAbsence?.Invoke(decision.AskAbout);
    }

    /// <returns>True when a display was connected or disconnected since the last check.</returns>
    private bool TrackConnections(DisplaySnapshot now, DateTimeOffset time)
    {
        var connected = Paths(now);
        var changed = !connected.SetEquals(_connectedSince.Keys);
        foreach (var path in connected) _connectedSince.TryAdd(path, time);
        foreach (var path in _connectedSince.Keys.Where(p => !connected.Contains(p)).ToList()) _connectedSince.Remove(path);
        if (_askedAbout is not null && !connected.Contains(_askedAbout)) _askedAbout = null;
        return changed;
    }

    /// <summary>Remembers which hidden displays are on only because the right one is gone.</summary>
    private void TrackFallback(DisplayState state, DisplaySnapshot now, bool unchanged)
    {
        if (state.Displays.All(d => d.LostAt is null))
        {
            _fallback = [];
            _firstInput = null;
            _askedAbout = null;
            return;
        }

        var on = state.Displays.Where(d => now.IsActive(d.DevicePath)).ToList();
        if (unchanged && on.Count > 0 && on.All(d => d.Hidden)) _fallback = on.Select(d => d.DevicePath).ToHashSet();
        if (_fallback.Count > 0 && _firstInput is null && !_watchingInput)
        {
            _watchingInput = true;
            _ = WatchInputAsync();
        }
    }

    /// <summary>Looks for input only while a display is missing, and only until the first one.</summary>
    private async Task WatchInputAsync()
    {
        while (_fallback.Count > 0 && _firstInput is null)
        {
            await _clock.Delay(InputCheckInterval).ConfigureAwait(false);
            await _checking.WaitAsync().ConfigureAwait(false);
            SampleInput(_coordinator.View.State);
            _checking.Release();
        }
        _watchingInput = false;
    }

    private void SampleInput(DisplayState state)
    {
        if (_firstInput is not null || _fallback.Count == 0) return;
        var lost = state.Displays.Where(d => d.LostAt is not null).Select(d => d.LostAt!.Value).DefaultIfEmpty(DateTimeOffset.MaxValue).Min();
        var input = _desktop.LastInput;

        // Ignore the input that switched the display off.
        if (lost < DateTimeOffset.MaxValue && input > lost + SwitchOffInput) _firstInput = input;
    }

    private static HashSet<string> Paths(DisplaySnapshot snapshot) => snapshot.Displays.Select(d => d.DevicePath).ToHashSet();

    private static JsonArray Ids(IEnumerable<string> paths) => new(paths.Select(p => (JsonNode)JsonValue.Create(Redactor.DevicePath(p))).ToArray());
}
