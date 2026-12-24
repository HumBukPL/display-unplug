using DisplayUnplug.Core.Displays;
using DisplayUnplug.Core.Storage;

namespace DisplayUnplug.Core.Planning;

public static class Configurations
{
    /// <summary>Stores the current state of every connected display.</summary>
    public static Configuration Create(Guid id, string name, DisplayState state, DisplaySnapshot now, string? shortcut = null, string? audio = null) =>
        new(id, name, now.Primary?.DevicePath ?? now.Active.First().DevicePath,
            state.Displays.Where(d => now.IsConnected(d.DevicePath))
                .Select(d => new ConfigurationDisplay(d.DevicePath, d.Name, now.IsActive(d.DevicePath), d.Canvas, d.LastSettings)).ToList(),
            shortcut, audio);

    /// <summary>"Configuration 1", "Configuration 2" and so on, never one that is already used.</summary>
    public static string NextName(IEnumerable<Configuration> existing)
    {
        var used = existing.Select(c => c.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        for (var i = 1; ; i++)
        {
            if (!used.Contains($"Configuration {i}")) return $"Configuration {i}";
        }
    }

    public static bool IsActive(Configuration configuration, DisplayState state, DisplaySnapshot now)
    {
        var plan = ActionPlanner.Plan(new DisplayAction.Apply(configuration), state, now);
        return plan.Goal is null && plan.Refusal is null && plan.Notice is null
            && now.Active.All(d => configuration.Displays.Any(c => c.Active && c.DevicePath == d.DevicePath));
    }

    public static Configuration Rename(Configuration configuration, IReadOnlyDictionary<string, string> paths)
    {
        string New(string path) => paths.TryGetValue(path, out var changed) ? changed : path;
        return configuration with
        {
            Primary = New(configuration.Primary),
            Displays = configuration.Displays.Select(d => d with { DevicePath = New(d.DevicePath) }).ToList(),
        };
    }
}
