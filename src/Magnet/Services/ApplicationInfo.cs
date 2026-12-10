using System.Reflection;

namespace Magnet.Services;

public static class ApplicationInfo
{
    public const string AcronymExpansion = "MRI Appointment Gateway & Network Exchange Tool";
    public const string DeveloperAttribution = "Vincent S. DeOrchis, M.D. M.S. FAAN";

    private static readonly Assembly AppAssembly = Assembly.GetExecutingAssembly();

    public static string CopyrightText => $"© {DateTime.Now.Year} {DeveloperAttribution}. All rights reserved.";

    public static string DisplayVersion
    {
        get
        {
            var informationalVersion = AppAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informationalVersion))
            {
                return informationalVersion.Split('+')[0];
            }

            return AppAssembly.GetName().Version?.ToString() ?? "unknown";
        }
    }

    public static Version CurrentVersion
    {
        get
        {
            if (Version.TryParse(DisplayVersion, out var version))
            {
                return Normalize(version);
            }

            return Normalize(AppAssembly.GetName().Version ?? new Version(0, 0, 0));
        }
    }

    public static Version Normalize(Version version)
    {
        return new Version(
            version.Major,
            version.Minor,
            Math.Max(version.Build, 0),
            Math.Max(version.Revision, 0));
    }

    public static string FormatReleaseVersion(Version version)
    {
        var normalized = Normalize(version);
        return normalized.Revision == 0
            ? $"{normalized.Major}.{normalized.Minor}.{normalized.Build}"
            : normalized.ToString();
    }
}
