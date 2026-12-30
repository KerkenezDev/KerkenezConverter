using System.IO.Compression;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Tools.Ocr;

public sealed record WhisperModelSpec(
    string Id,
    string Label,
    string LanguageGroup,
    string DownloadSize,
    string MemoryRequired,
    string Summary);

public sealed class WhisperRuntimeManager
{
    public const string RuntimePackageVersion = "1.9.6";

    public static readonly IReadOnlyList<WhisperModelSpec> ModelCatalog =
    [
        new("tiny", "Tiny", "Any Language", "75 MB", "~390 MB RAM", "Download ~75 MB · Memory ~390 MB RAM/VRAM · Fastest draft"),
        new("base", "Base", "Any Language", "148 MB", "~500 MB RAM", "Download ~148 MB · Memory ~500 MB RAM/VRAM · Recommended everyday balance"),
        new("small", "Small", "Any Language", "488 MB", "~1.0 GB RAM", "Download ~488 MB · Memory ~1.0 GB RAM/VRAM · High multilingual accuracy"),
        new("large-v3-turbo", "Large v3 Turbo", "Any Language", "1.6 GB", "~2.2 GB RAM", "Download ~1.6 GB · Memory ~2.2 GB RAM/VRAM · Best accuracy & speed"),
        new("tiny.en", "Tiny (EN)", "English", "75 MB", "~390 MB RAM", "Download ~75 MB · Memory ~390 MB RAM/VRAM · Fastest English draft"),
        new("base.en", "Base (EN)", "English", "148 MB", "~500 MB RAM", "Download ~148 MB · Memory ~500 MB RAM/VRAM · Fast & accurate English"),
        new("small.en", "Small (EN)", "English", "488 MB", "~1.0 GB RAM", "Download ~488 MB · Memory ~1.0 GB RAM/VRAM · Best English-only accuracy")
    ];

    public static readonly string[] SupportedModels =
        ModelCatalog.Select(m => m.Id).ToArray();

    public static readonly IReadOnlyList<ToolOptionChoice> ModelChoices =
        ModelCatalog.Select(m => new ToolOptionChoice(
            Value: m.Id,
            Label: m.Label,
            Group: m.LanguageGroup,
            Details: $"{m.DownloadSize} · {m.MemoryRequired}",
            Description: m.Summary)).ToArray();

    public static readonly string[] SupportedBackends = ["cpu", "vulkan"];

    public static readonly IReadOnlyList<ToolOptionChoice> RuntimeChoices =
    [
        new("cpu", "CPU", Details: "Universal", Description: "Runs on any Windows CPU (~50 MB runtime download)"),
        new("vulkan", "Vulkan GPU", Details: "AMD / Intel / NVIDIA", Description: "GPU-accelerated via Vulkan across AMD, Intel, and NVIDIA")
    ];

    private readonly HttpClient _http;
    private readonly string _rootDirectory;
    private readonly string? _legacyRootDirectory;

    public WhisperRuntimeManager(HttpClient? httpClient = null, string? rootDirectoryOverride = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        if (!string.IsNullOrWhiteSpace(rootDirectoryOverride))
        {
            _rootDirectory = Path.GetFullPath(rootDirectoryOverride);
            _legacyRootDirectory = null;
        }
        else
        {
            _rootDirectory = AppIdentity.GetDownloadsDirectory();
            _legacyRootDirectory = AppIdentity.GetAppDataDirectory();
        }
    }

    public string RootDirectory => _rootDirectory;
    public string ModelsDirectory => Path.Combine(_rootDirectory, "models", "whisper");
    public string RuntimesDirectory => Path.Combine(_rootDirectory, "runtimes", "whisper");

    private string? LegacyModelsDirectory => _legacyRootDirectory is null
        ? null
        : Path.Combine(_legacyRootDirectory, "models", "whisper");

    private string? LegacyRuntimesDirectory => _legacyRootDirectory is null
        ? null
        : Path.Combine(_legacyRootDirectory, "runtimes", "whisper");

    public string GetModelPath(string modelName) =>
        Path.Combine(ModelsDirectory, $"ggml-{modelName.Trim().ToLowerInvariant()}.bin");

    public string GetRuntimeDirectory(string backend) =>
        Path.Combine(RuntimesDirectory, backend.Trim().ToLowerInvariant(), RuntimePackageVersion);

