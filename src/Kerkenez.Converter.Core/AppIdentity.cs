using System.Reflection;

namespace Kerkenez.Converter.Core;

public static class AppIdentity
{
    public const string AppName = "Kerkenez Converter";
    public const string CliName = "kconv";
    public const string AppExecutableName = "KerkenezConverter.exe";
    public const string CliExecutableName = "kconv.exe";
    public const string GitHubOwner = "KerkenezDev";
    public const string GitHubRepo = "KerkenezConverter";
    public const string Publisher = "KerkenezDev";
    public const string UninstallRegistryKeyName = "KerkenezConverter";
    public const string UninstallRegistrySubKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\KerkenezConverter";
    public const string ShortcutName = "Kerkenez Converter";
    public const string StartMenuSubFolder = "Kerkenez";
    public const string MainUiMutexName = @"Global\KerkenezConverter_MainUI_Mutex";
    public const string License = "MIT";

    public static string RepositoryUrl => $"https://github.com/{GitHubOwner}/{GitHubRepo}";

    public static string LatestReleaseApiUrl =>
        $"https://api.github.com/repos/{GitHubOwner}/{GitHubRepo}/releases/latest";

    public static string Version
    {
        get
        {
            var assembly = typeof(AppIdentity).Assembly;
            var infoVersion = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;

            if (!string.IsNullOrWhiteSpace(infoVersion))
            {
                var plusIndex = infoVersion.IndexOf('+');
                return plusIndex >= 0 ? infoVersion[..plusIndex] : infoVersion;
            }

            return assembly.GetName().Version?.ToString(3) ?? "0.2.3";
        }
    }

    public static string GetDefaultCliInstallDirectory(string? localAppDataOverride = null)
    {
        var baseDir = localAppDataOverride
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (string.IsNullOrWhiteSpace(baseDir))
        {
            throw new InvalidOperationException("Unable to resolve LocalApplicationData directory.");
        }

        return Path.Combine(baseDir, "Programs", "Kerkenez", "bin");
    }

    public static string GetDefaultCliInstallPath(string? localAppDataOverride = null)
    {
        return Path.Combine(GetDefaultCliInstallDirectory(localAppDataOverride), CliExecutableName);
    }

    public static string GetDefaultAppInstallDirectory(string? localAppDataOverride = null)
    {
        var baseDir = localAppDataOverride
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (string.IsNullOrWhiteSpace(baseDir))
        {
            throw new InvalidOperationException("Unable to resolve LocalApplicationData directory.");
        }

        return Path.Combine(baseDir, "Programs", "Kerkenez", UninstallRegistryKeyName);
    }

    public static string GetDownloadsDirectory(string? localAppDataOverride = null)
    {
        return GetDefaultAppInstallDirectory(localAppDataOverride);
    }

    public static string GetAppDataDirectory(string? localAppDataOverride = null)
    {
        var baseDir = localAppDataOverride
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (string.IsNullOrWhiteSpace(baseDir))
        {
            throw new InvalidOperationException("Unable to resolve LocalApplicationData directory.");
        }

        return Path.Combine(baseDir, "Kerkenez", "Converter");
    }

    public static string GetRoamingDataDirectory(string? appDataOverride = null)
    {
        var baseDir = appDataOverride
            ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        if (string.IsNullOrWhiteSpace(baseDir))
        {
            throw new InvalidOperationException("Unable to resolve ApplicationData directory.");
        }

        return Path.Combine(baseDir, "Kerkenez", "converter");
    }
}
