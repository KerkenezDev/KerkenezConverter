using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Ocr;

public sealed class TranscribeMediaTool : IConversionTool
{
    public const string ToolId = "ai-transcribe";

    public static readonly string[] MediaExtensions =
    [
        ".mp4", ".mkv", ".mov", ".webm", ".avi",
        ".mp3", ".wav", ".m4a", ".flac", ".ogg", ".opus", ".aac", ".wma"
    ];

    private readonly ITranscriptionBackend _whisperBackend;
    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _ffmpegResolver;
    private readonly Func<string?> _fasterWhisperResolver;
    private readonly Func<string?> _whisperCliResolver;

    public TranscribeMediaTool()
        : this(new WhisperNetTranscriptionBackend(), new ExternalProcessRunner(), null, null, null)
    {
    }

    public TranscribeMediaTool(
        ITranscriptionBackend whisperBackend,
        IExternalProcessRunner processRunner,
        Func<string?>? ffmpegResolver = null,
        Func<string?>? fasterWhisperResolver = null,
        Func<string?>? whisperCliResolver = null)
    {
        _whisperBackend = whisperBackend ?? throw new ArgumentNullException(nameof(whisperBackend));
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _ffmpegResolver = ffmpegResolver ?? (() => FindDepPath(DependencyKind.Ffmpeg));
        _fasterWhisperResolver = fasterWhisperResolver ?? (() => FindDepPath(DependencyKind.FasterWhisper));
        _whisperCliResolver = whisperCliResolver ?? (() => FindOnPath("whisper-cli.exe"));
    }

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.OcrAndAi,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Video / Audio to Text",
        Description: "Transcribes speech locally using Whisper.net (on-demand models/runtimes) or optional faster-whisper / whisper-cli.",
        CliCommand: "ai transcribe",
        CliAliases: ["videototext"],
        SupportedExtensions: MediaExtensions,
        Options:
        [
            new ToolOptionDefinition("engine", "Engine", "Transcription backend.", ToolOptionKind.Enum, "auto", ["auto", "whisper-net", "faster-whisper", "whisper-cli"], Choices:
            [
                new("auto", "Auto", Details: "Best available"),
                new("whisper-net", "Whisper.net", Details: "Built-in"),
                new("faster-whisper", "faster-whisper", Details: "External CLI"),
                new("whisper-cli", "whisper-cli", Details: "External CLI")
            ]),
            new ToolOptionDefinition("model", "Model", "Choose a Whisper GGML model (downloaded on-demand).", ToolOptionKind.Enum, "base", WhisperRuntimeManager.SupportedModels, Choices: WhisperRuntimeManager.ModelChoices),
            new ToolOptionDefinition("runtime", "Acceleration", "Native Whisper.net runtime pack (CPU or Vulkan GPU).", ToolOptionKind.Enum, "cpu", WhisperRuntimeManager.SupportedBackends, Choices: WhisperRuntimeManager.RuntimeChoices, VisibleWhenOptionKey: "engine", VisibleWhenOptionValue: "auto|whisper-net"),
            new ToolOptionDefinition("language", "Language", "ISO code (e.g. en, tr) or auto.", ToolOptionKind.String, "auto"),
            new ToolOptionDefinition("format", "Output format", "Transcript export format.", ToolOptionKind.Enum, "srt", ["srt", "vtt", "txt", "md"], Choices:
            [
                new("srt", "SRT", Details: "SubRip subtitles"),
                new("vtt", "WebVTT", Details: "Web subtitles"),
                new("txt", "Plain Text", Details: ".txt transcript"),
                new("md", "Markdown", Details: ".md document")
            ]),
            new ToolOptionDefinition("timestamps", "Include timestamps", "Include timestamps in .txt / .md exports.", ToolOptionKind.Boolean, true),
            new ToolOptionDefinition("vad", "Enable VAD filter", "Filter silent/non-speech spans.", ToolOptionKind.Boolean, true),
            new ToolOptionDefinition("auto-download", "Auto-download model/runtime", "Download missing Whisper GGML model and runtime pack on-demand.", ToolOptionKind.Boolean, true, VisibleWhenOptionKey: "engine", VisibleWhenOptionValue: "auto|whisper-net")
        ],
        RequiredDependencies: ["FFmpeg (for non-16kHz-WAV inputs)"],
        MaxDegreeOfParallelism: 1);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Media file path is required.");
        var fmt = options.GetString("format", "srt")!.ToLowerInvariant();
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, "." + fmt);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var engine = request.Options.GetString("engine", "auto")!.ToLowerInvariant();
        var model = request.Options.GetString("model", "base")!;
        var runtime = request.Options.GetString("runtime", "cpu")!;
        var language = request.Options.GetString("language", "auto")!;
        var format = request.Options.GetString("format", "srt")!.ToLowerInvariant();
        var includeTimestamps = request.Options.GetBool("timestamps", true);
        var useVad = request.Options.GetBool("vad", true);
        var allowDownload = request.Options.GetBool("auto-download", true);

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would transcribe '{Path.GetFileName(inputPath)}' -> {format.ToUpperInvariant()} (engine={engine}, model={model}).");
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var selectedEngine = engine == "auto"
            ? (!string.IsNullOrWhiteSpace(_fasterWhisperResolver()) ? "faster-whisper" : "whisper-net")
            : engine;

        if (selectedEngine == "faster-whisper")
        {
            return await RunFasterWhisperAsync(inputPath, request.OutputPath, inputBytes, model, language, format, cancellationToken)
                .ConfigureAwait(false);
        }

        string? tempWav = null;
        try
        {
            var wavPath = inputPath;
            if (!IsWhisperReady16kMonoWav(inputPath))
            {
                var ffmpeg = _ffmpegResolver();
                if (string.IsNullOrWhiteSpace(ffmpeg))
                {
                    return new ConversionResult(
                        false,
                        [],
                        inputBytes,
                        0,
                        ErrorMessage: "FFmpeg is required to extract 16 kHz mono WAV audio from non-WAV media. Install via: winget install Gyan.FFmpeg");
                }

                tempWav = Path.Combine(Path.GetTempPath(), $"kconv-whisper-{Guid.NewGuid():N}.wav");
                progress?.Report(new ConversionProgress(0.15, "Extracting 16 kHz mono audio via FFmpeg..."));

                var ffRes = await _processRunner.RunAsync(
                    new ProcessRunRequest(
                        ffmpeg,
                        ["-y", "-i", inputPath, "-ar", "16000", "-ac", "1", "-c:a", "pcm_s16le", tempWav],
                        Timeout: TimeSpan.FromMinutes(10)),
                    cancellationToken).ConfigureAwait(false);

                if (ffRes.ExitCode != 0 || !File.Exists(tempWav))
                {
                    return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"FFmpeg audio extraction failed: {ffRes.StandardError.Trim()}");
                }

                wavPath = tempWav;
            }

            if (selectedEngine == "whisper-cli")
            {
                var cliExe = _whisperCliResolver();
                if (string.IsNullOrWhiteSpace(cliExe))
                {
                    return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "whisper-cli.exe was not found on PATH.");
                }

                return await RunWhisperCliAsync(cliExe, wavPath, request.OutputPath, inputBytes, language, format, cancellationToken)
                    .ConfigureAwait(false);
            }

            progress?.Report(new ConversionProgress(0.35, $"Transcribing with Whisper.net ({model} / {runtime})..."));
            var segments = await _whisperBackend.TranscribeWavAsync(
                wavPath, model, runtime, language, useVad, allowDownload, progress: null, cancellationToken)
                .ConfigureAwait(false);

            var formatted = TranscriptFormatter.Format(
                segments, format, Path.GetFileNameWithoutExtension(inputPath), includeTimestamps);

            await File.WriteAllTextAsync(request.OutputPath, formatted, new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);
            var outBytes = new FileInfo(request.OutputPath).Length;
            progress?.Report(new ConversionProgress(1d, "Done"));

            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                outBytes,
                $"Transcribed {segments.Count} segment(s) -> '{Path.GetFileName(request.OutputPath)}'.",
                Metadata: new Dictionary<string, string>
                {
                    ["engine"] = "whisper-net",
                    ["model"] = model,
                    ["runtime"] = runtime,
                    ["segmentCount"] = segments.Count.ToString(CultureInfo.InvariantCulture)
                });
        }
        finally
        {
            if (tempWav is not null)
            {
                try { if (File.Exists(tempWav)) File.Delete(tempWav); } catch { /* best-effort */ }
            }
        }
    }

    private async Task<ConversionResult> RunFasterWhisperAsync(
        string inputPath,
        string outputPath,
        long inputBytes,
        string model,
        string language,
        string format,
        CancellationToken ct)
    {
        var exe = _fasterWhisperResolver();
        if (string.IsNullOrWhiteSpace(exe))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "faster-whisper.exe was not found on PATH.");
        }

        var outDir = Path.GetDirectoryName(Path.GetFullPath(outputPath)) ?? Environment.CurrentDirectory;
        var args = new List<string> { inputPath, "--model", model, "--output_format", format == "md" ? "txt" : format, "--output_dir", outDir };
        if (!string.IsNullOrWhiteSpace(language) && !string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("--language");
            args.Add(language);
        }

        var proc = await _processRunner.RunAsync(new ProcessRunRequest(exe, args, Timeout: TimeSpan.FromMinutes(30)), ct).ConfigureAwait(false);
        if (proc.ExitCode != 0)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: proc.StandardError.Trim());
        }

        var outBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0L;
        return new ConversionResult(
            outBytes > 0,
            outBytes > 0 ? [outputPath] : [],
            inputBytes,
            outBytes,
            outBytes > 0 ? $"Transcribed via faster-whisper -> '{Path.GetFileName(outputPath)}'." : null,
            outBytes > 0 ? null : "faster-whisper finished without producing expected output file.",
            Metadata: new Dictionary<string, string> { ["engine"] = "faster-whisper" });
    }

    private async Task<ConversionResult> RunWhisperCliAsync(
        string cliExe,
        string wavPath,
        string outputPath,
        long inputBytes,
        string language,
        string format,
        CancellationToken ct)
    {
        var baseOut = Path.Combine(Path.GetDirectoryName(outputPath) ?? Environment.CurrentDirectory, Path.GetFileNameWithoutExtension(outputPath));
        var fmtFlag = format switch { "vtt" => "-ovtt", "srt" => "-osrt", _ => "-otxt" };
        var args = new List<string> { "-f", wavPath, "-of", baseOut, fmtFlag };
        if (!string.IsNullOrWhiteSpace(language) && !string.Equals(language, "auto", StringComparison.OrdinalIgnoreCase))
        {
            args.Add("-l");
            args.Add(language);
        }

        var proc = await _processRunner.RunAsync(new ProcessRunRequest(cliExe, args, Timeout: TimeSpan.FromMinutes(30)), ct).ConfigureAwait(false);
        if (proc.ExitCode != 0)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: proc.StandardError.Trim());
        }

        var outBytes = File.Exists(outputPath) ? new FileInfo(outputPath).Length : 0L;
        return new ConversionResult(
            outBytes > 0,
            outBytes > 0 ? [outputPath] : [],
            inputBytes,
            outBytes,
            outBytes > 0 ? $"Transcribed via whisper-cli -> '{Path.GetFileName(outputPath)}'." : null,
            outBytes > 0 ? null : "whisper-cli finished without producing expected output file.");
    }

    internal static bool IsWhisperReady16kMonoWav(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".wav", StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
        {
            return false;
        }

        try
        {
            using var fs = File.OpenRead(path);
            Span<byte> header = stackalloc byte[44];
            if (fs.Read(header) < 44) return false;
            if (!header[..4].SequenceEqual("RIFF"u8) || !header.Slice(8, 4).SequenceEqual("WAVE"u8)) return false;

            var audioFormat = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(20, 2));
            var channels = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(22, 2));
            var sampleRate = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(24, 4));
            var bitsPerSample = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(34, 2));

            return audioFormat == 1 && channels == 1 && sampleRate == 16000 && bitsPerSample == 16;
        }
        catch
        {
            return false;
        }
    }

    private static string? FindDepPath(DependencyKind kind)
    {
        var report = new DependencyDetector().DetectAsync().GetAwaiter().GetResult();
        return report.Items.FirstOrDefault(i => i.Kind == kind)?.ResolvedPath;
    }

    private static string? FindOnPath(string fileName)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(pathVar)) return null;
        foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir.Trim('"'), fileName);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
