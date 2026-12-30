namespace Kerkenez.Converter.Core.Install;

public enum CliInstallState
{
    NotInstalled,
    UpdateAvailable,
    UpToDate
}

public sealed record CliReleaseAsset(string Name, string DownloadUrl, long SizeBytes);

public sealed record CliReleaseInfo(
    string TagName,
    string Version,
    string HtmlUrl,
    CliReleaseAsset CliAsset,
    CliReleaseAsset? ChecksumAsset);

public sealed record CliCheckResult(
    CliInstallState State,
    string InstallPath,
    string? InstalledVersion,
    CliReleaseInfo LatestRelease,
    bool IsInstallDirOnUserPath);

public sealed record CliInstallResult(
    bool Succeeded,
    string InstallPath,
    string InstalledVersion,
    bool ChecksumVerified,
    string? ErrorMessage = null);