    public string? TryGetInstalledModelPath(string modelName)
    {
        var normalized = modelName.Trim().ToLowerInvariant();
        var primary = GetModelPath(normalized);
        if (File.Exists(primary) && new FileInfo(primary).Length > 0)
        {
            return primary;
        }

        if (LegacyModelsDirectory is not null)
        {
            var legacy = Path.Combine(LegacyModelsDirectory, $"ggml-{normalized}.bin");
            if (File.Exists(legacy) && new FileInfo(legacy).Length > 0)
            {
                return legacy;
            }
        }

        return null;
    }

    public bool IsModelInstalled(string modelName) => TryGetInstalledModelPath(modelName) is not null;

    public string? TryGetInstalledRuntimeDirectory(string backend)
    {
        var normalized = backend.Trim().ToLowerInvariant();
        var primary = GetRuntimeDirectory(normalized);
        if (HasNativeDlls(primary))
        {
            return primary;
        }

        if (LegacyRuntimesDirectory is not null)
        {
            var legacy = Path.Combine(LegacyRuntimesDirectory, normalized, RuntimePackageVersion);
            if (HasNativeDlls(legacy))
            {
                return legacy;
            }
        }

        return null;
    }

    public bool IsRuntimeInstalled(string backend) => TryGetInstalledRuntimeDirectory(backend) is not null;

