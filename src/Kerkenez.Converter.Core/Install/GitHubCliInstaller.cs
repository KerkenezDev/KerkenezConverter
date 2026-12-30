using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kerkenez.Converter.Core.Install;

public interface ICliInstaller
{
    string InstallPath { get; }
    Task<CliReleaseInfo> GetLatestReleaseAsync(CancellationToken cancellationToken = default);
    Task<CliCheckResult> CheckStatusAsync(string? installedVersionOverride = null, CancellationToken cancellationToken = default);
    Task<CliInstallResult> InstallOrUpdateAsync(
        CliReleaseInfo? release = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed partial class GitHubCliInstaller(
    HttpClient httpClient,
    string? installPathOverride = null) : ICliInstaller
{
    private readonly HttpClient _http = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    private readonly bool _manageUserPath = string.IsNullOrWhiteSpace(installPathOverride);

    [GeneratedRegex(@"\b[0-9a-fA-F]{64}\b")]
    private static partial Regex Sha256Regex();

    public string InstallPath { get; } = !string.IsNullOrWhiteSpace(installPathOverride)
        ? Path.GetFullPath(installPathOverride)
        : AppIdentity.GetDefaultCliInstallPath();

    public async Task<CliReleaseInfo> GetLatestReleaseAsync(CancellationToken cancellationToken = default)
    {
        using var req = CreateRequest(HttpMethod.Get, AppIdentity.LatestReleaseApiUrl, "application/vnd.github+json");
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();

        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;

        var tagName = root.GetProperty("tag_name").GetString() ?? string.Empty;
        var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? AppIdentity.RepositoryUrl : AppIdentity.RepositoryUrl;
        var version = tagName.TrimStart('v', 'V');

        CliReleaseAsset? cliAsset = null;
        CliReleaseAsset? checksumAsset = null;

        if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assetsProp.EnumerateArray())
            {
                var name = asset.GetProperty("name").GetString() ?? string.Empty;
                var dlUrl = asset.GetProperty("browser_download_url").GetString() ?? string.Empty;
                var size = asset.TryGetProperty("size", out var sizeProp) ? sizeProp.GetInt64() : 0L;

                if (string.Equals(name, AppIdentity.CliExecutableName, StringComparison.OrdinalIgnoreCase))
                {
                    cliAsset = new CliReleaseAsset(name, dlUrl, size);
                }
                else if (string.Equals(name, $"{AppIdentity.CliExecutableName}.sha256", StringComparison.OrdinalIgnoreCase))
                {
                    checksumAsset = new CliReleaseAsset(name, dlUrl, size);
                }
            }
        }

        if (cliAsset is null)
        {
            throw new InvalidOperationException(
                $"Release '{tagName}' does not contain asset '{AppIdentity.CliExecutableName}'.");
        }

        return new CliReleaseInfo(tagName, version, htmlUrl, cliAsset, checksumAsset);
    }

