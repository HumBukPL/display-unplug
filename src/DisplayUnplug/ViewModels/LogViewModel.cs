using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using DisplayUnplug.Core.Diagnostics;
using Activity = DisplayUnplug.Core.Diagnostics.Activity;

namespace DisplayUnplug.ViewModels;

internal sealed partial class LogRow(Activity activity) : ObservableObject
{
    public string? Operation => activity.Operation;
    public string Time { get; } = activity.Time.LocalDateTime.Date == DateTime.Today
        ? activity.Time.LocalDateTime.ToString("HH:mm:ss")
        : activity.Time.LocalDateTime.ToString("d MMM HH:mm");
    public LogLevel Level => activity.Level;
    public string Text => activity.Text;
    public string Details => activity.Details;

    [ObservableProperty] public partial bool IsOpen { get; set; }
}

internal sealed partial class LogViewModel(AppServices app) : ObservableObject, IDisposable
{
    private const string DefaultNote = "Stored only on this computer";

    private readonly DispatcherTimer _clear = new() { Interval = TimeSpan.FromSeconds(8) };
    private IReadOnlyList<LogRow> _all = [];

    public Page Origin { get; private set; }

    [ObservableProperty] public partial IReadOnlyList<LogRow> Rows { get; set; } = [];
    [ObservableProperty] public partial bool OnlyProblems { get; set; }
    [ObservableProperty] public partial string Note { get; set; } = DefaultNote;
    [ObservableProperty] public partial bool CanUndoClear { get; set; }

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>Raised to scroll to a row.</summary>
    public event Action<LogRow>? ShowRow;

    public void Open(string? operation, Page origin)
    {
        Origin = origin;
        Note = DefaultNote;
        OnlyProblems = false;
        app.Log.Flush();
        _all = ActivityLog.Read(app.Log.Files).Select(a => new LogRow(a)).ToList();
        Filter();
        if (operation is not null && Rows.FirstOrDefault(r => r.Operation == operation) is { } row)
        {
            row.IsOpen = true;
            ShowRow?.Invoke(row);
        }
    }

    public void Close() => ClearNow();

    public void Dispose() => ClearNow();

    partial void OnOnlyProblemsChanged(bool value) => Filter();

    partial void OnRowsChanged(IReadOnlyList<LogRow> value) => OnPropertyChanged(nameof(IsEmpty));

    private void Filter() => Rows = OnlyProblems ? _all.Where(r => r.Level != LogLevel.Info).ToList() : _all;

    [RelayCommand]
    private void ShowAll() => OnlyProblems = false;

    [RelayCommand]
    private void ShowProblems() => OnlyProblems = true;

    [RelayCommand]
    private static void Toggle(LogRow row) => row.IsOpen = !row.IsOpen;

    [RelayCommand]
    private async Task CopyReport()
    {
        app.Log.Flush();
        var info = SystemInfo.Read(SettingsViewModel.Version).ToJsonString();
        var displays = DisplayLogData.From(app.Coordinator.View.Now).ToJsonString();
        var files = app.Log.Files;
        var report = await Task.Run(() => ActivityLog.Report($"{info}\n{displays}", files));
        try
        {
            Clipboard.SetText(report);
            Note = "Report copied, without serial numbers or user name";
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            Note = "The clipboard is busy, try again";
        }
    }

    [RelayCommand]
    private void OpenFolder()
    {
        if (System.IO.Path.GetDirectoryName(app.Log.CurrentFile) is { } folder && System.IO.Directory.Exists(folder))
            Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
    }

    /// <summary>Files are deleted a few seconds later, so that it can be undone.</summary>
    [RelayCommand]
    private void Clear()
    {
        if (_all.Count == 0) return;
        Rows = [];
        CanUndoClear = true;
        Note = "Log cleared";
        _clear.Tick -= OnClear;
        _clear.Tick += OnClear;
        _clear.Start();
    }

    [RelayCommand]
    private void UndoClear()
    {
        _clear.Stop();
        CanUndoClear = false;
        Note = DefaultNote;
        Filter();
    }

    private void OnClear(object? sender, EventArgs e) => ClearNow();

    private void ClearNow()
    {
        if (!CanUndoClear) return;
        _clear.Stop();
        CanUndoClear = false;
        _all = [];
        Rows = [];
        Note = DefaultNote;
        app.Log.Clear();
    }
}
