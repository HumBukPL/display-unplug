using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using DisplayUnplug.Services;

namespace DisplayUnplug.Views;

internal sealed record Toast(string Title, string Text, TimeSpan Time, params (string Label, Action Run)[] Actions);

/// <summary>Quiet notification in the corner. It never takes the focus.</summary>
public partial class ToastWindow : Window
{
    private readonly DispatcherTimer _timer;

    internal ToastWindow(Toast toast)
    {
        InitializeComponent();
        Heading.Text = toast.Title;
        Message.Text = toast.Text;
        Message.Visibility = toast.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Actions.Visibility = toast.Actions.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (label, run) in toast.Actions)
        {
            var button = new Button { Content = label, Height = 32, Margin = new Thickness(4, 0, 4, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
            button.Click += (_, _) =>
            {
                Close();
                run();
            };
            Actions.Children.Add(button);
        }

        _timer = new DispatcherTimer { Interval = toast.Time };
        _timer.Tick += (_, _) => Close();
        _timer.Start();
        MouseEnter += (_, _) => _timer.Stop();
        MouseLeave += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
        ContentRendered += (_, _) =>
        {
            // Invisible until it is in the corner.
            Placement.Corner(this);
            Opacity = 1;
        };
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
