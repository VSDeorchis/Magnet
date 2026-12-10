namespace Magnet.Models;

public sealed class UserPreferences
{
    public const string DefaultDisplayName = "Magnet User";

    public string DisplayName { get; set; } = DefaultDisplayName;
    public bool ShowMriTechFeatures { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public bool PlayAlertSounds { get; set; } = true;
}
