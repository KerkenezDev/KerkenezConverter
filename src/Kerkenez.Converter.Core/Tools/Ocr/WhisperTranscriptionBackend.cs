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
        var modelPath = await _runtimeManager
            .EnsureModelAsync(modelName, allowDownload, progress, cancellationToken)
            .ConfigureAwait(false);

        var runtimeDir = await _runtimeManager
            .EnsureRuntimeAsync(runtimeBackend, allowDownload, progress, cancellationToken)
            .ConfigureAwait(false);

        RuntimeOptions.LibraryPath = runtimeDir;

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
}
