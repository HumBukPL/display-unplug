using System.Windows.Input;

namespace DisplayUnplug.Services;

/// <summary>A key combination stored as text, e.g. "Ctrl+Alt+Shift+F12".</summary>
internal sealed record Shortcut(ModifierKeys Modifiers, Key Key)
{
    public static Shortcut? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var parts = text.Split('+');
        var modifiers = ModifierKeys.None;
        foreach (var part in parts[..^1])
        {
            modifiers |= part switch
            {
                "Ctrl" => ModifierKeys.Control,
                "Alt" => ModifierKeys.Alt,
                "Shift" => ModifierKeys.Shift,
                "Win" => ModifierKeys.Windows,
                _ => ModifierKeys.None,
            };
        }
        var name = parts[^1] is [>= '0' and <= '9'] ? "D" + parts[^1] : parts[^1];
        return Enum.TryParse<Key>(name, out var key) ? Create(modifiers, key) : null;
    }

    /// <summary>Null when the combination would get in the way of normal typing.</summary>
    public static Shortcut? Create(ModifierKeys modifiers, Key key)
    {
        if (key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.System or Key.Escape or Key.Tab or Key.Enter) return null;
        var functionKey = key is >= Key.F1 and <= Key.F24;
        var strong = modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows);
        return functionKey || strong != ModifierKeys.None ? new Shortcut(modifiers, key) : null;
    }

    /// <summary>The letter this combination types, e.g. with AltGr on a Polish keyboard. A shortcut would block it.</summary>
    public string? TypedText()
    {
        const byte pressed = 0x80;
        const uint keepKeyboardState = 4;
        if (!Modifiers.HasFlag(ModifierKeys.Control | ModifierKeys.Alt) || Modifiers.HasFlag(ModifierKeys.Windows)) return null;

        var state = new byte[256];
        state[0x11] = state[0x12] = pressed;
        if (Modifiers.HasFlag(ModifierKeys.Shift)) state[0x10] = pressed;
        var layouts = new nint[Native.GetKeyboardLayoutList(0, null)];
        _ = Native.GetKeyboardLayoutList(layouts.Length, layouts);
        foreach (var layout in layouts)
        {
            var text = new ushort[8];
            var length = Native.ToUnicodeEx((uint)KeyInterop.VirtualKeyFromKey(Key), 0, state, text, text.Length, keepKeyboardState, layout);
            if (length > 0 && !char.IsControl((char)text[0])) return string.Concat(text.Take(length).Select(c => (char)c));
        }
        return null;
    }

    public override string ToString()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        parts.Add(Key is >= Key.D0 and <= Key.D9 ? ((char)('0' + (Key - Key.D0))).ToString() : Key.ToString());
        return string.Join('+', parts);
    }
}

/// <summary>Global shortcuts. The key of each entry says what it does.</summary>
internal sealed class HotkeyService(MessageWindow window) : IDisposable
{
    private const uint NoRepeat = 0x4000;
    private readonly Dictionary<int, (string Name, Shortcut Shortcut)> _registered = [];
    private IReadOnlyList<(string Name, string? Text)> _wanted = [];
    private int _nextId = 1;

    /// <summary>Replaces all shortcuts. Returns the names of those another program already uses.</summary>
    public IReadOnlyList<string> Set(IEnumerable<(string Name, string? Text)> shortcuts)
    {
        Dispose();
        _wanted = shortcuts.ToList();
        var taken = new List<string>();
        foreach (var (name, text) in _wanted)
        {
            if (Shortcut.Parse(text) is not { } shortcut) continue;
            var id = _nextId++;
            if (Register(id, shortcut)) _registered[id] = (name, shortcut);
            else taken.Add(name);
        }
        return taken;
    }

    /// <summary>Turned off while the user picks a new shortcut, so that pressing an old one does nothing.</summary>
    public void Suspend() => Dispose();

    public void Resume() => Set(_wanted);

    /// <summary>Checks a combination without keeping it.</summary>
    public bool IsFree(Shortcut shortcut)
    {
        if (_wanted.Any(w => Shortcut.Parse(w.Text) == shortcut) || !Register(0, shortcut)) return false;
        Native.UnregisterHotKey(window.Handle, 0);
        return true;
    }

    public string? NameOf(int id) => _registered.TryGetValue(id, out var entry) ? entry.Name : null;

    public void Dispose()
    {
        foreach (var id in _registered.Keys) Native.UnregisterHotKey(window.Handle, id);
        _registered.Clear();
    }

    private bool Register(int id, Shortcut shortcut) => Native.RegisterHotKey(
        window.Handle, id, (uint)shortcut.Modifiers | NoRepeat, (uint)KeyInterop.VirtualKeyFromKey(shortcut.Key));
}
