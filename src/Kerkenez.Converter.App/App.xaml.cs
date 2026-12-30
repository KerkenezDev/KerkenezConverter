using System.Threading;
using System.Windows;
using Kerkenez.Converter.Core;
using Kerkenez.Converter.Core.Install;

namespace Kerkenez.Converter.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 1. Handle --uninstall [--quiet|-q|-s|/quiet] [--keep-data] [--keep-cli] [--dry-run]
        if (UninstallArguments.TryParse(e.Args, out var uninstallOptions))
        {
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            var exitCode = HandleUninstall(uninstallOptions);
            Shutdown(exitCode);
            return;
        }

        // 2. Register or heal HKCU Uninstall registry entry & existing shortcuts on startup.
        UninstallRegistrationService.RegisterOrHeal();
        ShortcutService.HealExistingShortcuts();

        // 3. Single-instance guard.
        _singleInstanceMutex = new Mutex(true, AppIdentity.MainUiMutexName, out var createdNew);
        if (!createdNew)
        {
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            Shutdown(0);
            return;
        }

        var window = new MainWindow();
        MainWindow = window;
        ShutdownMode = ShutdownMode.OnMainWindowClose;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_singleInstanceMutex is not null)
        {
            try { _singleInstanceMutex.ReleaseMutex(); } catch { /* best-effort */ }
            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
        }

        base.OnExit(e);
    }

    private static int HandleUninstall(UninstallOptions options)
    {
        if (options.Quiet)
        {
            try
            {
                var report = AppUninstallService.Uninstall(options);
                return report.Succeeded ? 0 : 1;
            }
            catch
            {
                return 1;
            }
        }

        var confirm = MessageBox.Show(
            "Are you sure you want to uninstall Kerkenez Converter?\n\n" +
            "This will remove the Windows Settings app registration, Start Menu / Desktop shortcuts, and (unless kept) the kconv CLI and local app data.",
            "Uninstall Kerkenez Converter",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            return 0;
        }

        var keepData = options.KeepData;
        if (!keepData && AppUninstallService.HasUserData())
        {
            var dataPrompt = MessageBox.Show(
                "Would you like to keep your saved Markdown themes and downloaded Whisper models/runtimes in %LOCALAPPDATA%\\Kerkenez\\Converter?",
                "Keep User Data?",
                MessageBoxButton.YesNoCancel,
                MessageBoxImage.Question);

            if (dataPrompt == MessageBoxResult.Cancel)
            {
                return 0;
            }

            keepData = dataPrompt == MessageBoxResult.Yes;
        }

        var finalOptions = options with { KeepData = keepData };
        var result = AppUninstallService.Uninstall(finalOptions);

        if (result.Succeeded)
        {
            MessageBox.Show(
                result.DryRun
                    ? "Dry run completed:\n\n" + string.Join("\n", result.Actions)
                    : "Kerkenez Converter has been uninstalled.",
                "Uninstall Complete",
                MessageBoxButton.OK,
                MessageBoxImage.Information);
            return 0;
        }

        MessageBox.Show(
            "Uninstall completed with warnings:\n\n" + string.Join("\n", result.Warnings),
            "Uninstall Warning",
            MessageBoxButton.OK,
            MessageBoxImage.Warning);
        return 1;
    }
}
