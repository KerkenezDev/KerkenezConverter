using Kerkenez.Converter.App.ViewModels;
using Kerkenez.Converter.Cli;
using Kerkenez.Converter.Core;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class ArchitectureBoundaryTests
{
    private static string[] GetReferencedNames(Type anchor) =>
        anchor.Assembly.GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToArray();

    [Fact]
    public void Core_HasNoUiOrShellDependencies()
    {
        var refs = GetReferencedNames(typeof(AppIdentity));
        string[] forbidden =
        [
            "PresentationFramework",
            "PresentationCore",
            "WindowsBase",
            "System.Windows.Forms",
            "CommunityToolkit.Mvvm",
            "KerkenezConverter",
            "kconv"
        ];

        foreach (var name in forbidden)
        {
            Assert.DoesNotContain(refs, r => string.Equals(r, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Cli_ReferencesCoreOnly_NotAppOrUi()
    {
        var refs = GetReferencedNames(typeof(CliHost));

        Assert.Contains(refs, r => string.Equals(r, "Kerkenez.Converter.Core", StringComparison.OrdinalIgnoreCase));

        string[] forbidden =
        [
            "KerkenezConverter",
            "PresentationFramework",
            "PresentationCore",
            "System.Windows.Forms"
        ];

        foreach (var name in forbidden)
        {
            Assert.DoesNotContain(refs, r => string.Equals(r, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void App_ReferencesCore_AndDoesNotReferenceCli()
    {
        var refs = GetReferencedNames(typeof(MainWindowViewModel));

        Assert.Contains(refs, r => string.Equals(r, "Kerkenez.Converter.Core", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(refs, r => string.Equals(r, "kconv", StringComparison.OrdinalIgnoreCase));
    }
}
