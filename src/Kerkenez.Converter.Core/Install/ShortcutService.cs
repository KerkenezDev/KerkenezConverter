using Kerkenez.Converter.Core.Execution;

namespace Kerkenez.Converter.Core.Install;

public static class ShortcutService
{
    private static string ShortcutFileName => $"{AppIdentity.ShortcutName}.lnk";

    public static bool HealExistingShortcuts(
        string? exePathOverride = null,
        string? programsDirOverride = null,
        string? desktopDirOverride = null)
    {
        try
        {
            var exePath = exePathOverride ?? Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath)) return false;

            if (string.IsNullOrWhiteSpace(exePathOverride) &&
                !string.Equals(Path.GetFileName(exePath), AppIdentity.AppExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var programsDir = programsDirOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs);
            var desktopDir = desktopDirOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

            var startMenuPath = Path.Combine(programsDir, AppIdentity.StartMenuSubFolder, ShortcutFileName);
            var legacyStartMenuPath = Path.Combine(programsDir, ShortcutFileName);
            var desktopPath = Path.Combine(desktopDir, ShortcutFileName);

            var healed = false;
            if (File.Exists(startMenuPath))
            {
                healed |= TryUpdateShortcut(startMenuPath, exePath);
            }
            if (File.Exists(legacyStartMenuPath))
            {
                healed |= TryUpdateShortcut(legacyStartMenuPath, exePath);
            }
            if (File.Exists(desktopPath))
            {
                healed |= TryUpdateShortcut(desktopPath, exePath);
            }

            return healed;
        }
        catch
        {
            return false;
        }
    }

    public static IReadOnlyList<string> RemoveShortcuts(
        string? programsDirOverride = null,
        string? desktopDirOverride = null,
        bool dryRun = false)
    {
        var removed = new List<string>();
        var programsDir = programsDirOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.Programs);
        var desktopDir = desktopDirOverride ?? Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        var candidates = new List<string>();
        if (!string.IsNullOrWhiteSpace(programsDir))
        {
            candidates.Add(Path.Combine(programsDir, AppIdentity.StartMenuSubFolder, ShortcutFileName));
            candidates.Add(Path.Combine(programsDir, ShortcutFileName));
        }
        if (!string.IsNullOrWhiteSpace(desktopDir))
        {
            candidates.Add(Path.Combine(desktopDir, ShortcutFileName));
        }

        if (programsDirOverride is null && desktopDirOverride is null)
        {
            var altDesktop = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            if (!string.IsNullOrWhiteSpace(altDesktop))
            {
                candidates.Add(Path.Combine(altDesktop, ShortcutFileName));
            }
        }

        foreach (var path in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!File.Exists(path)) continue;
                if (!dryRun)
                {
                    File.Delete(path);
                }
                removed.Add(path);
            }
            catch
            {
                // Best-effort shortcut cleanup.
            }
        }

        if (!string.IsNullOrWhiteSpace(programsDir))
        {
            var subFolder = Path.Combine(programsDir, AppIdentity.StartMenuSubFolder);
            try
            {
                if (Directory.Exists(subFolder) && !Directory.EnumerateFileSystemEntries(subFolder).Any())
                {
                    if (!dryRun)
                    {
                        Directory.Delete(subFolder, recursive: false);
                    }
                    removed.Add(subFolder);
                }
            }
            catch
            {
                // Best-effort empty folder cleanup.
            }
        }

        return removed;
    }

    private static bool TryUpdateShortcut(string shortcutPath, string targetExePath)
    {
        object? shell = null;
        object? shortcut = null;
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return false;

            shell = Activator.CreateInstance(shellType);
            if (shell is null) return false;

            dynamic dynShell = shell;
            shortcut = dynShell.CreateShortcut(shortcutPath);
            if (shortcut is null) return false;

            dynamic dynShortcut = shortcut;
            var currentTarget = (string?)dynShortcut.TargetPath;
            var currentIcon = (string?)dynShortcut.IconLocation;
            var expectedIcon = $"{targetExePath},0";

            if (string.Equals(currentTarget, targetExePath, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(currentIcon, expectedIcon, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            dynShortcut.TargetPath = targetExePath;
            dynShortcut.WorkingDirectory = Path.GetDirectoryName(targetExePath) ?? string.Empty;
            dynShortcut.Description = AppIdentity.AppName;
            dynShortcut.IconLocation = expectedIcon;
            dynShortcut.Save();
            return true;
        }
        catch
        {
            return false;
        }
        finally
        {
            ComCleanup.SafeFinalRelease(shortcut);
            ComCleanup.SafeFinalRelease(shell);
        }
    }
}
