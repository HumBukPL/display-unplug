using System.ComponentModel;
using DisplayUnplug.Core.Diagnostics;
using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Guard;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core;

/// <param name="ConfirmUntil">Set while the user has to confirm the new layout.</param>
public sealed record CoordinatorView(
    DisplayState State, DisplaySnapshot Now, IReadOnlyList<Configuration> Configurations,
    IReadOnlySet<Guid> ActiveConfigurations, bool CanUndo, bool Busy, DateTimeOffset? ConfirmUntil);

/// <summary>The only place that changes displays. Runs one operation at a time.</summary>
public sealed class DisplayCoordinator(IDisplayApi api, Store store, IClock clock, IDesktop desktop, FileLog? log)
{
    public static readonly TimeSpan ConfirmTime = TimeSpan.FromSeconds(15);

    private sealed record Earlier(DisplayState State, LayoutGoal Layout);

    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly LayoutApplier _applier = new(api, clock, log);
    private DisplayState _state = DisplayState.Empty;
    private DisplaySnapshot _now = new([]);
    private IReadOnlyList<Configuration> _configurations = [];
    private Earlier? _undo;
    private Earlier? _unconfirmed;
    private DateTimeOffset? _confirmUntil;
    private CancellationTokenSource? _confirmTimer;
    private bool _busy;

    public CoordinatorView View { get; private set; } =
        new(DisplayState.Empty, new([]), [], new HashSet<Guid>(), false, false, null);

    /// <summary>The last session ended without <see cref="MarkCleanExit"/>.</summary>
    public bool CrashedLastTime { get; private set; }

    /// <summary>Raised on any thread after <see cref="View"/> changed.</summary>
    public event Action? Changed;

    public event Action<AppError>? Reported;

    /// <summary>An operation of the app finished and this is the new layout.</summary>
    public event Action<DisplaySnapshot>? LayoutApplied;

    /// <summary>Loads the state and restores the layout if the app died during a change.</summary>
    public Task StartAsync() => ExclusiveAsync("Start", async operation =>
    {
        _state = store.LoadDisplays();
        _configurations = store.LoadConfigurations().Items;
        CrashedLastTime = !_state.CleanExit;
        _state = _state with { CleanExit = false };
        var rollback = store.LoadRollback();
        if (store.WasReset)
            Report(new AppError("settings-reset", ErrorSeverity.Warning, "Settings were reset", "The file was damaged. A copy was kept."), operation);

        Refresh();
        if (rollback is not null)
        {
            log?.Write(LogLevel.Warning, "app", "The app closed during a change, restoring the layout", null, operation);
            _state = rollback.State with { CleanExit = false };
            Refresh();
            var layout = new LayoutGoal(rollback.Layout.Where(d => d.Settings is not null).Select(d =>
                new GoalItem(d.DevicePath, d.Name, d.Canvas, d.Settings!.Mode, d.Settings.Hdr, d.Settings.Profiles)).ToList(), rollback.Primary, Exact: true);
            var restored = await GoBackAsync(new Earlier(_state, layout), operation);
            Report(restored
                ? new AppError("crashed", ErrorSeverity.Warning, "DisplayUnplug closed unexpectedly", "Your previous layout is back.")
                : AppError.RollbackFailed(), operation);
            if (restored) store.DeleteRollback();
        }
        store.Save(_state);
    });

    /// <summary>Reads the displays again without changing them.</summary>
    public Task RefreshAsync() => ExclusiveAsync("Refresh", _ => { Refresh(); return Task.CompletedTask; }, quiet: true);

    /// <param name="doneTitle">What the activity log says, e.g. "LG TV hidden".</param>
    /// <param name="failureTitle">What to say when Windows refuses, e.g. "LG TV could not be hidden".</param>
    public Task RunAsync(DisplayAction action, string doneTitle, string failureTitle) => ExclusiveAsync(action.GetType().Name, async operation =>
    {
        // Rescue must also work while the confirmation is open. Anything else has to wait for an answer.
        if (_unconfirmed is not null)
        {
            if (action is not DisplayAction.ActivateAll) return;
            Confirmed();
        }

        Refresh();
        Capture();
        await PerformAsync(ActionPlanner.Plan(action, _state, _now),
            action is DisplayAction.ActivateAll ? AppError.GpuLimit() : AppError.Rejected(failureTitle), operation, doneTitle);
    });

