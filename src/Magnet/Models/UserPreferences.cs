namespace Magnet.Models;

public sealed class UserPreferences
{
    public string DisplayName { get; set; } = Environment.UserName;
    public bool ShowMriTechFeatures { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public bool PlayAlertSounds { get; set; } = true;
}
