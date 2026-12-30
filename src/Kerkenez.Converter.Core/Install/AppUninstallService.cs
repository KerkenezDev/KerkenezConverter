using System.Diagnostics;

namespace Kerkenez.Converter.Core.Install;

public sealed record UninstallOptions(
    bool Quiet = false,
    bool KeepData = false,
    bool KeepCli = false,
    bool DryRun = false,
    bool ScheduleSelfDelete = true);

public sealed record UninstallEnvironmentOverrides(
    string? ExePath = null,
    string? LocalAppDataDirectory = null,
    string? AppDataDirectory = null,
    string? ProgramsDirectory = null,
    string? DesktopDirectory = null,
    string? RegistrySubKeyPath = null,
    IReadOnlyList<string>? PowerShellProfilePaths = null,
    bool ManageProcesses = false,
    bool ManageUserPath = false,
    bool CleanTempFolder = false);

public sealed record UninstallReport(
    bool Succeeded,
    bool DryRun,
    IReadOnlyList<string> Actions,
    IReadOnlyList<string> Warnings);

public static class UninstallArguments
{
    public static bool TryParse(string[]? args, out UninstallOptions options)
    {
        options = new UninstallOptions();
        if (args is null || args.Length == 0) return false;

        var isUninstall = false;
        var quiet = false;
        var keepData = false;
        var keepCli = false;
        var dryRun = false;

        foreach (var raw in args)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var flag = raw.Trim().ToLowerInvariant();

            switch (flag)
            {
                case "--uninstall":
                case "/uninstall":
                case "-uninstall":
                case "uninstall":
                    isUninstall = true;
                    break;
                case "--quiet":
                case "/quiet":
                case "-quiet":
                case "--silent":
                case "/silent":
                case "-silent":
                case "-q":
                case "-s":
                case "--yes":
                case "-y":
                    quiet = true;
                    break;
                case "--keep-data":
                case "/keep-data":
                    keepData = true;
                    break;
                case "--keep-cli":
                case "/keep-cli":
                    keepCli = true;
                    break;
                case "--dry-run":
                case "/dry-run":
                    dryRun = true;
                    break;
            }
        }

        if (!isUninstall) return false;

        options = new UninstallOptions(
            Quiet: quiet,
            KeepData: keepData,
            KeepCli: keepCli,
            DryRun: dryRun,
            ScheduleSelfDelete: true);
        return true;
    }
}

