using System.IO.Compression;

namespace Kerkenez.Converter.Core.Tools.Ocr;

public sealed class WhisperRuntimeManager
{
    public const string RuntimePackageVersion = "1.9.6";

    public static readonly string[] SupportedModels =
    [
        "tiny", "tiny.en", "base", "base.en", "small", "small.en",
        "medium", "medium.en", "large-v3", "large-v3-turbo"
    ];

    public static readonly string[] SupportedBackends = ["cpu", "vulkan", "cuda"];

    private readonly HttpClient _http;
    private readonly string _rootDirectory;

    public WhisperRuntimeManager(HttpClient? httpClient = null, string? rootDirectoryOverride = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(30) };
        _rootDirectory = !string.IsNullOrWhiteSpace(rootDirectoryOverride)
            ? Path.GetFullPath(rootDirectoryOverride)
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Kerkenez",
                "Converter");
    }

    public string ModelsDirectory => Path.Combine(_rootDirectory, "models", "whisper");
    public string RuntimesDirectory => Path.Combine(_rootDirectory, "runtimes", "whisper");

    public string GetModelPath(string modelName) =>
        Path.Combine(ModelsDirectory, $"ggml-{modelName.Trim().ToLowerInvariant()}.bin");

    public string GetRuntimeDirectory(string backend) =>
        Path.Combine(RuntimesDirectory, backend.Trim().ToLowerInvariant(), RuntimePackageVersion);

    public static string GetModelDownloadUrl(string modelName) =>
        $"https://huggingface.co/ggerganov/whisper.cpp/resolve/main/ggml-{modelName.Trim().ToLowerInvariant()}.bin";

    public static string GetRuntimePackageUrl(string backend)
    {
        var pkgId = backend.Trim().ToLowerInvariant() switch
        {
            "vulkan" => "whisper.net.runtime.vulkan",
            "cuda" => "whisper.net.runtime.cuda",
            _ => "whisper.net.runtime"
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
        if (Directory.Exists(runtimeDir) &&
            Directory.EnumerateFiles(runtimeDir, "*.dll", SearchOption.TopDirectoryOnly).Any())
        {
            return runtimeDir;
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

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best-effort */ }
    }

    private static void TryDeleteDir(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); } catch { /* best-effort */ }
    }
}
