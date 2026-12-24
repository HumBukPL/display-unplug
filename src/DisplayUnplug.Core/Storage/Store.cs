using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace DisplayUnplug.Core.Storage;

/// <summary>JSON files in the app folder. A damaged file is kept as .bak and replaced by defaults.</summary>
public sealed class Store
{
    private readonly string _folder;

    public Store(string folder) => _folder = folder;

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DisplayUnplug");

    /// <summary>True when any file was damaged and had to be reset.</summary>
    public bool WasReset { get; private set; }

    public DisplayState LoadDisplays() => Load("displays.json", StorageJson.Default.DisplayState, s => s.Displays is not null && s.SchemaVersion == 1) ?? DisplayState.Empty;
    public void Save(DisplayState value) => Save("displays.json", value, StorageJson.Default.DisplayState);

    public ConfigurationList LoadConfigurations() => Load("configurations.json", StorageJson.Default.ConfigurationList, s => s.Items is not null && s.SchemaVersion == 1) ?? ConfigurationList.Empty;
    public void Save(ConfigurationList value) => Save("configurations.json", value, StorageJson.Default.ConfigurationList);

    public AppSettings LoadSettings()
    {
        var settings = Load("settings.json", StorageJson.Default.AppSettings, s => s.SchemaVersion is 1 or 2) ?? new AppSettings();
        if (settings.SchemaVersion == 2) return settings;

        // The first default typed a letter on some keyboards, e.g. the Polish one.
        return settings with
        {
            RescueShortcut = settings.RescueShortcut == "Ctrl+Alt+Shift+A" ? new AppSettings().RescueShortcut : settings.RescueShortcut,
            SchemaVersion = 2,
        };
    }

    public void Save(AppSettings value) => Save("settings.json", value, StorageJson.Default.AppSettings);

    public PendingRollback? LoadRollback() => Load("pending-rollback.json", StorageJson.Default.PendingRollback, s => s.State is not null && s.Layout is not null && s.SchemaVersion == 1);
    public void Save(PendingRollback value) => Save("pending-rollback.json", value, StorageJson.Default.PendingRollback);
    public void DeleteRollback() => File.Delete(PathOf("pending-rollback.json"));

    private string PathOf(string name) => Path.Combine(_folder, name);

    private T? Load<T>(string name, JsonTypeInfo<T> type, Func<T, bool> isValid) where T : class
    {
        var path = PathOf(name);
        if (!File.Exists(path)) return null;
        try
        {
            if (JsonSerializer.Deserialize(ReadText(path), type) is { } value && isValid(value)) return value;
        }
        catch (JsonException) { }

        File.Move(path, path + ".bak", overwrite: true);
        WasReset = true;
        return null;
    }

    /// <summary>A backup program or antivirus may hold the file for a moment.</summary>
    private static string ReadText(string path)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return File.ReadAllText(path);
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(100);
            }
        }
    }

    private void Save<T>(string name, T value, JsonTypeInfo<T> type)
    {
        Directory.CreateDirectory(_folder);
        var path = PathOf(name);
        var temporary = path + ".tmp";
        using (var stream = File.Create(temporary))
        {
            JsonSerializer.Serialize(stream, value, type);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }
}