    public Task UndoAsync() => ExclusiveAsync("Undo", async operation =>
    {
        if (_undo is not { } undo || _unconfirmed is not null) return;
        Refresh();
        Capture();
        var layout = Connected(undo.Layout);
        if (layout is null)
        {
            Report(new AppError("undo-missing", ErrorSeverity.Warning, "Nothing to go back to", "The earlier displays are no longer connected."), operation);
            return;
        }
        var hides = _now.Active.Any(d => layout.Items.All(i => i.DevicePath != d.DevicePath));
        var state = undo.State with { CleanExit = false };
        await PerformAsync(new ActionPlan(state, layout, hides || !_now.IsActive(layout.Primary)),
            AppError.Rejected("The change could not be undone"), operation, "Last change undone", isUndo: true);
    });

    /// <summary>The user sees the new layout and wants to keep it.</summary>
    public Task KeepAsync() => ExclusiveAsync("Keep", _ => { Confirmed(); return Task.CompletedTask; });

    public Task RevertAsync() => ExclusiveAsync("Revert", RevertCoreAsync);

    /// <summary>Runs a guard decision under the same lock as everything else.</summary>
    /// <returns>False when the layout could not be corrected. Null when the guard has to wait.</returns>
    internal async Task<bool?> GuardAsync(Func<DisplayState, DisplaySnapshot, GuardDecision?> decide)
    {
        bool? result = null;
        await ExclusiveAsync("Guard", async operation =>
        {
            if (_unconfirmed is not null) return;
            Refresh();
            if (decide(_state, _now) is not { } decision) return;

            result = true;
            if (decision.Goal is null)
            {
                if (decision.AcceptedByUser.Count > 0)
                    log?.Write(LogLevel.Info, ActivityLog.Result, "Displays were turned on outside DisplayUnplug, keeping them on", null, operation);
                if (_state != decision.State) store.Save(decision.State);
                _state = decision.State;
                return;
            }

            log?.Write(LogLevel.Info, "guard", decision.Reason, DisplayLogData.From(_now), operation);
            var before = StateTracker.Exact(_now, _state);
            var outcome = await _applier.ApplyAsync(decision.Goal, operation);
            if (outcome.Status == ApplyStatus.Applied)
            {
                Accept(decision.State, outcome.After!);
                log?.Write(LogLevel.Info, ActivityLog.Result, Describe(decision), null, operation);
            }
            else
            {
                result = false;
                if (outcome.Changed) await GoBackAsync(new Earlier(_state, before), operation);
                log?.Write(LogLevel.Warning, "guard", "The correction failed", null, operation);
            }
        }, quiet: true);
        return result;
    }

    private static string Describe(GuardDecision decision)
    {
        var names = string.Join(", ", decision.HiddenAgain.Select(p => decision.State.Find(p)!.Name));
        return names.Length > 0 ? $"{names} hidden again" : "Displays restored after one came back";
    }

    public Task<Guid> SaveConfigurationAsync() => ChangeConfigurationsAsync(list =>
    {
        Refresh();
        Capture();
        var created = Configurations.Create(Guid.NewGuid(), Configurations.NextName(list), _state, _now);
        return (created.Id, [.. list, created]);
    });

    public Task RenameConfigurationAsync(Guid id, string name) => EditConfigurationAsync(id, c => c with { Name = name });

    public Task SetShortcutAsync(Guid id, string? shortcut) => EditConfigurationAsync(id, c => c with { Shortcut = shortcut });

    public Task UpdateConfigurationAsync(Guid id) => EditConfigurationAsync(id, c =>
    {
        Refresh();
        Capture();
        return Configurations.Create(c.Id, c.Name, _state, _now, c.Shortcut);
    });

    public Task DeleteConfigurationAsync(Guid id) =>
        ChangeConfigurationsAsync(list => (id, list.Where(c => c.Id != id).ToList()));

    /// <summary>Brings back a deleted configuration at its old place.</summary>
    public Task RestoreConfigurationAsync(Configuration configuration, int index) => ChangeConfigurationsAsync(list =>
    {
        var copy = list.ToList();
        copy.Insert(Math.Clamp(index, 0, copy.Count), configuration);
        return (configuration.Id, copy);
    });

