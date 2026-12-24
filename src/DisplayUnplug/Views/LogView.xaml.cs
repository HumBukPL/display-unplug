using System.Windows.Controls;
using DisplayUnplug.ViewModels;

namespace DisplayUnplug.Views;

public partial class LogView : UserControl
{
    public LogView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.Log.ShowRow -= ScrollTo;
            if (e.NewValue is MainViewModel model) model.Log.ShowRow += ScrollTo;
        };
    }

    private void ScrollTo(LogRow row) => List.ScrollIntoView(row);
}