public static class AppUninstallService
{
    public static bool HasUserData(string? localAppDataOverride = null, string? appDataOverride = null)
    {
        try
        {
            var downloadsDir = AppIdentity.GetDownloadsDirectory(localAppDataOverride);
            if (Directory.Exists(Path.Combine(downloadsDir, "models")) ||
                Directory.Exists(Path.Combine(downloadsDir, "runtimes")))
            {
                return true;
            }

            var localDir = AppIdentity.GetAppDataDirectory(localAppDataOverride);
            if (Directory.Exists(localDir) && Directory.EnumerateFileSystemEntries(localDir).Any())
            {
                return true;
            }

            var roamingDir = AppIdentity.GetRoamingDataDirectory(appDataOverride);
            return Directory.Exists(roamingDir) && Directory.EnumerateFileSystemEntries(roamingDir).Any();
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSafeInstalledAppFolder(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        try
        {
            var full = Path.GetFullPath(exePath);
            var fileName = Path.GetFileName(full);
            if (!string.Equals(fileName, AppIdentity.AppExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var dir = Path.GetDirectoryName(full);
            if (string.IsNullOrWhiteSpace(dir)) return false;

            var dirName = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.Equals(dirName, AppIdentity.UninstallRegistryKeyName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var normalized = full.Replace('/', '\\');
            string[] blockedMarkers = [@"\bin\debug\", @"\bin\release\", @"\obj\", @"\publish\"];
            foreach (var marker in blockedMarkers)
            {
                if (normalized.Contains(marker, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSafeInstalledCliPath(string? exePath)
    {
        if (string.IsNullOrWhiteSpace(exePath)) return false;

        try
        {
            var full = Path.GetFullPath(exePath);
            if (!string.Equals(Path.GetFileName(full), AppIdentity.CliExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var defaultCli = Path.GetFullPath(AppIdentity.GetDefaultCliInstallPath());
            return string.Equals(full, defaultCli, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public static UninstallReport Uninstall(
        UninstallOptions options,
        UninstallEnvironmentOverrides? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(options);

        var isProduction = overrides is null;
        var manageProcesses = overrides?.ManageProcesses ?? isProduction;
        var manageUserPath = overrides?.ManageUserPath ?? isProduction;
        var cleanTemp = overrides?.CleanTempFolder ?? isProduction;

        var actions = new List<string>();
        var warnings = new List<string>();

        var exePath = overrides?.ExePath ?? Environment.ProcessPath;
        var localAppData = overrides?.LocalAppDataDirectory;
        var roamingAppData = overrides?.AppDataDirectory;
        var programsDir = overrides?.ProgramsDirectory;
        var desktopDir = overrides?.DesktopDirectory;
        var regSubKey = overrides?.RegistrySubKeyPath;
        var profilePaths = overrides?.PowerShellProfilePaths;

        // 1. Gracefully stop any other running KerkenezConverter instance.
        if (manageProcesses && !options.DryRun)
        {
            TryStopOtherAppProcesses(actions, warnings);
        }

        // 2. Remove HKCU Uninstall registry registration.
        var activeRegKey = string.IsNullOrWhiteSpace(regSubKey) ? AppIdentity.UninstallRegistrySubKeyPath : regSubKey;
        if (options.DryRun)
        {
            actions.Add($"Would remove registry key HKCU\\{activeRegKey}");
        }
        else if (UninstallRegistrationService.Unregister(activeRegKey))
        {
            actions.Add($"Removed registry key HKCU\\{activeRegKey}");
        }
        else
        {
            warnings.Add($"Failed to remove registry key HKCU\\{activeRegKey}");
        }

        // 3. Remove Start Menu and Desktop shortcuts (preserving sibling Kerkenez shortcuts).
        var removedShortcuts = ShortcutService.RemoveShortcuts(programsDir, desktopDir, options.DryRun);
        foreach (var path in removedShortcuts)
        {
            actions.Add(options.DryRun ? $"Would remove shortcut '{path}'" : $"Removed shortcut '{path}'");
        }

        // 4. Remove companion kconv CLI (preserving sibling Kerkenez CLIs in the same bin folder).
        if (!options.KeepCli)
        {
            var binDir = AppIdentity.GetDefaultCliInstallDirectory(localAppData);
            var cliExe = Path.Combine(binDir, AppIdentity.CliExecutableName);
            var cliOldExe = Path.Combine(binDir, "kconv_old.exe");

            TryDeleteFileWithDryRun(cliExe, options.DryRun, actions, warnings);
            TryDeleteFileWithDryRun(cliOldExe, options.DryRun, actions, warnings);

            if (Directory.Exists(binDir))
            {
                var remaining = Directory.EnumerateFileSystemEntries(binDir).ToList();
                var willBeEmpty = remaining.Count == 0 ||
                    (options.DryRun && remaining.All(f =>
                        string.Equals(f, cliExe, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(f, cliOldExe, StringComparison.OrdinalIgnoreCase)));

                if (willBeEmpty)
                {
                    if (options.DryRun)
                    {
                        actions.Add($"Would remove empty CLI bin directory '{binDir}'");
                        if (manageUserPath) actions.Add($"Would remove '{binDir}' from user PATH");
                    }
                    else
                    {
                        try
                        {
                            Directory.Delete(binDir, recursive: false);
                            actions.Add($"Removed empty CLI bin directory '{binDir}'");
                            if (manageUserPath && UserPathManager.RemoveDirectoryFromUserPath(binDir))
                            {
                                actions.Add($"Removed '{binDir}' from user PATH");
                            }
                        }
                        catch (Exception ex)
                        {
                            warnings.Add($"Could not remove CLI bin directory '{binDir}': {ex.Message}");
                        }
                    }
                }
            }

            var cleanedProfiles = PowerShellAliasInstaller.RemoveFromProfilesIfPresent(profilePaths, options.DryRun);
            foreach (var profile in cleanedProfiles)
            {
                actions.Add(options.DryRun
                    ? $"Would remove kconv aliases from '{profile}'"
                    : $"Removed kconv aliases from '{profile}'");
            }
        }

        // 5. Remove local & roaming user data (downloaded Whisper models/runtimes, saved Markdown themes).
        if (!options.KeepData)
        {
            var downloadsDir = AppIdentity.GetDownloadsDirectory(localAppData);
            TryDeleteDirectoryWithParentCleanup(Path.Combine(downloadsDir, "models"), options.DryRun, actions, warnings);
            TryDeleteDirectoryWithParentCleanup(Path.Combine(downloadsDir, "runtimes"), options.DryRun, actions, warnings);

            var localDataDir = AppIdentity.GetAppDataDirectory(localAppData);
            var roamingDataDir = AppIdentity.GetRoamingDataDirectory(roamingAppData);

            TryDeleteDirectoryWithParentCleanup(localDataDir, options.DryRun, actions, warnings);
            TryDeleteDirectoryWithParentCleanup(roamingDataDir, options.DryRun, actions, warnings);
        }

        // 6. Remove backup executable left by KerkenezInstaller atomic swap.
        if (!string.IsNullOrWhiteSpace(exePath) && IsSafeInstalledAppFolder(exePath))
        {
            var installDir = Path.GetDirectoryName(exePath)!;
            var backupExe = Path.Combine(installDir, "KerkenezConverter_old.exe");
            TryDeleteFileWithDryRun(backupExe, options.DryRun, actions, warnings);
        }

        // 7. Clean temporary kconv-* directories/files in %TEMP%.
        if (cleanTemp)
        {
            TryCleanTempArtifacts(options.DryRun, actions);
        }

        // 8. Schedule detached self-delete of locked running executable inside safe install folder.
        if (options.ScheduleSelfDelete && !string.IsNullOrWhiteSpace(exePath))
        {
            var safeApp = IsSafeInstalledAppFolder(exePath);
            var safeCli = !options.KeepCli && IsSafeInstalledCliPath(exePath);

            if (safeApp || safeCli)
            {
                if (options.DryRun)
                {
                    actions.Add($"Would schedule removal of '{exePath}' after exit");
                }
                else
                {
                    var removeParentIfEmpty = safeApp;
                    if (TryScheduleSelfDelete(exePath, removeParentIfEmpty))
                    {
                        actions.Add($"Scheduled removal of '{exePath}' after exit");
                    }
                    else
                    {
                        warnings.Add($"Could not schedule removal of '{exePath}' after exit.");
                    }
                }
            }
        }

        return new UninstallReport(warnings.Count == 0, options.DryRun, actions, warnings);
    }

    private static void TryStopOtherAppProcesses(List<string> actions, List<string> warnings)
    {
        var currentPid = Environment.ProcessId;
        var procName = Path.GetFileNameWithoutExtension(AppIdentity.AppExecutableName);
        foreach (var proc in Process.GetProcessesByName(procName))
        {
            using (proc)
            {
                if (proc.Id == currentPid) continue;
                try
                {
                    if (proc.CloseMainWindow())
                    {
                        proc.WaitForExit(3000);
                    }
                    if (!proc.HasExited)
                    {
                        proc.Kill(entireProcessTree: true);
                        proc.WaitForExit(2000);
                    }
                    actions.Add($"Stopped running {AppIdentity.AppName} (PID {proc.Id})");
                }
                catch (Exception ex)
                {
                    warnings.Add($"Could not stop running process PID {proc.Id}: {ex.Message}");
                }
            }
        }
    }

    private static void TryDeleteFileWithDryRun(string path, bool dryRun, List<string> actions, List<string> warnings)
    {
        if (!File.Exists(path)) return;

        if (dryRun)
        {
            actions.Add($"Would delete '{path}'");
            return;
        }

        try
        {
            File.Delete(path);
            actions.Add($"Deleted '{path}'");
        }
        catch (Exception ex)
        {
            warnings.Add($"Could not delete '{path}': {ex.Message}");
        }
    }

    private static void TryDeleteDirectoryWithParentCleanup(string dirPath, bool dryRun, List<string> actions, List<string> warnings)
    {
        if (!Directory.Exists(dirPath)) return;

        if (dryRun)
        {
            actions.Add($"Would delete data directory '{dirPath}'");
            return;
        }

        var deleted = false;
        Exception? lastErr = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Directory.Delete(dirPath, recursive: true);
                deleted = true;
                break;
            }
            catch (Exception ex)
            {
                lastErr = ex;
                Thread.Sleep(150);
            }
        }

        if (deleted)
        {
            actions.Add($"Deleted data directory '{dirPath}'");
            try
            {
                var parent = Path.GetDirectoryName(dirPath);
                if (!string.IsNullOrWhiteSpace(parent) &&
                    Directory.Exists(parent) &&
                    !Directory.EnumerateFileSystemEntries(parent).Any())
                {
                    Directory.Delete(parent, recursive: false);
                    actions.Add($"Removed empty parent directory '{parent}'");
                }
            }
            catch
            {
                // Best-effort parent cleanup.
            }
        }
        else
        {
            warnings.Add($"Could not delete data directory '{dirPath}': {lastErr?.Message}");
        }
    }

    private static void TryCleanTempArtifacts(bool dryRun, List<string> actions)
    {
        try
        {
            var tempRoot = Path.GetTempPath();
            foreach (var dir in Directory.EnumerateDirectories(tempRoot, "kconv-*"))
            {
                if (dryRun)
                {
                    actions.Add($"Would delete temp folder '{dir}'");
                    continue;
                }
                try { Directory.Delete(dir, recursive: true); } catch { /* ignore locked */ }
            }

            foreach (var file in Directory.EnumerateFiles(tempRoot, "kconv-*"))
            {
                if (dryRun)
                {
                    actions.Add($"Would delete temp file '{file}'");
                    continue;
                }
                try { File.Delete(file); } catch { /* ignore locked */ }
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    private static bool TryScheduleSelfDelete(string exePath, bool removeParentIfEmpty)
    {
        try
        {
            var fullExe = Path.GetFullPath(exePath);
            var parentDir = Path.GetDirectoryName(fullExe);
            var cmd = removeParentIfEmpty && !string.IsNullOrWhiteSpace(parentDir)
                ? $"timeout /t 2 /nobreak >nul & del /f /q \"{fullExe}\" & rmdir \"{parentDir}\" 2>nul"
                : $"timeout /t 2 /nobreak >nul & del /f /q \"{fullExe}\"";

            var psi = new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c {cmd}",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };

            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
