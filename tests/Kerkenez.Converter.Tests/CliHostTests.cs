using System.IO;
using System.Text.Json;
using Kerkenez.Converter.Cli;
using Kerkenez.Converter.Core;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class CliHostTests
{
    [Fact]
    public async Task InfoJson_ReturnsValidStructuredMetadata()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await CliHost.InvokeAsync(["info", "--json"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Empty(stderr.ToString());

        using var doc = JsonDocument.Parse(stdout.ToString());
        var root = doc.RootElement;
        Assert.Equal(AppIdentity.AppName, root.GetProperty("app").GetString());
        Assert.Equal(AppIdentity.CliName, root.GetProperty("cli").GetString());
        Assert.Equal(AppIdentity.Version, root.GetProperty("version").GetString());
        Assert.Equal(AppIdentity.License, root.GetProperty("license").GetString());
        Assert.Equal(AppIdentity.RepositoryUrl, root.GetProperty("repository").GetString());
        Assert.Equal(AppIdentity.GetDefaultCliInstallPath(), root.GetProperty("cliInstallPath").GetString());
        Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("runtime").GetString()));
    }

    [Fact]
    public async Task InfoText_ReturnsHumanReadableSummary()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await CliHost.InvokeAsync(["info"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Empty(stderr.ToString());
        var text = stdout.ToString();
        Assert.Contains("Kerkenez Converter", text);
        Assert.Contains("kconv", text);
        Assert.Contains("MIT", text);
    }

    [Fact]
    public async Task Help_ListsInfoSubcommand()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await CliHost.InvokeAsync(["--help"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Contains("info", stdout.ToString());
    }

    [Fact]
    public async Task UnknownCommand_ReturnsNonZeroAndWritesError()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await CliHost.InvokeAsync(["nonexistent-command"], stdout, stderr);

        Assert.NotEqual(0, exitCode);
        Assert.False(string.IsNullOrWhiteSpace(stderr.ToString()));
    }
}
