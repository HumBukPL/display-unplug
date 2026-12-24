using System.ComponentModel;
using DisplayUnplug.Core.Diagnostics;
using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Guard;
using DisplayUnplug.Core.Planning;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core;

/// <param name="ConfirmUntil">Set while the user has to confirm the new layout.</param>
/// <param name="Audio">Name of the current sound output. Null when there is none.</param>
public sealed record CoordinatorView(
    DisplayState State, DisplaySnapshot Now, IReadOnlyList<Configuration> Configurations,
    IReadOnlySet<Guid> ActiveConfigurations, bool CanUndo, bool Busy, DateTimeOffset? ConfirmUntil, string? Audio = null);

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
    private DisplayState? _saved;
    private string _operation = "";
    private string? _audio;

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
                new GoalItem(d.DevicePath, d.Name, d.Canvas, d.Settings!.Mode, d.Settings.Hdr)).ToList(), rollback.Primary, Exact: true);
            var restored = await GoBackAsync(new Earlier(_state, layout), operation);
            Report(restored
                ? new AppError("crashed", ErrorSeverity.Warning, "DisplayUnplug closed unexpectedly", "Your previous layout is back.")
                : AppError.RollbackFailed(), operation);
            if (restored) store.DeleteRollback();
        }
        SaveState();
    });

    /// <summary>Reads the displays again without changing them.</summary>
    public Task RefreshAsync() => ExclusiveAsync("Refresh", _ => { Refresh(); return Task.CompletedTask; }, quiet: true);

    /// <param name="doneTitle">What the activity log says, e.g. "LG TV hidden".</param>
    /// <param name="failureTitle">What to say when Windows refuses, e.g. "LG TV could not be hidden".</param>
    public Task RunAsync(DisplayAction action, string doneTitle, string failureTitle) => ExclusiveAsync(action.GetType().Name, async operation =>
    {
        // Rescue must also work while the confirmation is open. Anything else has to wait for an answer.
        var unanswered = _unconfirmed;
        if (unanswered is not null && action is not DisplayAction.ActivateAll) return;

        Refresh();
        Capture();
        StopConfirmation();
        await PerformAsync(ActionPlanner.Plan(action, _state, _now),
            action is DisplayAction.ActivateAll ? AppError.GpuLimit() : AppError.Rejected(failureTitle), operation, doneTitle, goBackTo: unanswered);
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
        var state = ExpectMissing(undo.State, undo.Layout) with { CleanExit = false };
        await PerformAsync(new ActionPlan(state, ActionPlanner.IsAlreadyDone(layout, _now) ? null : layout, hides || !_now.IsActive(layout.Primary)),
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

            // Until proven otherwise. The guard tries again later, so problems go only to the log.
            result = false;
            try
            {
                Refresh();
            }
            catch (Win32Exception e)
            {
                log?.Write(LogLevel.Warning, "guard", "Displays could not be read, trying again", new() { ["error"] = e.Message }, operation);
                return;
            }
            if (decide(_state, _now) is not { } decision)
            {
                result = null;
                return;
            }

            if (decision.Goal is null)
            {
                if (decision.AcceptedByUser.Count > 0)
                    log?.Write(LogLevel.Info, ActivityLog.Result, "Displays were turned on outside DisplayUnplug, keeping them on", null, operation);
                _state = decision.State;
                SaveState();
                result = true;
                return;
            }

            log?.Write(LogLevel.Info, "guard", decision.Reason, DisplayLogData.From(_now), operation);
            var before = new Earlier(_state, StateTracker.Exact(_now, _state));
            var outcome = await ApplySafelyAsync(decision.Goal, operation);
            if (outcome.Status == ApplyStatus.Applied)
            {
                Accept(decision.State, outcome.After!);
                log?.Write(LogLevel.Info, ActivityLog.Result, Describe(decision), null, operation);
                result = true;
            }
            else
            {
                if (outcome.Changed) await GoBackAsync(before, operation);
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
        var created = Configurations.Create(Guid.NewGuid(), Configurations.NextName(list), _state, _now, audio: _audio);
        return (created.Id, [.. list, created]);
    });

    public Task RenameConfigurationAsync(Guid id, string name) => EditConfigurationAsync(id, c => c with { Name = name });

    public Task SetShortcutAsync(Guid id, string? shortcut) => EditConfigurationAsync(id, c => c with { Shortcut = shortcut });

    public Task UpdateConfigurationAsync(Guid id) => EditConfigurationAsync(id, c =>
    {
        Refresh();
        Capture();
        return Configurations.Create(c.Id, c.Name, _state, _now, c.Shortcut, _audio ?? c.Audio);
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

    internal Task SetAudioAsync(string? name) => ExclusiveAsync("Audio", _ => { _audio = name; return Task.CompletedTask; }, quiet: true);

    /// <summary>Stores the current sound output in the configurations that are active now.</summary>
    internal Task RememberAudioAsync() => ExclusiveAsync("Audio", _ =>
    {
        if (_audio is not { } name || _unconfirmed is not null) return Task.CompletedTask;
        var updated = _configurations.Select(c => c.Audio != name && Configurations.IsActive(c, _state, _now) ? c with { Audio = name } : c).ToList();
        if (updated.SequenceEqual(_configurations)) return Task.CompletedTask;
        _configurations = updated;
        TrySave(() => store.Save(new ConfigurationList(_configurations)));
        return Task.CompletedTask;
    }, quiet: true);

    /// <summary>Removes a disconnected display from the list.</summary>
    public Task ForgetAsync(string devicePath) => ExclusiveAsync("Forget", _ =>
    {
        if (!_now.IsConnected(devicePath))
        {
            _state = _state with { Displays = _state.Displays.Where(d => d.DevicePath != devicePath).ToList() };
            SaveState();
        }
        return Task.CompletedTask;
    });

    public Task MarkCleanExitAsync() => ExclusiveAsync("Exit", async operation =>
    {
        // Nobody can confirm any more, so do not keep an unconfirmed layout.
        if (_unconfirmed is not null) await RevertCoreAsync(operation);
        _state = _state with { CleanExit = true };
        SaveState();
    }, quiet: true);

    /// <param name="goBackTo">Where to go when it fails, if not to the current layout: the user may not see that one.</param>
    private async Task PerformAsync(ActionPlan plan, AppError failure, string operation, string doneTitle, bool isUndo = false, Earlier? goBackTo = null)
    {
        if (plan.Refusal is not null)
        {
            Report(plan.Refusal, operation);
            return;
        }

        var before = goBackTo ?? new Earlier(_state, StateTracker.Exact(_now, _state));
        if (plan.Goal is null)
        {
            if (isUndo) _undo = null;
            else if (!plan.State.SameAs(_state))
            {
                _undo = before;
                log?.Write(LogLevel.Info, ActivityLog.Result, doneTitle, null, operation);
            }
            _state = plan.State;
            SaveState();
            DeleteRollback();
        }
        else
        {
            var rollback = new PendingRollback(before.State, before.Layout.Items.Select(i => new ConfigurationDisplay(
                i.DevicePath, i.Name, true, i.Canvas, new SavedSettings(i.Mode!, i.Hdr))).ToList(), before.Layout.Primary);
            TrySave(() => store.Save(rollback));

            var outcome = await ApplySafelyAsync(plan.Goal, operation);
            if (outcome.Status != ApplyStatus.Applied)
            {
                var restored = (!outcome.Changed && goBackTo is null) || await GoBackAsync(before, operation);
                if (restored) DeleteRollback();
                if (goBackTo is not null) _undo = null;
                Report(!restored ? AppError.RollbackFailed() : outcome.Status == ApplyStatus.NoAccess ? AppError.NoAccess() : failure, operation);
                return;
            }

            Accept(plan.State with { PreferredPrimary = plan.Goal.Primary }, outcome.After!);
            log?.Write(LogLevel.Info, ActivityLog.Result, doneTitle, null, operation);
            _undo = isUndo ? null : before;
            if (plan.NeedsConfirmation) AskForConfirmation(before);
            else DeleteRollback();
            foreach (var difference in outcome.Differences) Report(difference, operation);
        }
        if (plan.Notice is not null) Report(plan.Notice, operation);
    }

    /// <summary>No problem while applying may skip going back to the previous layout.</summary>
    private async Task<ApplyOutcome> ApplySafelyAsync(LayoutGoal goal, string operation)
    {
        try
        {
            return await _applier.ApplyAsync(goal, operation);
        }
        catch (Exception e)
        {
            log?.Write(LogLevel.Error, "apply", "Applying failed", new() { ["error"] = e.ToString() }, operation);
            return new(ApplyStatus.Rejected, Changed: true, null, []);
        }
    }

    private void Accept(DisplayState state, DisplaySnapshot after)
    {
        _state = state with { LastApplied = StateTracker.Positions(after) };
        Update(after);
        SaveState();
        LayoutApplied?.Invoke(after);
    }

    private async Task<bool> GoBackAsync(Earlier earlier, string operation)
    {
        try
        {
            Refresh();
            if (_now.Displays.Count == 0) return false;

            // Displays may have come and gone since then.
            var state = ExpectMissing(StateTracker.Merge(earlier.State, _now, out _), earlier.Layout);
            var layout = Connected(earlier.Layout) ?? StateTracker.Goal(state, _now, _now.Displays.Select(d => d.DevicePath),
                state.PreferredPrimary is { } p && _now.IsConnected(p) ? p : _now.Displays[0].DevicePath);
            var outcome = await _applier.ApplyAsync(layout, operation);
            if (outcome.Status == ApplyStatus.Applied)
            {
                Accept(state, outcome.After!);
                return true;
            }
            Refresh();
        }
        catch (Exception e)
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

    /// <summary>Displays that belong to the layout but are gone turn on when they return.</summary>
    private DisplayState ExpectMissing(DisplayState state, LayoutGoal layout) => state.Change(d =>
        !d.Hidden && !_now.IsConnected(d.DevicePath) && layout.Items.Any(i => i.DevicePath == d.DevicePath)
            ? d with { ActivatePending = true, LostAt = clock.Now } : d);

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
        if (await GoBackAsync(before, operation)) DeleteRollback();
        else Report(AppError.RollbackFailed(), operation);
        StopConfirmation();
        _undo = null;
    }

    private void Confirmed()
    {
        if (_unconfirmed is null) return;
        DeleteRollback();
        StopConfirmation();
    }

    private void StopConfirmation()
    {
        _unconfirmed = null;
        _confirmUntil = null;
        _confirmTimer?.Cancel();
        _confirmTimer = null;
    }

    private void Refresh() => Update(api.Read());

    private void Update(DisplaySnapshot now)
    {
        if (!now.Displays.SequenceEqual(_now.Displays))
            log?.Write(LogLevel.Info, "displays", "Displays changed", DisplayLogData.From(now), _operation);
        _now = now;
        var merged = StateTracker.Merge(_state, _now, out var renamed);
        if (renamed.Count > 0)
        {
            _configurations = _configurations.Select(c => Configurations.Rename(c, renamed)).ToList();
            TrySave(() => store.Save(new ConfigurationList(_configurations)));
        }
        _state = merged;
    }

    /// <summary>Only before actions of the app: a game may be using a temporary resolution.</summary>
    private void Capture()
    {
        if (!desktop.GameRunning) _state = StateTracker.Capture(_state, _now);
    }

    private void SaveState()
    {
        if (_saved is { } saved && saved.SameAs(_state) && saved.CleanExit == _state.CleanExit && saved.LastApplied == _state.LastApplied) return;
        TrySave(() =>
        {
            store.Save(_state);
            _saved = _state;
        });
    }

    private void DeleteRollback() => TrySave(store.DeleteRollback);

    /// <summary>A full disk must never stop a change of displays halfway, or the rescue.</summary>
    private void TrySave(Action save)
    {
        try
        {
            save();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            log?.Write(LogLevel.Error, "storage", "Saving failed", new() { ["error"] = e.ToString() }, _operation);
            Report(new AppError("save-failed", ErrorSeverity.Error, "Settings could not be saved", "Check that the disk is not full."), _operation);
        }
    }

    private Task EditConfigurationAsync(Guid id, Func<Configuration, Configuration> edit) =>
        ChangeConfigurationsAsync(list => (id, list.Select(c => c.Id == id ? edit(c) : c).ToList()));

    private async Task<Guid> ChangeConfigurationsAsync(Func<IReadOnlyList<Configuration>, (Guid, IReadOnlyList<Configuration>)> change)
    {
        var id = Guid.Empty;
        await ExclusiveAsync("Configurations", _ =>
        {
            (id, _configurations) = change(_configurations);
            TrySave(() => store.Save(new ConfigurationList(_configurations)));
            SaveState();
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
                _operation = operation;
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
        catch (Exception e)
        {
            // Closing the app now would leave the displays without a guard and a way back.
            log?.Write(LogLevel.Error, "app", "Unexpected problem", new() { ["error"] = e.ToString() }, operation);
            Report(new AppError("unexpected", ErrorSeverity.Error, "Something went wrong", "The action did not finish. See the details."), operation);
        }
        finally
        {
            _busy = false;
            try
            {
                Publish();
            }
            finally
            {
                _lock.Release();
            }
        }
        Changed?.Invoke();
    }

    private void Publish()
    {
        var active = _configurations.Where(c => Configurations.IsActive(c, _state, _now)).Select(c => c.Id).ToHashSet();
        View = new CoordinatorView(_state, _now, _configurations, active, _undo is not null, _busy, _confirmUntil, _audio);
        if (_busy) Changed?.Invoke();
    }
}
