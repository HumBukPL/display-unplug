using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "DisplayUnplug.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(1, "Ctrl+Alt+Shift+A", "Ctrl+Alt+Shift+F12")] // the old default
    [InlineData(1, "Ctrl+Alt+R", "Ctrl+Alt+R")]
    [InlineData(2, "Ctrl+Alt+Shift+A", "Ctrl+Alt+Shift+A")] // chosen by the user later
    public void Only_the_old_default_shortcut_is_replaced(int version, string saved, string expected)
    {
        var store = new Store(_folder);
        store.Save(new AppSettings(Accent: "Purple", RescueShortcut: saved, SchemaVersion: version));
        var settings = store.LoadSettings();
        Assert.Equal(expected, settings.RescueShortcut);
        Assert.Equal("Purple", settings.Accent);
        store.Save(settings);
        Assert.Equal(settings, store.LoadSettings());
        Assert.False(store.WasReset);
    }

    [Fact]
    public void Settings_saved_before_themes_follow_Windows()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "settings.json"), """{ "Accent": "Purple", "SchemaVersion": 2 }""");
        var settings = new Store(_folder).LoadSettings();
        Assert.Equal(("Windows", "Purple"), (settings.Theme, settings.Accent));

        new Store(_folder).Save(settings with { Theme = "Dark" });
        Assert.Equal("Dark", new Store(_folder).LoadSettings().Theme);
    }
}
