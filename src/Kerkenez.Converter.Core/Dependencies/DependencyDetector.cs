using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Install;
using Kerkenez.Converter.Core.Tools.Ocr;
using Microsoft.Win32;

namespace Kerkenez.Converter.Core.Dependencies;

public interface IDependencyDetector
{
    Task<DependencyReport> DetectAsync(CancellationToken cancellationToken = default);
}

public sealed class DependencyDetector(
    IEnvironmentProbe envProbe,
    IOcrLanguageProbe ocrProbe,
    IExternalProcessRunner processRunner) : IDependencyDetector
{
    private readonly IEnvironmentProbe _env = envProbe ?? throw new ArgumentNullException(nameof(envProbe));
    private readonly IOcrLanguageProbe _ocr = ocrProbe ?? throw new ArgumentNullException(nameof(ocrProbe));
    private readonly IExternalProcessRunner _proc = processRunner ?? throw new ArgumentNullException(nameof(processRunner));

    public DependencyDetector()
        : this(new SystemEnvironmentProbe(), new WinRtOcrLanguageProbe(), new ExternalProcessRunner())
    {
    }

    public async Task<DependencyReport> DetectAsync(CancellationToken cancellationToken = default)
    {
        var items = new List<DependencyStatus>(9);

        var ffmpegPath = FindExecutable(
            "ffmpeg.exe",
            GetFfmpegExtraDirectories());
        items.Add(await BuildMediaToolStatusAsync(
            DependencyKind.Ffmpeg,
            "FFmpeg",
            ffmpegPath,
            "Install via WinGet: winget install Gyan.FFmpeg",
            cancellationToken).ConfigureAwait(false));

        var ffprobePath = FindExecutable(
            "ffprobe.exe",
            GetFfmpegExtraDirectories());
        items.Add(await BuildMediaToolStatusAsync(
            DependencyKind.Ffprobe,
            "FFprobe",
            ffprobePath,
            "Installed together with FFmpeg (winget install Gyan.FFmpeg).",
            cancellationToken).ConfigureAwait(false));

        items.Add(DetectBrowser());
        items.Add(DetectOfficeCom());
        items.Add(DetectLibreOffice());

        var ocrLanguages = _ocr.GetInstalledLanguages();
        items.Add(DetectWindowsOcr(ocrLanguages));

        items.Add(DetectPathTool(
            DependencyKind.Ocrmypdf,
            "OCRmyPDF",
            "ocrmypdf.exe",
            "Optional fallback for deskew/clean PDF OCR (pip install ocrmypdf)."));

        items.Add(DetectPathTool(
            DependencyKind.FasterWhisper,
            "faster-whisper",
            "faster-whisper.exe",
            "Optional Python transcription bridge (pip install faster-whisper)."));

        var whisperManager = new WhisperRuntimeManager();
        items.Add(DetectWhisperRuntime(whisperManager));
        items.Add(DetectWhisperModels(whisperManager));

        items.Add(DetectKconvCli());

        return new DependencyReport(DateTimeOffset.UtcNow, items, ocrLanguages);
    }

    private async Task<DependencyStatus> BuildMediaToolStatusAsync(
        DependencyKind kind,
        string name,
        string? path,
        string installHint,
        CancellationToken cancellationToken)
    {
        if (path is null)
        {
            return new DependencyStatus(kind, name, DependencyAvailability.Missing, InstallHint: installHint);
        }

        string? version = null;
        try
        {
            var result = await _proc.RunAsync(
                new ProcessRunRequest(path, ["-version"], Timeout: TimeSpan.FromSeconds(3)),
                cancellationToken).ConfigureAwait(false);

            if (!result.TimedOut && result.ExitCode == 0 && !string.IsNullOrWhiteSpace(result.StandardOutput))
            {
                version = result.StandardOutput
                    .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault()
                    ?.Trim();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            version = _env.GetFileVersion(path);
        }

        return new DependencyStatus(
            kind,
            name,
            DependencyAvailability.Available,
            ResolvedPath: path,
            Version: version);
    }

    private DependencyStatus DetectBrowser()
    {
        var pf86 = _env.GetSpecialFolder(Environment.SpecialFolder.ProgramFilesX86);
        var pf = _env.GetSpecialFolder(Environment.SpecialFolder.ProgramFiles);
        var local = _env.GetSpecialFolder(Environment.SpecialFolder.LocalApplicationData);

        var candidates = new[]
        {
            Path.Combine(pf86, "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(pf, "Microsoft", "Edge", "Application", "msedge.exe"),
            Path.Combine(pf, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(pf86, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(local, "Google", "Chrome", "Application", "chrome.exe"),
            Path.Combine(pf, "BraveSoftware", "Brave-Browser", "Application", "brave.exe"),
            Path.Combine(local, "BraveSoftware", "Brave-Browser", "Application", "brave.exe")
        };

        var resolved = candidates.FirstOrDefault(_env.FileExists)
            ?? FindExecutable("msedge.exe", [])
            ?? FindExecutable("chrome.exe", [])
            ?? FindExecutable("brave.exe", []);

        if (resolved is null)
        {
            return new DependencyStatus(
                DependencyKind.EdgeOrChromeHeadless,
                "Edge / Chrome Headless",
                DependencyAvailability.Missing,
                InstallHint: "Install Microsoft Edge, Google Chrome, or Brave for Markdown-to-PDF rendering.");
        }

        var browserName = resolved.EndsWith("msedge.exe", StringComparison.OrdinalIgnoreCase)
            ? "Microsoft Edge"
            : resolved.EndsWith("brave.exe", StringComparison.OrdinalIgnoreCase)
                ? "Brave"
                : "Google Chrome";

        return new DependencyStatus(
            DependencyKind.EdgeOrChromeHeadless,
            "Edge / Chrome Headless",
            DependencyAvailability.Available,
            ResolvedPath: resolved,
            Version: _env.GetFileVersion(resolved),
            Details: browserName);
    }

    private DependencyStatus DetectOfficeCom()
    {
        var found = new List<string>(3);
        if (_env.RegistrySubKeyExists(RegistryHive.ClassesRoot, "PowerPoint.Application")) found.Add("PowerPoint");
        if (_env.RegistrySubKeyExists(RegistryHive.ClassesRoot, "Word.Application")) found.Add("Word");
        if (_env.RegistrySubKeyExists(RegistryHive.ClassesRoot, "Excel.Application")) found.Add("Excel");

        return found.Count switch
        {
            3 => new DependencyStatus(
                DependencyKind.OfficeCom,
                "Microsoft Office COM",
                DependencyAvailability.Available,
                Details: "Registered: PowerPoint, Word, Excel"),
            > 0 => new DependencyStatus(
                DependencyKind.OfficeCom,
                "Microsoft Office COM",
                DependencyAvailability.Partial,
                Details: $"Registered: {string.Join(", ", found)}",
                InstallHint: "Optional: install missing Office apps or LibreOffice for full Office-to-PDF coverage."),
            _ => new DependencyStatus(
                DependencyKind.OfficeCom,
                "Microsoft Office COM",
                DependencyAvailability.Missing,
                InstallHint: "Optional: install Microsoft Office or LibreOffice for .pptx/.docx/.xlsx -> PDF.")
        };
    }

    private DependencyStatus DetectLibreOffice()
    {
        var pf = _env.GetSpecialFolder(Environment.SpecialFolder.ProgramFiles);
        var pf86 = _env.GetSpecialFolder(Environment.SpecialFolder.ProgramFilesX86);

        var candidates = new[]
        {
            Path.Combine(pf, "LibreOffice", "program", "soffice.exe"),
            Path.Combine(pf86, "LibreOffice", "program", "soffice.exe")
        };

        var resolved = candidates.FirstOrDefault(_env.FileExists) ?? FindExecutable("soffice.exe", []);
        if (resolved is null)
        {
            return new DependencyStatus(
                DependencyKind.LibreOffice,
                "LibreOffice",
                DependencyAvailability.Missing,
                InstallHint: "Optional fallback for Office-to-PDF (winget install TheDocumentFoundation.LibreOffice).");
        }

        return new DependencyStatus(
            DependencyKind.LibreOffice,
            "LibreOffice",
            DependencyAvailability.Available,
            ResolvedPath: resolved,
            Version: _env.GetFileVersion(resolved));
    }

    private static DependencyStatus DetectWindowsOcr(IReadOnlyList<OcrLanguageInfo> languages)
    {
        const string hint =
            "Install language packs in Windows Settings -> Time & Language -> Language & region (or PowerShell: Install-Language tr-TR / en-US).";

        if (languages.Count == 0)
        {
            return new DependencyStatus(
                DependencyKind.WindowsOcr,
                "Windows OCR",
                DependencyAvailability.Missing,
                Details: "No OCR language packs detected.",
                InstallHint: hint);
        }

        var tags = string.Join(", ", languages.Select(l => l.LanguageTag));
        return new DependencyStatus(
            DependencyKind.WindowsOcr,
            "Windows OCR",
            DependencyAvailability.Available,
            Details: $"{languages.Count} language pack(s): {tags}",
            InstallHint: hint);
    }

    private DependencyStatus DetectPathTool(
        DependencyKind kind,
        string name,
        string executableName,
        string installHint)
    {
        var resolved = FindExecutable(executableName, []);
        if (resolved is null)
        {
            return new DependencyStatus(kind, name, DependencyAvailability.Missing, InstallHint: installHint);
        }

        return new DependencyStatus(
            kind,
            name,
            DependencyAvailability.Available,
            ResolvedPath: resolved,
            Version: _env.GetFileVersion(resolved));
    }

    private static DependencyStatus DetectWhisperRuntime(WhisperRuntimeManager manager)
    {
        var runtimes = manager.GetInstalledRuntimes();
        if (runtimes.Count == 0)
        {
            return new DependencyStatus(
                DependencyKind.WhisperRuntime,
                "Whisper.net Runtime",
                DependencyAvailability.Missing,
                ResolvedPath: manager.RuntimesDirectory,
                Details: "Optional — auto-downloads on first run.",
                InstallHint: "Select CPU or Vulkan GPU in Video / Audio to Text.");
        }

        var labels = string.Join(", ", runtimes.Select(r => r.Backend));
        return new DependencyStatus(
            DependencyKind.WhisperRuntime,
            "Whisper.net Runtime",
            DependencyAvailability.Available,
            ResolvedPath: runtimes[0].DirectoryPath,
            Version: WhisperRuntimeManager.RuntimePackageVersion,
            Details: $"Installed: {labels}");
    }

    private static DependencyStatus DetectWhisperModels(WhisperRuntimeManager manager)
    {
        var models = manager.GetInstalledModels();
        if (models.Count == 0)
        {
            return new DependencyStatus(
                DependencyKind.WhisperModels,
                "Whisper Models",
                DependencyAvailability.Missing,
                ResolvedPath: manager.ModelsDirectory,
                Details: "Optional — auto-downloads on first run.",
                InstallHint: "Pick Tiny / Base / Small / Large v3 Turbo in Video / Audio to Text.");
        }

        var totalBytes = models.Sum(m => m.SizeBytes);
        var modelList = string.Join(", ", models.Select(m => $"{m.Id} ({FileMetadataInspector.FormatBytes(m.SizeBytes)})"));
        var folder = Path.GetDirectoryName(models[0].Path) ?? manager.ModelsDirectory;

        return new DependencyStatus(
            DependencyKind.WhisperModels,
            "Whisper Models",
            DependencyAvailability.Available,
            ResolvedPath: folder,
            Version: $"{models.Count} cached ({FileMetadataInspector.FormatBytes(totalBytes)})",
            Details: $"Installed: {modelList}");
    }

    private DependencyStatus DetectKconvCli()
    {
        var localAppData = _env.GetSpecialFolder(Environment.SpecialFolder.LocalApplicationData);
        var defaultPath = AppIdentity.GetDefaultCliInstallPath(
            string.IsNullOrWhiteSpace(localAppData) ? null : localAppData);

        var resolved = _env.FileExists(defaultPath)
            ? defaultPath
            : FindExecutable(AppIdentity.CliExecutableName, []);

        if (resolved is null)
        {
            return new DependencyStatus(
                DependencyKind.KconvCli,
                "kconv CLI",
                DependencyAvailability.Missing,
                InstallHint: "Use 'Install / Update kconv CLI' in the app or install via KerkenezInstaller.");
        }

        var version = _env.GetFileVersion(resolved);
        if (!string.IsNullOrWhiteSpace(version))
        {
            var plusIdx = version.IndexOf('+');
            if (plusIdx > 0) version = version[..plusIdx];
        }
        var availability = DependencyAvailability.Available;
        string? details = null;
        string? hint = null;

        if (!string.IsNullOrWhiteSpace(version) && SemVerComparer.Compare(version, AppIdentity.Version) < 0)
        {
            availability = DependencyAvailability.Outdated;
            details = $"Installed v{version}; app is v{AppIdentity.Version}.";
            hint = "Use 'Install / Update kconv CLI' to pull the matching release from GitHub.";
        }

        return new DependencyStatus(
            DependencyKind.KconvCli,
            "kconv CLI",
            availability,
            ResolvedPath: resolved,
            Version: version,
            Details: details,
            InstallHint: hint);
    }

    private IEnumerable<string> GetFfmpegExtraDirectories()
    {
        var local = _env.GetSpecialFolder(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
        {
            yield return Path.Combine(local, "Microsoft", "WinGet", "Links");
            yield return Path.Combine(local, "Programs", "Kerkenez", "tools", "ffmpeg", "bin");
        }
        yield return @"C:\ffmpeg\bin";
    }

    private string? FindExecutable(string fileName, IEnumerable<string> extraDirectories)
    {
        var pathVar = _env.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVar))
        {
            foreach (var rawDir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var candidate = Path.Combine(rawDir.Trim('"'), fileName);
                if (_env.FileExists(candidate))
                {
                    return candidate;
                }
            }
        }

        foreach (var dir in extraDirectories)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var candidate = Path.Combine(dir, fileName);
            if (_env.FileExists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
