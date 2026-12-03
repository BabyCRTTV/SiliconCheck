using Microsoft.Win32;

namespace SiliconCheck;

internal sealed class Preferences
{
    private const string Path = @"Software\SiliconCheck";
    public int Seconds { get; set; } = 5;
    public bool Fahrenheit { get; set; }
    public bool ShowExtra { get; set; }
    public bool ExternalSensors { get; set; }

    public static Preferences Read()
    {
        var preferences = new Preferences();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(Path);
            if (key?.GetValue("Seconds") is int interval && interval is 2 or 5 or 15 or 30)
                preferences.Seconds = interval;
            preferences.Fahrenheit = key?.GetValue("Fahrenheit") is 1;
            preferences.ShowExtra = key?.GetValue("ShowExtra") is 1;
            preferences.ExternalSensors = key?.GetValue("ExternalSensors") is 1;
        }
        catch (System.Exception error) when (ProbeError.IsRecoverable(error)) { }
        return preferences;
    }

    public void Save()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(Path);
            key?.SetValue("Seconds", Seconds);
            key?.SetValue("Fahrenheit", Fahrenheit ? 1 : 0);
            key?.SetValue("ShowExtra", ShowExtra ? 1 : 0);
            key?.SetValue("ExternalSensors", ExternalSensors ? 1 : 0);
        }
        catch (System.Exception error) when (ProbeError.IsRecoverable(error)) { }
    }
}
