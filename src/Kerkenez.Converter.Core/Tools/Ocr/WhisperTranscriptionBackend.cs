using System.Runtime.InteropServices;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace Kerkenez.Converter.Core.Tools.Ocr;

public interface ITranscriptionBackend
{
    Task<IReadOnlyList<TranscriptSegment>> TranscribeWavAsync(
        string wavPath,
        string modelName,
        string runtimeBackend,
        string language,
        bool useVad,
        bool allowDownload,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed class WhisperNetTranscriptionBackend(WhisperRuntimeManager runtimeManager) : ITranscriptionBackend
{
    private static readonly SemaphoreSlim InferenceGate = new(1, 1);
    private readonly WhisperRuntimeManager _runtimeManager = runtimeManager ?? throw new ArgumentNullException(nameof(runtimeManager));

    public WhisperNetTranscriptionBackend() : this(new WhisperRuntimeManager())
    {
    }

    public async Task<IReadOnlyList<TranscriptSegment>> TranscribeWavAsync(
        string wavPath,
        string modelName,
        string runtimeBackend,
        string language,
        bool useVad,
        bool allowDownload,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        await InferenceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var modelPath = await _runtimeManager
                .EnsureModelAsync(modelName, allowDownload, progress, cancellationToken)
                .ConfigureAwait(false);

            var runtimeDir = await _runtimeManager
                .EnsureRuntimeAsync(runtimeBackend, allowDownload, progress, cancellationToken)
                .ConfigureAwait(false);

            ConfigureWhisperRuntimeLoader(runtimeDir, runtimeBackend);

            using var factory = WhisperFactory.FromPath(modelPath);
            var builder = factory.CreateBuilder();

            if (string.IsNullOrWhiteSpace(language) || string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
            {
                if (modelName.EndsWith(".en", StringComparison.OrdinalIgnoreCase))
                {
                    builder.WithLanguage("en");
                }
                else
                {
                    builder.WithLanguageDetection();
                }
            }
            else
            {
                builder.WithLanguage(language.Trim());
            }

            if (useVad)
            {
                builder.WithNoSpeechThreshold(0.6f);
            }

            await using var processor = builder.Build();
            await using var wavStream = File.OpenRead(wavPath);

            var segments = new List<TranscriptSegment>();
            await foreach (var seg in processor.ProcessAsync(wavStream, cancellationToken).ConfigureAwait(false))
            {
                var text = seg.Text?.Trim();
                if (!string.IsNullOrEmpty(text))
                {
                    segments.Add(new TranscriptSegment(seg.Start, seg.End, text));
                }
            }

            return segments;
        }
        finally
        {
            InferenceGate.Release();
        }
    }

    private static void ConfigureWhisperRuntimeLoader(string runtimeDir, string runtimeBackend)
    {
        var isVulkan = string.Equals(runtimeBackend.Trim(), "vulkan", StringComparison.OrdinalIgnoreCase);

        // Whisper.net's NativeLibraryLoader calls Path.GetDirectoryName(RuntimeOptions.LibraryPath)
        // and then probes:
        //   - CPU:    <base>\runtimes\win-x64\
        //   - Vulkan: <base>\runtimes\vulkan\win-x64\
        var targetSubDir = isVulkan
            ? Path.Combine(runtimeDir, "runtimes", "vulkan", "win-x64")
            : Path.Combine(runtimeDir, "runtimes", "win-x64");

        Directory.CreateDirectory(targetSubDir);

        foreach (var dllPath in Directory.EnumerateFiles(runtimeDir, "*.dll", SearchOption.TopDirectoryOnly))
        {
            var destPath = Path.Combine(targetSubDir, Path.GetFileName(dllPath));
            if (File.Exists(destPath)) continue;

            if (!CreateHardLink(destPath, dllPath, IntPtr.Zero))
            {
                File.Copy(dllPath, destPath, overwrite: false);
            }
        }

        // Pass a synthetic file path inside runtimeDir so Path.GetDirectoryName returns runtimeDir.
        RuntimeOptions.LibraryPath = Path.Combine(runtimeDir, "whisper.probe");
        RuntimeOptions.RuntimeLibraryOrder = isVulkan
            ? [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu]
            : [RuntimeLibrary.Cpu];
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateHardLinkW", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);
}
