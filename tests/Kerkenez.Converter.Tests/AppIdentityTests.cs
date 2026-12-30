using System.IO;
using Kerkenez.Converter.Core;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class AppIdentityTests
{
    [Fact]
    public void IdentityConstants_MatchProjectConventions()
    {
        Assert.Equal("Kerkenez Converter", AppIdentity.AppName);
        Assert.Equal("kconv", AppIdentity.CliName);
        Assert.Equal("KerkenezConverter.exe", AppIdentity.AppExecutableName);
        Assert.Equal("kconv.exe", AppIdentity.CliExecutableName);
        Assert.Equal("KerkenezDev", AppIdentity.GitHubOwner);
        Assert.Equal("KerkenezConverter", AppIdentity.GitHubRepo);
        Assert.Equal("MIT", AppIdentity.License);
        Assert.Equal("https://github.com/KerkenezDev/KerkenezConverter", AppIdentity.RepositoryUrl);
        Assert.Equal(
            "https://api.github.com/repos/KerkenezDev/KerkenezConverter/releases/latest",
            AppIdentity.LatestReleaseApiUrl);
    }

    [Fact]
    public void Version_IsSemanticVersionWithoutBuildMetadata()
    {
        Assert.Matches(@"^\d+\.\d+\.\d+", AppIdentity.Version);
        Assert.DoesNotContain('+', AppIdentity.Version);
    }

    [Fact]
    public void GetDefaultCliInstallPath_UsesExpectedSubdirectoryLayout()
    {
        const string fakeLocalAppData = @"C:\TestLocalAppData";
        var dir = AppIdentity.GetDefaultCliInstallDirectory(fakeLocalAppData);
        var path = AppIdentity.GetDefaultCliInstallPath(fakeLocalAppData);

        Assert.Equal(@"C:\TestLocalAppData\Programs\Kerkenez\bin", dir);
        Assert.Equal(@"C:\TestLocalAppData\Programs\Kerkenez\bin\kconv.exe", path);
    }

    [Fact]
    public void GetDefaultCliInstallPath_DefaultResolvesToKconvExe()
    {
        var path = AppIdentity.GetDefaultCliInstallPath();
        Assert.EndsWith(Path.Combine("Programs", "Kerkenez", "bin", "kconv.exe"), path, StringComparison.OrdinalIgnoreCase);
    }
}
