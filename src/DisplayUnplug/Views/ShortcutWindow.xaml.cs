using System.Windows;
using System.Windows.Input;
using DisplayUnplug.Services;

namespace DisplayUnplug.Views;

public partial class ShortcutWindow : Window
{
    private readonly HotkeyService _hotkeys;
    private readonly string? _current;
    private string? _result;

    private ShortcutWindow(HotkeyService hotkeys, string title, string? current, bool canClear)
    {
        InitializeComponent();
        (_hotkeys, _current) = (hotkeys, current);
        Heading.Text = title;
        Keys.Text = current?.Replace("+", " + ") ?? "";
        Clear.Visibility = canClear && current is not null ? Visibility.Visible : Visibility.Collapsed;
        Save.IsEnabled = false;
    }

    /// <summary>Returns the new shortcut, an empty text to remove it, or null when nothing changes.</summary>
    internal static string? Ask(HotkeyService hotkeys, string title, string? current, bool canClear)
    {
        var window = new ShortcutWindow(hotkeys, title, current, canClear)
        {
            Owner = Application.Current.Windows.OfType<MainWindow>().FirstOrDefault(),
        };
        hotkeys.Suspend();
        try
        {
            return window.ShowDialog() == true ? window._result : null;
        }
        finally
        {
            hotkeys.Resume();
        }
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers;
        if (Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin)) modifiers |= ModifierKeys.Windows;

        // Without modifiers, these keys operate the window itself.
        if (modifiers is ModifierKeys.None or ModifierKeys.Shift && key is Key.Tab or Key.Enter or Key.Escape or Key.Space)
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        e.Handled = true;
        if (Shortcut.Create(modifiers, key) is not { } shortcut) return;

        var text = shortcut.ToString();
        Keys.Text = text.Replace("+", " + ");
        var free = text == _current || _hotkeys.IsFree(shortcut);
        Problem.Text = !free ? $"{text} is already used. Try another combination."
            : shortcut.TypedText() is { } typed ? $"On your keyboard this types \"{typed}\", which would no longer work." : "";
        Save.IsEnabled = free && text != _current;
        _result = text;
    }

    private void OnSave(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnClear(object sender, RoutedEventArgs e)
    {
        _result = "";
        DialogResult = true;
    }
}
