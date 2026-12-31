using System.Reflection;

namespace DeepSeekPeakWarner;

/// <summary>
/// Reads the app version from the assembly metadata produced by the csproj version properties.
/// </summary>
public static class AppVersionInfo
{
    public const string AppName = "DeepSeek Peak Warner";
    public const string GitHubUrl = "https://github.com/JDKoll1982/MTM_DeepSeekPeakWarner";

    public static string Version { get; } = ReadVersion();

    private static string ReadVersion()
    {
        Assembly assembly = typeof(AppVersionInfo).Assembly;
        string? informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            int metadataSeparator = informational.IndexOf('+');
            return metadataSeparator >= 0 ? informational[..metadataSeparator] : informational;
        }

        Version? version = assembly.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{Math.Max(0, version.Build)}";
    }
}