    /// <summary>Removes a disconnected display from the list.</summary>
    public Task ForgetAsync(string devicePath) => ExclusiveAsync("Forget", _ =>
    {
        if (!_now.IsConnected(devicePath))
        {
            _state = _state with { Displays = _state.Displays.Where(d => d.DevicePath != devicePath).ToList() };
            store.Save(_state);
        }
        return Task.CompletedTask;
    });

    public Task MarkCleanExitAsync() => ExclusiveAsync("Exit", async operation =>
    {
        // Nobody can confirm any more, so do not keep an unconfirmed layout.
        if (_unconfirmed is not null) await RevertCoreAsync(operation);
        _state = _state with { CleanExit = true };
        store.Save(_state);
    }, quiet: true);

    private async Task PerformAsync(ActionPlan plan, AppError failure, string operation, string doneTitle, bool isUndo = false)
    {
        if (plan.Refusal is not null)
        {
            Report(plan.Refusal, operation);
            return;
        }

        if (plan.Goal is null)
        {
            _state = plan.State;
            store.Save(_state);
        }
        else
        {
            var before = new Earlier(_state, StateTracker.Exact(_now, _state));
            store.Save(new PendingRollback(before.State, before.Layout.Items.Select(i => new ConfigurationDisplay(
                i.DevicePath, i.Name, true, i.Canvas, new SavedSettings(i.Mode!, i.Hdr, i.Profiles))).ToList(), before.Layout.Primary));

            ApplyOutcome outcome;
            try
            {
                outcome = await _applier.ApplyAsync(plan.Goal, operation);
            }
            catch (Win32Exception e)
            {
                log?.Write(LogLevel.Error, "apply", "Applying failed", new() { ["error"] = e.ToString() }, operation);
                outcome = new(ApplyStatus.Rejected, Changed: true, null, []);
            }

            if (outcome.Status != ApplyStatus.Applied)
            {
                var restored = !outcome.Changed || await GoBackAsync(before, operation);
                if (restored) store.DeleteRollback();
                Report(!restored ? AppError.RollbackFailed() : outcome.Status == ApplyStatus.NoAccess ? AppError.NoAccess() : failure, operation);
                return;
            }

            Accept(plan.State with { PreferredPrimary = plan.Goal.Primary }, outcome.After!);
            log?.Write(LogLevel.Info, ActivityLog.Result, doneTitle, null, operation);
            _undo = isUndo ? null : before;
            if (plan.NeedsConfirmation) AskForConfirmation(before);
            else store.DeleteRollback();
            foreach (var difference in outcome.Differences) Report(difference, operation);
        }
        if (plan.Notice is not null) Report(plan.Notice, operation);
    }

    private void Accept(DisplayState state, DisplaySnapshot after)
    {
        _now = after;
        _state = state with { LastApplied = StateTracker.Positions(after) };
        store.Save(_state);
        LayoutApplied?.Invoke(after);
    }

    private async Task<bool> GoBackAsync(Earlier earlier, string operation)
    {
        try
        {
            _now = api.Read();
            var layout = Connected(earlier.Layout)
                ?? StateTracker.Goal(earlier.State, _now, _now.Displays.Select(d => d.DevicePath), _now.Displays[0].DevicePath);
            var outcome = await _applier.ApplyAsync(layout, operation);
            if (outcome.Status == ApplyStatus.Applied)
            {
                Accept(earlier.State, outcome.After!);
                return true;
            }
            _now = api.Read();
        }
        catch (Win32Exception e)
        {
            log?.Write(LogLevel.Error, "apply", "Restoring failed", new() { ["error"] = e.ToString() }, operation);
        }
        log?.Write(LogLevel.Error, "apply", "The previous layout could not be restored", null, operation);
        return false;
    }

    /// <summary>The same layout without displays that are gone. Null when nothing is left.</summary>
    private LayoutGoal? Connected(LayoutGoal layout)
    {
        var items = layout.Items.Where(i => _now.IsConnected(i.DevicePath)).ToList();
        if (items.Count == 0) return null;
        if (items.Count == layout.Items.Count) return layout;
        var primary = items.Any(i => i.DevicePath == layout.Primary) ? layout.Primary : items[0].DevicePath;
        return new LayoutGoal(items, primary);
    }

