using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using DisplayUnplug.ViewModels;

namespace DisplayUnplug.Views;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;

    internal MainWindow(MainViewModel model)
    {
        InitializeComponent();
        DataContext = _model = model;
        model.PropertyChanged += OnModelChanged;
    }

    protected override void OnClosed(EventArgs e)
    {
        _model.PropertyChanged -= OnModelChanged;
        _model.Dispose();
        base.OnClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (!e.Handled && e.Key is Key.Escape or Key.BrowserBack && _model.Page != Page.Displays)
        {
            _model.GoBackCommand.Execute(null);
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.NoticeCount)) Counter.Text = _model.NoticeCount > 1 ? $" ({_model.NoticeCount})" : "";
        if (e.PropertyName != nameof(MainViewModel.Page) || !SystemParameters.ClientAreaAnimation) return;
        UIElement page = _model.Page switch { Page.Settings => SettingsPage, Page.Log => LogPage, _ => DisplaysPage };
        page.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150)));
    }
}