    public IReadOnlyList<(string Id, string Path, long SizeBytes)> GetInstalledModels()
    {
        var found = new Dictionary<string, (string Path, long SizeBytes)>(StringComparer.OrdinalIgnoreCase);

        void Scan(string? dir)
        {
            if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, "ggml-*.bin", SearchOption.TopDirectoryOnly))
            {
                var info = new FileInfo(file);
                if (info.Length <= 0) continue;
                var stem = Path.GetFileNameWithoutExtension(file);
                if (stem.StartsWith("ggml-", StringComparison.OrdinalIgnoreCase))
                {
                    var id = stem["ggml-".Length..];
                    found.TryAdd(id, (file, info.Length));
                }
            }
        }

        Scan(ModelsDirectory);
        Scan(LegacyModelsDirectory);

        return found
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => (kv.Key, kv.Value.Path, kv.Value.SizeBytes))
            .ToList();
    }

    public IReadOnlyList<(string Backend, string DirectoryPath)> GetInstalledRuntimes()
    {
        var list = new List<(string Backend, string DirectoryPath)>();
        foreach (var backend in SupportedBackends)
        {
            var dir = TryGetInstalledRuntimeDirectory(backend);
            if (dir is not null)
            {
                list.Add((backend, dir));
            }
        }
        return list;
    }

    public IReadOnlyList<ToolOptionChoice> BuildModelChoices()
    {
        return ModelCatalog.Select(m =>
        {
            var installed = IsModelInstalled(m.Id);
            return new ToolOptionChoice(
                Value: m.Id,
                Label: m.Label,
                Group: m.LanguageGroup,
                Details: installed ? $"Installed · {m.DownloadSize}" : $"{m.DownloadSize} · {m.MemoryRequired}",
                Description: installed
                    ? $"Installed locally · Memory {m.MemoryRequired} · Ready for offline use"
                    : m.Summary);
        }).ToArray();
    }

    public IReadOnlyList<ToolOptionChoice> BuildRuntimeChoices()
    {
        return RuntimeChoices.Select(c =>
        {
            var installed = IsRuntimeInstalled(c.Value);
            if (!installed) return c;
            return new ToolOptionChoice(
                Value: c.Value,
                Label: c.Label,
                Group: c.Group,
                Details: $"Installed · {c.Details}",
                Description: $"Installed locally (v{RuntimePackageVersion}) · {c.Description}");
        }).ToArray();
    }

    public static string GetModelDownloadUrl(string modelName) =>
        $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-{modelName.Trim().ToLowerInvariant()}.bin";

    public static string GetRuntimePackageUrl(string backend)
    {
        var pkgId = backend.Trim().ToLowerInvariant() switch
        {
            "cpu" => "whisper.net.runtime",
            "vulkan" => "whisper.net.runtime.vulkan",
            _ => throw new ArgumentOutOfRangeException(
                nameof(backend),
                backend,
                "Unsupported Whisper runtime backend. Supported backends: cpu, vulkan.")
        };
        return $"https://api.nuget.org/v3-flatcontainer/{pkgId}/{RuntimePackageVersion}/{pkgId}.{RuntimePackageVersion}.nupkg";
    }

    public async Task<string> EnsureModelAsync(
        string modelName,
        bool allowDownload,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var modelPath = GetModelPath(modelName);
        if (File.Exists(modelPath) && new FileInfo(modelPath).Length > 0)
        {
            return modelPath;
        }

        // Migrate existing model from legacy folder so users don't re-download multi-GB files.
        var existing = TryGetInstalledModelPath(modelName);
        if (existing is not null)
        {
            try
            {
                Directory.CreateDirectory(ModelsDirectory);
                File.Move(existing, modelPath, overwrite: false);
                return modelPath;
            }
            catch
            {
                return existing;
            }
        }

        if (!allowDownload)
        {
            throw new FileNotFoundException(
                $"Whisper model '{modelName}' is not cached at '{modelPath}' and auto-download is disabled.",
                modelPath);
        }

        Directory.CreateDirectory(ModelsDirectory);
        var url = GetModelDownloadUrl(modelName);
        var tmpPath = modelPath + ".tmp";

        await DownloadFileAsync(url, tmpPath, progress, cancellationToken).ConfigureAwait(false);
        File.Move(tmpPath, modelPath, overwrite: true);
        return modelPath;
    }

    public async Task<string> EnsureRuntimeAsync(
        string backend,
        bool allowDownload,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var runtimeDir = GetRuntimeDirectory(backend);
        if (HasNativeDlls(runtimeDir))
        {
            return runtimeDir;
        }

        // Migrate existing runtime from legacy folder if present.
        var existing = TryGetInstalledRuntimeDirectory(backend);
        if (existing is not null)
        {
            try
            {
                var parent = Path.GetDirectoryName(runtimeDir)!;
                Directory.CreateDirectory(parent);
                Directory.Move(existing, runtimeDir);
                return runtimeDir;
            }
            catch
            {
                return existing;
            }
        }

        if (!allowDownload)
        {
            throw new DirectoryNotFoundException(
                $"Whisper.net native runtime '{backend}' (v{RuntimePackageVersion}) is not cached at '{runtimeDir}' and auto-download is disabled.");
        }

        var parentDir = Path.GetDirectoryName(runtimeDir)!;
        Directory.CreateDirectory(parentDir);

        var tempNupkg = Path.Combine(parentDir, $"{backend}-{Guid.NewGuid():N}.nupkg.tmp");
        var tempExtract = Path.Combine(parentDir, $"{backend}-{Guid.NewGuid():N}.extract");

        try
        {
            await DownloadFileAsync(GetRuntimePackageUrl(backend), tempNupkg, progress, cancellationToken).ConfigureAwait(false);
            Directory.CreateDirectory(tempExtract);

            var extractedAny = false;
            using (var zip = ZipFile.OpenRead(tempNupkg))
            {
                foreach (var entry in zip.Entries)
                {
                    if (!entry.FullName.StartsWith("runtimes/win-x64/native/", StringComparison.OrdinalIgnoreCase) &&
                        !entry.FullName.StartsWith("build/win-x64/", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!entry.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue;

                    var targetFile = Path.Combine(tempExtract, entry.Name);
                    await using var src = entry.Open();
                    await using var dst = File.Create(targetFile);
                    await src.CopyToAsync(dst, cancellationToken).ConfigureAwait(false);
                    extractedAny = true;
                }
            }

            if (!extractedAny)
            {
                throw new InvalidDataException(
                    $"Downloaded Whisper runtime package for '{backend}' did not contain win-x64 native DLLs.");
            }

            if (Directory.Exists(runtimeDir))
            {
                Directory.Delete(runtimeDir, recursive: true);
            }
            Directory.Move(tempExtract, runtimeDir);
            return runtimeDir;
        }
        finally
        {
            TryDeleteFile(tempNupkg);
            TryDeleteDir(tempExtract);
        }
    }

    private async Task DownloadFileAsync(
        string url,
        string destinationTmp,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        try
        {
            using var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            var totalBytes = resp.Content.Headers.ContentLength ?? 0L;
            await using var netStream = await resp.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await using var fs = new FileStream(destinationTmp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

            var buffer = new byte[81920];
            long read = 0;
            int n;
            while ((n = await netStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, n), cancellationToken).ConfigureAwait(false);
                read += n;
                if (totalBytes > 0)
                {
                    progress?.Report(Math.Clamp(read / (double)totalBytes, 0d, 1d));
                }
            }
        }
        catch
        {
            TryDeleteFile(destinationTmp);
            throw;
        }
    }

    private static bool HasNativeDlls(string dir) =>
        Directory.Exists(dir) &&
        Directory.EnumerateFiles(dir, "*.dll", SearchOption.TopDirectoryOnly).Any();

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best-effort */ }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { /* best-effort */ }
    }
}
