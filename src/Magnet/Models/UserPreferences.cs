namespace Magnet.Models;

public sealed class UserPreferences
{
    public const string DefaultDisplayName = "Magnet User";

    public string DisplayName { get; set; } = DefaultDisplayName;
    public bool HasCompletedDisplayNamePrompt { get; set; }
    public bool ShowMriTechFeatures { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
    public bool DockToScreenRight { get; set; } = true;
    public bool PlayAlertSounds { get; set; } = true;
    public bool StartWithWindows { get; set; }

    public UserPreferences Copy()
    {
        return new UserPreferences
        {
            DisplayName = DisplayName,
            HasCompletedDisplayNamePrompt = HasCompletedDisplayNamePrompt,
            ShowMriTechFeatures = ShowMriTechFeatures,
            AlwaysOnTop = AlwaysOnTop,
            DockToScreenRight = DockToScreenRight,
            PlayAlertSounds = PlayAlertSounds,
            StartWithWindows = StartWithWindows
        };
    }
}