    public async Task<CliCheckResult> CheckStatusAsync(
        string? installedVersionOverride = null,
        CancellationToken cancellationToken = default)
    {
        var latest = await GetLatestReleaseAsync(cancellationToken).ConfigureAwait(false);
        string? installedVersion = installedVersionOverride;

        if (installedVersion is null && File.Exists(InstallPath))
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(InstallPath);
                installedVersion = !string.IsNullOrWhiteSpace(info.ProductVersion)
                    ? info.ProductVersion
                    : info.FileVersion;
            }
            catch
            {
                installedVersion = null;
            }
        }

        var state = installedVersion is null && !File.Exists(InstallPath)
            ? CliInstallState.NotInstalled
            : SemVerComparer.Compare(installedVersion, latest.Version) < 0
                ? CliInstallState.UpdateAvailable
                : CliInstallState.UpToDate;

        var installDir = Path.GetDirectoryName(InstallPath) ?? string.Empty;
        var isOnPath = IsDirectoryOnPath(installDir);

        return new CliCheckResult(state, InstallPath, installedVersion, latest, isOnPath);
    }

    public async Task<CliInstallResult> InstallOrUpdateAsync(
        CliReleaseInfo? release = null,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var tmpPath = InstallPath + ".tmp";
        var targetRelease = release ?? await GetLatestReleaseAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var dir = Path.GetDirectoryName(InstallPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using (var dlReq = CreateRequest(HttpMethod.Get, targetRelease.CliAsset.DownloadUrl))
            using (var dlResp = await _http.SendAsync(dlReq, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
            {
                if (!dlResp.IsSuccessStatusCode)
                {
                    return new CliInstallResult(
                        false,
                        InstallPath,
                        targetRelease.Version,
                        false,
                        $"Download failed with HTTP {(int)dlResp.StatusCode} ({dlResp.ReasonPhrase}).");
                }

                var totalBytes = dlResp.Content.Headers.ContentLength ?? targetRelease.CliAsset.SizeBytes;
                await using var netStream = await dlResp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var fileStream = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long readTotal = 0;
                int bytesRead;

                while ((bytesRead = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead), cancellationToken).ConfigureAwait(false);
                    readTotal += bytesRead;

                    if (totalBytes > 0)
                    {
                        progress?.Report(Math.Clamp(readTotal / (double)totalBytes, 0d, 1d));
                    }
                }
            }

            var checksumVerified = false;
            if (targetRelease.ChecksumAsset is not null)
            {
                using var sumReq = CreateRequest(HttpMethod.Get, targetRelease.ChecksumAsset.DownloadUrl);
                using var sumResp = await _http.SendAsync(sumReq, cancellationToken).ConfigureAwait(false);
                if (!sumResp.IsSuccessStatusCode)
                {
                    TryDelete(tmpPath);
                    return new CliInstallResult(
                        false,
                        InstallPath,
                        targetRelease.Version,
                        false,
                        $"Failed to download checksum file (HTTP {(int)sumResp.StatusCode}).");
                }

                var sumText = await sumResp.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var match = Sha256Regex().Match(sumText);
                if (!match.Success)
                {
                    TryDelete(tmpPath);
                    return new CliInstallResult(
                        false,
                        InstallPath,
                        targetRelease.Version,
                        false,
                        "Checksum file did not contain a valid SHA-256 hash.");
                }

                var expectedHash = match.Value;
                byte[] actualBytes;
                await using (var verifyStream = File.OpenRead(tmpPath))
                {
                    actualBytes = await SHA256.HashDataAsync(verifyStream, cancellationToken).ConfigureAwait(false);
                }

                var actualHash = Convert.ToHexString(actualBytes);
                if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    TryDelete(tmpPath);
                    return new CliInstallResult(
                        false,
                        InstallPath,
                        targetRelease.Version,
                        false,
                        $"SHA-256 checksum mismatch. Expected {expectedHash}, got {actualHash}.");
                }

                checksumVerified = true;
            }

            File.Move(tmpPath, InstallPath, overwrite: true);
            if (_manageUserPath)
            {
                var installDir = Path.GetDirectoryName(InstallPath);
                if (!string.IsNullOrWhiteSpace(installDir))
                {
                    UserPathManager.EnsureDirectoryOnUserPath(installDir);
                }
            }
            progress?.Report(1d);

            return new CliInstallResult(true, InstallPath, targetRelease.Version, checksumVerified);
        }
        catch (OperationCanceledException)
        {
            TryDelete(tmpPath);
            throw;
        }
        catch (Exception ex)
        {
            TryDelete(tmpPath);
            return new CliInstallResult(false, InstallPath, targetRelease.Version, false, ex.Message);
        }
    }

    private static HttpRequestMessage CreateRequest(HttpMethod method, string url, string? accept = null)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("KerkenezConverter", AppIdentity.Version));
        if (!string.IsNullOrWhiteSpace(accept))
        {
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        }
        return req;
    }

    private static bool IsDirectoryOnPath(string targetDir)
    {
        if (string.IsNullOrWhiteSpace(targetDir)) return false;
        var userPath = Environment.GetEnvironmentVariable("PATH", EnvironmentVariableTarget.User);
        if (string.IsNullOrWhiteSpace(userPath)) return false;

        var normalizedTarget = targetDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var entry in userPath.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var normalized = entry.Trim('"').TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(normalized, normalizedTarget, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // Best-effort cleanup.
        }
    }
}
