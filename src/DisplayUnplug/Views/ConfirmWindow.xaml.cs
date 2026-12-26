using System.ComponentModel;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using DisplayUnplug.Core;
using DisplayUnplug.Services;

namespace DisplayUnplug.Views;

/// <summary>Asks on the new primary display. The coordinator does the countdown, this only shows it.</summary>
public partial class ConfirmWindow : Window
{
    private readonly DisplayCoordinator _coordinator;
    private readonly DateTimeOffset _until;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(200) };
    private bool _answered;

    public ConfirmWindow(DisplayCoordinator coordinator, DateTimeOffset until)
    {
        InitializeComponent();
        (_coordinator, _until) = (coordinator, until);
        _timer.Tick += (_, _) => ShowTime();
        ShowTime();
        _timer.Start();
        var left = TimeLeft;
        Bar.BeginAnimation(RangeBase.ValueProperty, new DoubleAnimation(left.TotalSeconds, 0, left));
        ContentRendered += (_, _) =>
        {
            if (_answered) return;
            Placement.Center(this);
            Activate();
        };
    }

    /// <summary>Closes the window without giving an answer.</summary>
    public void Finish()
    {
        _answered = true;
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        _timer.Stop();
        if (!_answered) _ = _coordinator.RevertAsync();
        _answered = true;
        base.OnClosing(e);
    }

    private TimeSpan TimeLeft => _until - DateTimeOffset.UtcNow is var left && left > TimeSpan.Zero ? left : TimeSpan.Zero;

    private void ShowTime()
    {
        var seconds = (int)Math.Ceiling(TimeLeft.TotalSeconds);
        Seconds.Text = seconds == 1 ? "1 second" : $"{seconds} seconds";
    }

    private void OnKeep(object sender, RoutedEventArgs e)
    {
        _answered = true;
        _ = _coordinator.KeepAsync();
        Close();
    }

    private void OnRevert(object sender, RoutedEventArgs e) => Close();
}
