using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using Kerkenez.Converter.Core.Install;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class GitHubCliInstallerTests : IDisposable
{
    private readonly string _root;

    public GitHubCliInstallerTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void SemVerComparer_HandlesPrefixesPrereleasesAndFourPartVersions()
    {
        Assert.True(SemVerComparer.Compare("v0.1.0", "v0.2.0") < 0);
        Assert.True(SemVerComparer.Compare("0.2.0-beta.1", "0.2.0") < 0);
        Assert.True(SemVerComparer.Compare("0.2.0-alpha.1", "0.2.0-beta.1") < 0);
        Assert.Equal(0, SemVerComparer.Compare("v1.0.0", "1.0.0.0"));
        Assert.True(SemVerComparer.Compare("1.2.0", "1.1.9") > 0);
    }

    [Fact]
    public async Task CheckStatusAsync_DetectsNotInstalledUpdateAvailableAndUpToDate()
    {
        var json = """
        {
          "tag_name": "v0.2.0",
          "html_url": "https://github.com/KerkenezDev/KerkenezConverter/releases/tag/v0.2.0",
          "assets": [
            { "name": "kconv.exe", "browser_download_url": "https://example.test/kconv.exe", "size": 5 },
            { "name": "kconv.exe.sha256", "browser_download_url": "https://example.test/kconv.exe.sha256", "size": 76 }
          ]
        }
        """;

        using var http = new HttpClient(new StubHandler(_ => JsonResponse(json)));
        var installer = new GitHubCliInstaller(http, Path.Combine(_root, "kconv.exe"));

        var notInstalled = await installer.CheckStatusAsync();
        Assert.Equal(CliInstallState.NotInstalled, notInstalled.State);

        var outdated = await installer.CheckStatusAsync(installedVersionOverride: "0.1.0");
        Assert.Equal(CliInstallState.UpdateAvailable, outdated.State);

        var upToDate = await installer.CheckStatusAsync(installedVersionOverride: "0.2.0");
        Assert.Equal(CliInstallState.UpToDate, upToDate.State);
    }

    [Fact]
    public async Task InstallOrUpdateAsync_VerifiesSha256AndWritesAtomically()
    {
        var payload = Encoding.UTF8.GetBytes("fake-kconv-binary-payload-v0.2.0");
        var hash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        var installPath = Path.Combine(_root, "bin", "kconv.exe");
        var progressValues = new List<double>();

        var releaseJson = $$"""
        {
          "tag_name": "v0.2.0",
          "html_url": "https://example.test/rel",
          "assets": [
            { "name": "kconv.exe", "browser_download_url": "https://example.test/kconv.exe", "size": {{payload.Length}} },
            { "name": "kconv.exe.sha256", "browser_download_url": "https://example.test/kconv.exe.sha256", "size": 76 }
          ]
        }
        """;

        using var http = new HttpClient(new StubHandler(req => req.RequestUri!.AbsoluteUri switch
        {
            var u when u.EndsWith("releases/latest") => JsonResponse(releaseJson),
            "https://example.test/kconv.exe" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(payload) },
            "https://example.test/kconv.exe.sha256" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{hash}  kconv.exe") },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        }));

        var installer = new GitHubCliInstaller(http, installPath);
        var result = await installer.InstallOrUpdateAsync(progress: new Progress<double>(v => progressValues.Add(v)));

        Assert.True(result.Succeeded);
        Assert.True(result.ChecksumVerified);
        Assert.Equal("0.2.0", result.InstalledVersion);
        Assert.Equal(payload, await File.ReadAllBytesAsync(installPath));
        Assert.False(File.Exists(installPath + ".tmp"));
    }

    [Fact]
    public async Task InstallOrUpdateAsync_ChecksumMismatch_PreservesExistingBinaryAndCleansTmp()
    {
        var installPath = Path.Combine(_root, "kconv.exe");
        var existingBytes = Encoding.UTF8.GetBytes("existing-good-cli");
        await File.WriteAllBytesAsync(installPath, existingBytes);

        var release = new CliReleaseInfo(
            "v0.2.0",
            "0.2.0",
            "https://example.test/rel",
            new CliReleaseAsset("kconv.exe", "https://example.test/bad.exe", 3),
            new CliReleaseAsset("kconv.exe.sha256", "https://example.test/bad.sha256", 64));

        using var http = new HttpClient(new StubHandler(req => req.RequestUri!.AbsoluteUri switch
        {
            "https://example.test/bad.exe" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("bad"u8.ToArray()) },
            "https://example.test/bad.sha256" => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("0000000000000000000000000000000000000000000000000000000000000000  kconv.exe")
            },
            _ => new HttpResponseMessage(HttpStatusCode.NotFound)
        }));

        var installer = new GitHubCliInstaller(http, installPath);
        var result = await installer.InstallOrUpdateAsync(release);

        Assert.False(result.Succeeded);
        Assert.Contains("mismatch", result.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(existingBytes, await File.ReadAllBytesAsync(installPath));
        Assert.False(File.Exists(installPath + ".tmp"));
    }

    [Fact]
    public async Task GetLatestReleaseAsync_ThrowsWhenKconvAssetMissing()
    {
        var json = """{ "tag_name": "v0.2.0", "assets": [] }""";
        using var http = new HttpClient(new StubHandler(_ => JsonResponse(json)));
        var installer = new GitHubCliInstaller(http, Path.Combine(_root, "kconv.exe"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => installer.GetLatestReleaseAsync());
    }

    private static HttpResponseMessage JsonResponse(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
