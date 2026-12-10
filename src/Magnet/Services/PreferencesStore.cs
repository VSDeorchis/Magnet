using System.IO;
using System.Text.Json;
using Magnet.Models;

namespace Magnet.Services;

public static class PreferencesStore
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { WriteIndented = true };

    public static string PreferencesPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Magnet",
        "preferences.json");

    public static UserPreferences Load()
    {
        try
        {
            if (!File.Exists(PreferencesPath))
            {
                return new UserPreferences();
            }

            var json = File.ReadAllText(PreferencesPath);
            return JsonSerializer.Deserialize<UserPreferences>(json) ?? new UserPreferences();
        }
        catch
        {
            return new UserPreferences();
        }
    }

    public static void Save(UserPreferences preferences)
    {
        var directory = Path.GetDirectoryName(PreferencesPath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = PreferencesPath + ".tmp";
        File.WriteAllText(temporaryPath, JsonSerializer.Serialize(preferences, SerializerOptions));
        try
        {
            File.Move(temporaryPath, PreferencesPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