    private void AskForConfirmation(Earlier before)
    {
        _unconfirmed = before;
        _confirmUntil = clock.Now + ConfirmTime;
        _confirmTimer = new CancellationTokenSource();
        _ = RevertLaterAsync(_confirmTimer.Token);
    }

    private async Task RevertLaterAsync(CancellationToken cancel)
    {
        try
        {
            await clock.Delay(ConfirmTime, cancel).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await ExclusiveAsync("Revert", operation => cancel.IsCancellationRequested ? Task.CompletedTask : RevertCoreAsync(operation));
    }

    private async Task RevertCoreAsync(string operation)
    {
        if (_unconfirmed is not { } before) return;
        log?.Write(LogLevel.Info, ActivityLog.Result, "Layout not confirmed, going back", null, operation);
        if (await GoBackAsync(before, operation)) store.DeleteRollback();
        else Report(AppError.RollbackFailed(), operation);
        StopConfirmation();
        _undo = null;
    }

    private void Confirmed()
    {
        if (_unconfirmed is null) return;
        store.DeleteRollback();
        StopConfirmation();
    }

    private void StopConfirmation()
    {
        _unconfirmed = null;
        _confirmUntil = null;
        _confirmTimer?.Cancel();
        _confirmTimer = null;
    }

    private void Refresh()
    {
        _now = api.Read();
        var merged = StateTracker.Merge(_state, _now, out var renamed);
        if (renamed.Count > 0)
        {
            _configurations = _configurations.Select(c => Configurations.Rename(c, renamed)).ToList();
            store.Save(new ConfigurationList(_configurations));
        }
        _state = merged;
    }

    /// <summary>Only before actions of the app: a game may be using a temporary resolution.</summary>
    private void Capture()
    {
        if (!desktop.GameRunning) _state = StateTracker.Capture(_state, _now, api.ReadColorProfiles);
    }

    private Task EditConfigurationAsync(Guid id, Func<Configuration, Configuration> edit) =>
        ChangeConfigurationsAsync(list => (id, list.Select(c => c.Id == id ? edit(c) : c).ToList()));

    private async Task<Guid> ChangeConfigurationsAsync(Func<IReadOnlyList<Configuration>, (Guid, IReadOnlyList<Configuration>)> change)
    {
        var id = Guid.Empty;
        await ExclusiveAsync("Configurations", _ =>
        {
            (id, _configurations) = change(_configurations);
            store.Save(new ConfigurationList(_configurations));
            store.Save(_state);
            return Task.CompletedTask;
        }, quiet: true);
        return id;
    }

    private void Report(AppError error, string operation)
    {
        var level = error.Severity switch { ErrorSeverity.Error => LogLevel.Error, ErrorSeverity.Warning => LogLevel.Warning, _ => LogLevel.Info };
        log?.Write(level, ActivityLog.Result, $"{error.Title}. {error.Text}", null, operation);
        Reported?.Invoke(error with { Operation = operation });
    }

    /// <param name="quiet">Do not show the app as busy, e.g. for reading only.</param>
    private async Task ExclusiveAsync(string name, Func<string, Task> work, bool quiet = false)
    {
        var operation = $"{name}-{Guid.NewGuid().ToString("N")[..8]}";
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            // System calls can block for seconds, so never run them on the caller's thread.
            await Task.Run(async () =>
            {
                if (!quiet)
                {
                    _busy = true;
                    Publish();
                }
                await work(operation).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        catch (Win32Exception e)
        {
            log?.Write(LogLevel.Error, "displays", "Reading displays failed", new() { ["error"] = e.ToString() }, operation);
            Report(AppError.ReadFailed(), operation);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Write(LogLevel.Error, "storage", "Saving failed", new() { ["error"] = e.ToString() }, operation);
            Report(new AppError("save-failed", ErrorSeverity.Error, "Settings could not be saved", "Check that the disk is not full."), operation);
        }
        finally
        {
            _busy = false;
            Publish();
            _lock.Release();
        }
        Changed?.Invoke();
    }

    private void Publish()
    {
        var active = _configurations.Where(c => Configurations.IsActive(c, _state, _now)).Select(c => c.Id).ToHashSet();
        View = new CoordinatorView(_state, _now, _configurations, active, _undo is not null, _busy, _confirmUntil);
        if (_busy) Changed?.Invoke();
    }
}
