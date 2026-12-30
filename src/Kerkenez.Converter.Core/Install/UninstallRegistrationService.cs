using Microsoft.Win32;

namespace Kerkenez.Converter.Core.Install;

public static class UninstallRegistrationService
{
    public static bool RegisterOrHeal(string? exePathOverride = null, string? registrySubKeyOverride = null)
    {
        try
        {
            var exePath = exePathOverride;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath) ||
                    !string.Equals(Path.GetFileName(exePath), AppIdentity.AppExecutableName, StringComparison.OrdinalIgnoreCase))
                {
                    // Avoid registering testhost.exe / dotnet.exe when launched outside the packaged app.
                    return false;
                }
            }

            exePath = Path.GetFullPath(exePath);
            if (!File.Exists(exePath)) return false;

            var subKeyPath = string.IsNullOrWhiteSpace(registrySubKeyOverride)
                ? AppIdentity.UninstallRegistrySubKeyPath
                : registrySubKeyOverride;

            var installDir = Path.GetDirectoryName(exePath) ?? string.Empty;
            var uninstallCmd = $"\"{exePath}\" --uninstall";
            var quietUninstallCmd = $"\"{exePath}\" --uninstall --quiet";
            // Matches KerkenezInstaller's DisplayIcon format ("<exePath>,0").
            var displayIcon = $"{exePath},0";
            var activeVersion = AppIdentity.Version;

            using var key = Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true);
            if (key is null) return false;

            var needsHealing =
                !string.Equals(key.GetValue("UninstallString") as string, uninstallCmd, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(key.GetValue("QuietUninstallString") as string, quietUninstallCmd, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(key.GetValue("InstallLocation") as string, installDir, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(key.GetValue("DisplayIcon") as string, displayIcon, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals((key.GetValue("DisplayVersion") as string)?.TrimStart('v', 'V'), activeVersion.TrimStart('v', 'V'), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(key.GetValue("DisplayName") as string, AppIdentity.AppName, StringComparison.Ordinal) ||
                !string.Equals(key.GetValue("Publisher") as string, AppIdentity.Publisher, StringComparison.Ordinal) ||
                key.GetValue("InstallDate") is null;

            if (!needsHealing) return false;

            key.SetValue("DisplayName", AppIdentity.AppName);
            key.SetValue("DisplayVersion", activeVersion);
            key.SetValue("Publisher", AppIdentity.Publisher);
            key.SetValue("DisplayIcon", displayIcon);
            key.SetValue("InstallLocation", installDir);
            key.SetValue("UninstallString", uninstallCmd);
            key.SetValue("QuietUninstallString", quietUninstallCmd);
            key.SetValue("URLInfoAbout", AppIdentity.RepositoryUrl);
            key.SetValue("HelpLink", AppIdentity.RepositoryUrl);
            key.SetValue("NoModify", 1, RegistryValueKind.DWord);
            key.SetValue("NoRepair", 1, RegistryValueKind.DWord);

            if (Version.TryParse(activeVersion.TrimStart('v', 'V'), out var parsedVer))
            {
                var build = Math.Max(0, parsedVer.Build);
                key.SetValue("MajorVersion", parsedVer.Major, RegistryValueKind.DWord);
                key.SetValue("MinorVersion", parsedVer.Minor, RegistryValueKind.DWord);
                key.SetValue("Version", (parsedVer.Major << 24) | (parsedVer.Minor << 16) | build, RegistryValueKind.DWord);
            }

            if (key.GetValue("InstallDate") is null)
            {
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
            }

            try
            {
                var sizeKb = (int)Math.Clamp((new FileInfo(exePath).Length + 1023) / 1024, 1, int.MaxValue);
                key.SetValue("EstimatedSize", sizeKb, RegistryValueKind.DWord);
            }
            catch
            {
                // Best-effort size calculation.
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool Unregister(string? registrySubKeyOverride = null)
    {
        try
        {
            var subKeyPath = string.IsNullOrWhiteSpace(registrySubKeyOverride)
                ? AppIdentity.UninstallRegistrySubKeyPath
                : registrySubKeyOverride;

            Registry.CurrentUser.DeleteSubKeyTree(subKeyPath, throwOnMissingSubKey: false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
