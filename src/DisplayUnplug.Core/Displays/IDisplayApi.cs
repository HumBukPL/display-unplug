namespace DisplayUnplug.Core.Displays;

public interface IDisplayApi
{
    /// <summary>Reads all connected displays, active or not. Changes nothing.</summary>
    /// <exception cref="System.ComponentModel.Win32Exception">Windows refused the query.</exception>
    DisplaySnapshot Read();
}
