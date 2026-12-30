namespace Kerkenez.Converter.Core.Dependencies;

public enum DependencyKind
{
    Ffmpeg,
    Ffprobe,
    EdgeOrChromeHeadless,
    OfficeCom,
    LibreOffice,
    WindowsOcr,
    Ocrmypdf,
    FasterWhisper,
    WhisperRuntime,
    WhisperModels,
    KconvCli
}

public enum DependencyAvailability
{
    Available,
    Missing,
    Outdated,
    Partial
}

public sealed record OcrLanguageInfo(string LanguageTag, string DisplayName);

public sealed record DependencyStatus(
    DependencyKind Kind,
    string Name,
    DependencyAvailability Availability,
    string? ResolvedPath = null,
    string? Version = null,
    string? Details = null,
    string? InstallHint = null,
    bool Required = false);

public sealed record DependencyReport(
    DateTimeOffset CheckedAtUtc,
    IReadOnlyList<DependencyStatus> Items,
    IReadOnlyList<OcrLanguageInfo> OcrLanguages);
