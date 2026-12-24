namespace DisplayUnplug.Core.Displays;

public enum ApplyMode
{
    /// <summary>The supplied modes, nothing else.</summary>
    Exact,

    /// <summary>The supplied modes, but Windows may adjust them.</summary>
    AllowChanges,

    /// <summary>Only which displays are on. Windows picks the modes from its database.</summary>
    Topology,

    /// <summary>Only which displays are on, without needing a database entry.</summary>
    TopologyWithoutDatabase,
}

/// <summary>A display that should be on. Without a mode only the topology modes can be used.</summary>
public sealed record LayoutItem(string DevicePath, DisplayMode? Mode);

public interface IDisplayApi
{
    /// <summary>Reads all connected displays, active or not. Changes nothing.</summary>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows refused the query.</exception>
    DisplaySnapshot Read();

    /// <summary>Turns on exactly the listed displays in one call. Returns a Win32 error code.</summary>
    /// <param name="validateOnly">Asks Windows whether it would accept the layout. Changes nothing.</param>
    int Apply(IReadOnlyList<LayoutItem> items, ApplyMode mode, bool validateOnly);

    int SetHdr(string devicePath, bool enabled);

    ColorProfiles? ReadColorProfiles(string devicePath);

    int SetColorProfile(string devicePath, bool hdr, string profile);
}
