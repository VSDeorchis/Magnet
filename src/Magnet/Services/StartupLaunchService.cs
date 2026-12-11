using Microsoft.Win32;

namespace Magnet.Services;

public static class StartupLaunchService
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "Magnet";

    public static bool Apply(bool enabled)
    {
        try
        {
            if (enabled)
            {
                var executablePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(executablePath))
                {
                    return false;
                }

                using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath);
                key.SetValue(RunValueName, BuildRunCommand(executablePath), RegistryValueKind.String);
            }
            else
            {
                using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
                key?.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string BuildRunCommand(string executablePath)
    {
        return $"\"{executablePath}\"";
    }
}
