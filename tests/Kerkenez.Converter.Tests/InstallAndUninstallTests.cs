using System.IO;
using System.Text.Json;
using Kerkenez.Converter.Cli;
using Kerkenez.Converter.Core;
using Kerkenez.Converter.Core.Install;
using Microsoft.Win32;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class InstallAndUninstallTests : IDisposable
{
    private readonly string _root;
    private readonly string _testRegSubKey;

    public InstallAndUninstallTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-inst-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _testRegSubKey = $@"Software\KerkenezConverterTest_{Guid.NewGuid():N}";
    }

    public void Dispose()
    {
        UninstallRegistrationService.Unregister(_testRegSubKey);
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
        }
    }

    [Theory]
    [InlineData(new[] { "--uninstall" }, false, false, false, false)]
    [InlineData(new[] { "/uninstall", "/quiet" }, true, false, false, false)]
    [InlineData(new[] { "-uninstall", "-q", "--keep-data" }, true, true, false, false)]
    [InlineData(new[] { "--uninstall", "--silent", "--keep-cli", "--dry-run" }, true, false, true, true)]
    [InlineData(new[] { "uninstall", "-y" }, true, false, false, false)]
    public void UninstallArguments_ParsesAllSwitchesAndAliases(
        string[] args,
        bool expectedQuiet,
        bool expectedKeepData,
        bool expectedKeepCli,
        bool expectedDryRun)
    {
        Assert.True(UninstallArguments.TryParse(args, out var opts));
        Assert.Equal(expectedQuiet, opts.Quiet);
        Assert.Equal(expectedKeepData, opts.KeepData);
        Assert.Equal(expectedKeepCli, opts.KeepCli);
        Assert.Equal(expectedDryRun, opts.DryRun);
    }

    [Fact]
    public void UninstallArguments_ReturnsFalseForNormalArgs()
    {
        Assert.False(UninstallArguments.TryParse([], out _));
        Assert.False(UninstallArguments.TryParse(["list", "--json"], out _));
        Assert.False(UninstallArguments.TryParse(["info"], out _));
    }

    [Fact]
    public void UserPathManager_AppendAndRemove_HandlesCaseTrailingSlashAndSiblings()
    {
        const string binDir = @"C:\Users\Test\AppData\Local\Programs\Kerkenez\bin";
        const string basePath = @"C:\Windows\System32;C:\Tools\";

        var added = UserPathManager.AppendIfMissing(basePath, binDir);
        Assert.Equal(@"C:\Windows\System32;C:\Tools\;" + binDir, added);

        // Duplicate detection ignores case, quotes, and trailing slash.
        Assert.Null(UserPathManager.AppendIfMissing(added + "\\", "\"" + binDir.ToUpperInvariant() + "\\\""));

        // Removal strips only the target entry and preserves siblings.
        var removed = UserPathManager.RemoveIfPresent(@"C:\Windows\System32;" + binDir + @"\;C:\Tools", binDir);
        Assert.Equal(@"C:\Windows\System32;C:\Tools", removed);

        Assert.Null(UserPathManager.RemoveIfPresent(basePath, binDir));
    }

    [Fact]
    public void UninstallRegistrationService_RegistersHealsAndUnregistersIsolatedTestKey()
    {
        var fakeInstallDir = Path.Combine(_root, "KerkenezConverter");
        Directory.CreateDirectory(fakeInstallDir);
        var fakeExe = Path.Combine(fakeInstallDir, AppIdentity.AppExecutableName);
        File.WriteAllBytes(fakeExe, new byte[2048]);

        // Initial registration
        Assert.True(UninstallRegistrationService.RegisterOrHeal(fakeExe, _testRegSubKey));

        using (var key = Registry.CurrentUser.OpenSubKey(_testRegSubKey))
        {
            Assert.NotNull(key);
            Assert.Equal(AppIdentity.AppName, key!.GetValue("DisplayName"));
            Assert.Equal(AppIdentity.Version, key.GetValue("DisplayVersion"));
            Assert.Equal(AppIdentity.Publisher, key.GetValue("Publisher"));
            Assert.Equal($"{fakeExe},0", key.GetValue("DisplayIcon"));
            Assert.Equal(fakeInstallDir, key.GetValue("InstallLocation"));
            Assert.Equal($"\"{fakeExe}\" --uninstall", key.GetValue("UninstallString"));
            Assert.Equal($"\"{fakeExe}\" --uninstall --quiet", key.GetValue("QuietUninstallString"));
            Assert.Equal(AppIdentity.RepositoryUrl, key.GetValue("URLInfoAbout"));
            Assert.Equal(1, key.GetValue("NoModify"));
            Assert.Equal(1, key.GetValue("NoRepair"));
            Assert.NotNull(key.GetValue("InstallDate"));
        }

        // Second call when values already match is a no-op.
        Assert.False(UninstallRegistrationService.RegisterOrHeal(fakeExe, _testRegSubKey));

        // Corrupt InstallLocation -> heals immediately.
        using (var key = Registry.CurrentUser.OpenSubKey(_testRegSubKey, writable: true))
        {
            key!.SetValue("InstallLocation", @"C:\Stale\Path");
        }
        Assert.True(UninstallRegistrationService.RegisterOrHeal(fakeExe, _testRegSubKey));
        using (var key = Registry.CurrentUser.OpenSubKey(_testRegSubKey))
        {
            Assert.Equal(fakeInstallDir, key!.GetValue("InstallLocation"));
        }

        // Unregister removes key cleanly.
        Assert.True(UninstallRegistrationService.Unregister(_testRegSubKey));
        using (var key = Registry.CurrentUser.OpenSubKey(_testRegSubKey))
        {
            Assert.Null(key);
        }
    }

    [Fact]
    public void AppUninstallService_IsSafeInstalledAppFolder_BlocksDevAndBuildDirectories()
    {
        Assert.True(AppUninstallService.IsSafeInstalledAppFolder(
            @"C:\Users\Test\AppData\Local\Programs\Kerkenez\KerkenezConverter\KerkenezConverter.exe"));

        Assert.False(AppUninstallService.IsSafeInstalledAppFolder(
            @"C:\Users\Test\Repo\src\Kerkenez.Converter.App\bin\Debug\net10.0-windows10.0.19041.0\KerkenezConverter.exe"));

        Assert.False(AppUninstallService.IsSafeInstalledAppFolder(
            @"C:\Users\Test\Repo\publish\release\KerkenezConverter.exe"));

        Assert.False(AppUninstallService.IsSafeInstalledAppFolder(
            @"C:\Users\Test\Desktop\KerkenezConverter.exe"));
    }

    [Fact]
    public void AppUninstallService_DryRun_DoesNotDeleteAnything()
    {
        var env = CreateSandboxEnvironment(out var paths);
        var report = AppUninstallService.Uninstall(
            new UninstallOptions(Quiet: true, DryRun: true, ScheduleSelfDelete: false),
            env);

        Assert.True(report.Succeeded);
        Assert.True(report.DryRun);
        Assert.NotEmpty(report.Actions);

        Assert.True(File.Exists(paths.KconvExe));
        Assert.True(File.Exists(paths.StartMenuShortcut));
        Assert.True(File.Exists(paths.DesktopShortcut));
        Assert.True(Directory.Exists(paths.LocalConverterData));
        Assert.Contains(PowerShellAliasInstaller.StartMarker, File.ReadAllText(paths.PsProfile));
        using var key = Registry.CurrentUser.OpenSubKey(_testRegSubKey);
        Assert.NotNull(key);
    }

    [Fact]
    public void AppUninstallService_RemovesOwnArtifacts_AndPreservesSiblingKerkenezApps()
    {
        var env = CreateSandboxEnvironment(out var paths);
        var report = AppUninstallService.Uninstall(
            new UninstallOptions(Quiet: true, KeepData: false, KeepCli: false, DryRun: false, ScheduleSelfDelete: false),
            env);

        Assert.True(report.Succeeded);
        Assert.Empty(report.Warnings);

        // Our artifacts are removed.
        Assert.False(File.Exists(paths.KconvExe));
        Assert.False(File.Exists(paths.KconvOldExe));
        Assert.False(File.Exists(paths.StartMenuShortcut));
        Assert.False(File.Exists(paths.DesktopShortcut));
        Assert.False(File.Exists(paths.AppBackupExe));
        Assert.False(Directory.Exists(paths.LocalConverterData));
        Assert.False(Directory.Exists(paths.RoamingConverterData));
        Assert.DoesNotContain(PowerShellAliasInstaller.StartMarker, File.ReadAllText(paths.PsProfile));
        Assert.Contains("Set-Alias ll Get-ChildItem", File.ReadAllText(paths.PsProfile));
        using (var key = Registry.CurrentUser.OpenSubKey(_testRegSubKey))
        {
            Assert.Null(key);
        }

        // Sibling Kerkenez artifacts MUST be preserved.
        Assert.True(File.Exists(paths.SiblingCliExe));
        Assert.True(File.Exists(paths.SiblingShortcut));
        Assert.True(Directory.Exists(paths.SiblingDataDir));
    }

    [Fact]
    public void AppUninstallService_KeepDataAndKeepCli_PreservesRequestedArtifacts()
    {
        var env = CreateSandboxEnvironment(out var paths);
        var report = AppUninstallService.Uninstall(
            new UninstallOptions(Quiet: true, KeepData: true, KeepCli: true, DryRun: false, ScheduleSelfDelete: false),
            env);

        Assert.True(report.Succeeded);
        Assert.False(File.Exists(paths.StartMenuShortcut));
        Assert.False(File.Exists(paths.DesktopShortcut));
        using (var key = Registry.CurrentUser.OpenSubKey(_testRegSubKey))
        {
            Assert.Null(key);
        }

        Assert.True(File.Exists(paths.KconvExe));
        Assert.True(Directory.Exists(paths.LocalConverterData));
        Assert.Contains(PowerShellAliasInstaller.StartMarker, File.ReadAllText(paths.PsProfile));
    }

    [Fact]
    public async Task Cli_UninstallAndDoubleDashUninstall_DryRunJson_WorkEndToEnd()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit1 = await CliHost.InvokeAsync(["--uninstall", "--dry-run", "--json"], stdout, stderr);
        Assert.Equal(0, exit1);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("actions").GetArrayLength() > 0);
        }

        stdout.GetStringBuilder().Clear();
        var exit2 = await CliHost.InvokeAsync(["uninstall", "--dry-run", "--keep-data", "--keep-cli", "--json"], stdout, stderr);
        Assert.Equal(0, exit2);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("keepData").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("keepCli").GetBoolean());
        }
    }

    private UninstallEnvironmentOverrides CreateSandboxEnvironment(out SandboxPaths paths)
    {
        var localAppData = Path.Combine(_root, "LocalAppData");
        var roamingAppData = Path.Combine(_root, "RoamingAppData");
        var programsDir = Path.Combine(_root, "Programs");
        var desktopDir = Path.Combine(_root, "Desktop");

        var appInstallDir = Path.Combine(localAppData, "Programs", "Kerkenez", "KerkenezConverter");
        var binDir = Path.Combine(localAppData, "Programs", "Kerkenez", "bin");
        var localConvData = Path.Combine(localAppData, "Kerkenez", "Converter");
        var roamingConvData = Path.Combine(roamingAppData, "Kerkenez", "Converter");
        var siblingDataDir = Path.Combine(localAppData, "Kerkenez", "Ticket");
        var startMenuKerkenez = Path.Combine(programsDir, "Kerkenez");
        var psProfile = Path.Combine(_root, "Microsoft.PowerShell_profile.ps1");

        Directory.CreateDirectory(appInstallDir);
        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(localConvData);
        Directory.CreateDirectory(roamingConvData);
        Directory.CreateDirectory(siblingDataDir);
        Directory.CreateDirectory(startMenuKerkenez);
        Directory.CreateDirectory(desktopDir);

        var appExe = Path.Combine(appInstallDir, AppIdentity.AppExecutableName);
        var appBackupExe = Path.Combine(appInstallDir, "KerkenezConverter_old.exe");
        var kconvExe = Path.Combine(binDir, AppIdentity.CliExecutableName);
        var kconvOldExe = Path.Combine(binDir, "kconv_old.exe");
        var siblingCliExe = Path.Combine(binDir, "kticket.exe");
        var startMenuShortcut = Path.Combine(startMenuKerkenez, "Kerkenez Converter.lnk");
        var siblingShortcut = Path.Combine(startMenuKerkenez, "Kerkenez Ticket.lnk");
        var desktopShortcut = Path.Combine(desktopDir, "Kerkenez Converter.lnk");

        File.WriteAllBytes(appExe, new byte[128]);
        File.WriteAllBytes(appBackupExe, new byte[64]);
        File.WriteAllBytes(kconvExe, new byte[64]);
        File.WriteAllBytes(kconvOldExe, new byte[32]);
        File.WriteAllBytes(siblingCliExe, new byte[64]);
        File.WriteAllText(Path.Combine(localConvData, "theme.json"), "{}");
        File.WriteAllText(Path.Combine(roamingConvData, "settings.json"), "{}");
        File.WriteAllText(Path.Combine(siblingDataDir, "keep.txt"), "keep");
        File.WriteAllBytes(startMenuShortcut, [1, 2]);
        File.WriteAllBytes(siblingShortcut, [1, 2]);
        File.WriteAllBytes(desktopShortcut, [1, 2]);
        File.WriteAllText(psProfile,
            "Set-Alias ll Get-ChildItem\r\n\r\n" +
            PowerShellAliasInstaller.StartMarker + "\r\n" +
            "function compressmyvideo { & kconv compressmyvideo @args }\r\n" +
            PowerShellAliasInstaller.EndMarker + "\r\n");

        UninstallRegistrationService.RegisterOrHeal(appExe, _testRegSubKey);

        paths = new SandboxPaths(
            appExe, appBackupExe, kconvExe, kconvOldExe, siblingCliExe,
            startMenuShortcut, siblingShortcut, desktopShortcut,
            localConvData, roamingConvData, siblingDataDir, psProfile);

        return new UninstallEnvironmentOverrides(
            ExePath: appExe,
            LocalAppDataDirectory: localAppData,
            AppDataDirectory: roamingAppData,
            ProgramsDirectory: programsDir,
            DesktopDirectory: desktopDir,
            RegistrySubKeyPath: _testRegSubKey,
            PowerShellProfilePaths: [psProfile],
            ManageProcesses: false,
            ManageUserPath: false,
            CleanTempFolder: false);
    }

    private sealed record SandboxPaths(
        string AppExe,
        string AppBackupExe,
        string KconvExe,
        string KconvOldExe,
        string SiblingCliExe,
        string StartMenuShortcut,
        string SiblingShortcut,
        string DesktopShortcut,
        string LocalConverterData,
        string RoamingConverterData,
        string SiblingDataDir,
        string PsProfile);
}
