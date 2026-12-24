using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using DisplayUnplug.ViewModels;

namespace DisplayUnplug.Views;

public partial class DisplaysView : UserControl
{
    public DisplaysView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel old) old.PropertyChanged -= OnModelChanged;
            if (e.NewValue is MainViewModel model) model.PropertyChanged += OnModelChanged;
        };
    }

    private MainViewModel Model => (MainViewModel)DataContext;

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.NoticeCount)) Counter.Text = Model.NoticeCount > 1 ? $" ({Model.NoticeCount})" : "";
    }

    private void OnAreaSizeChanged(object sender, SizeChangedEventArgs e) => Model.Resize(e.NewSize);

    /// <summary>Arrow keys move the focus, and the selection follows it.</summary>
    private void OnTileFocused(object sender, KeyboardFocusChangedEventArgs e) => SelectTile(sender);

    private void OnTileMenu(object sender, ContextMenuEventArgs e) => SelectTile(sender);

    private void SelectTile(object sender)
    {
        if (sender is FrameworkElement { DataContext: TileViewModel { IsSelected: false } tile }) Model.SelectCommand.Execute(tile);
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnEditorVisible(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is not true) return;
        var editor = (TextBox)sender;

        // The menu that started editing still holds the focus.
        Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, () =>
        {
            editor.GetBindingExpression(TextBox.TextProperty)?.UpdateTarget();
            editor.Focus();
            editor.SelectAll();
        });
    }

    private void OnEditorKey(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        Finish((TextBox)sender, save: e.Key == Key.Enter);
        e.Handled = true;
    }

    private void OnEditorLeft(object sender, KeyboardFocusChangedEventArgs e) => Finish((TextBox)sender, save: true);

    private void Finish(TextBox editor, bool save)
    {
        if (editor.DataContext is ConfigurationViewModel { IsEditing: true } item) _ = Model.FinishRename(item, save ? editor.Text : null);
    }
}
