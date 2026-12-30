using System.Globalization;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class AudioFormatTool : IConversionTool
{
    public const string ToolId = "audio-format";

    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _ffmpegResolver;

    public AudioFormatTool()
        : this(new ExternalProcessRunner(), null)
    {
    }

    public AudioFormatTool(
        IExternalProcessRunner processRunner,
        Func<string?>? ffmpegResolver = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _ffmpegResolver = ffmpegResolver ?? FfmpegToolHelpers.ResolveFfmpeg;
    }

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.VideoAndAudio,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Convert / Normalize Audio",
        Description: "Converts audio across MP3, WAV, FLAC, M4A, Opus, and OGG with optional trim and EBU R128 loudness normalization (loudnorm).",
        CliCommand: "audio format",
        CliAliases: ["convertaudio"],
        SupportedExtensions: FfmpegToolHelpers.AudioExtensions,
        Options:
        [
            new ToolOptionDefinition("format", "Target format", "Output audio codec/container.", ToolOptionKind.Enum, "mp3", ["mp3", "wav", "flac", "m4a", "opus", "ogg"], Choices: FfmpegToolHelpers.AudioFormatChoices),
            new ToolOptionDefinition("bitrate-kbps", "Bitrate kbps", "Target bitrate for lossy formats.", ToolOptionKind.Integer, 192, MinValue: 32, MaxValue: 320),
            new ToolOptionDefinition("sample-rate", "Sample rate (Hz)", "Optional output sample rate (0 = keep original).", ToolOptionKind.Integer, 0, MinValue: 0, MaxValue: 192000),
            new ToolOptionDefinition("channels", "Channels", "Keep original, downmix mono, or force stereo.", ToolOptionKind.Enum, "keep", ["keep", "mono", "stereo"], Choices: FfmpegToolHelpers.AudioChannelChoices),
            new ToolOptionDefinition("normalize", "Loudness normalize", "Apply EBU R128 loudnorm filter.", ToolOptionKind.Boolean, false),
            new ToolOptionDefinition("target-lufs", "Target LUFS", "Integrated loudness target for loudnorm.", ToolOptionKind.Double, -16.0, MinValue: -36.0, MaxValue: -5.0, VisibleWhenOptionKey: "normalize", VisibleWhenOptionValue: "true"),
            new ToolOptionDefinition("start", "Start time", "Optional trim start timestamp.", ToolOptionKind.String),
            new ToolOptionDefinition("end", "End time", "Optional trim end timestamp.", ToolOptionKind.String),
            new ToolOptionDefinition("duration", "Duration", "Optional trim duration.", ToolOptionKind.String)
        ],
        RequiredDependencies: ["FFmpeg"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Audio file path is required.");
        var format = options.GetString("format", "mp3")!;
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, FfmpegToolHelpers.GetAudioExtension(format));
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var format = request.Options.GetString("format", "mp3")!.ToLowerInvariant();
        var bitrateKbps = request.Options.GetInt("bitrate-kbps", 192);
        var sampleRate = request.Options.GetInt("sample-rate", 0);
        var channels = request.Options.GetString("channels", "keep")!.ToLowerInvariant();
        var normalize = request.Options.GetBool("normalize", false);
        var targetLufs = request.Options.GetDouble("target-lufs", -16.0);
        var startRaw = request.Options.GetString("start");
        var endRaw = request.Options.GetString("end");
        var durRaw = request.Options.GetString("duration");

        if (!string.IsNullOrWhiteSpace(endRaw) && !string.IsNullOrWhiteSpace(durRaw))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "Specify either --end or --duration, not both.");
        }

        TimeSpan? startTs = null;
        if (!string.IsNullOrWhiteSpace(startRaw))
        {
            if (!FfmpegToolHelpers.TryParseTimestamp(startRaw, out var parsedStart))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Invalid start timestamp '{startRaw}'.");
            }
            startTs = parsedStart;
        }

        TimeSpan? durTs = null;
        if (!string.IsNullOrWhiteSpace(endRaw))
        {
            if (!FfmpegToolHelpers.TryParseTimestamp(endRaw, out var endTs))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Invalid end timestamp '{endRaw}'.");
            }
            var baseStart = startTs ?? TimeSpan.Zero;
            if (endTs <= baseStart)
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "End timestamp must be greater than start timestamp.");
            }
            durTs = endTs - baseStart;
        }
        else if (!string.IsNullOrWhiteSpace(durRaw))
        {
            if (!FfmpegToolHelpers.TryParseTimestamp(durRaw, out var parsedDur) || parsedDur <= TimeSpan.Zero)
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Invalid duration '{durRaw}'. Must be > 0.");
            }
            durTs = parsedDur;
        }

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would convert '{Path.GetFileName(inputPath)}' -> {format.ToUpperInvariant()}{(normalize ? " (loudnorm)" : string.Empty)}.");
        }

        var ffmpeg = _ffmpegResolver();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.MissingFfmpegMessage);
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var args = new List<string> { "-y" };
        if (startTs.HasValue) args.AddRange(["-ss", FfmpegToolHelpers.FormatFfmpegSeconds(startTs.Value)]);
        args.AddRange(["-i", inputPath]);
        if (durTs.HasValue) args.AddRange(["-t", FfmpegToolHelpers.FormatFfmpegSeconds(durTs.Value)]);
        args.Add("-vn");

        if (normalize)
        {
            var lufsStr = targetLufs.ToString("0.#", CultureInfo.InvariantCulture);
            args.AddRange(["-af", $"loudnorm=I={lufsStr}:TP=-1.5:LRA=11"]);
        }

        if (sampleRate > 0) args.AddRange(["-ar", sampleRate.ToString(CultureInfo.InvariantCulture)]);
        if (channels == "mono") args.AddRange(["-ac", "1"]);
        else if (channels == "stereo") args.AddRange(["-ac", "2"]);

        FfmpegToolHelpers.AppendAudioCodecArgs(args, format, bitrateKbps);
        args.Add(request.OutputPath);

        var res = await _processRunner.RunAsync(
            new ProcessRunRequest(ffmpeg, args, Timeout: TimeSpan.FromMinutes(15)),
            cancellationToken).ConfigureAwait(false);

        if (res.ExitCode != 0 || !File.Exists(request.OutputPath))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.TrimError(res));
        }

        var outBytes = new FileInfo(request.OutputPath).Length;
        progress?.Report(new ConversionProgress(1d, "Done"));
        return new ConversionResult(
            true,
            [request.OutputPath],
            inputBytes,
            outBytes,
            $"Converted '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}'{(normalize ? " (normalized)" : string.Empty)}.",
            Metadata: new Dictionary<string, string>
            {
                ["format"] = format,
                ["normalize"] = normalize ? "true" : "false"
            });
    }
}
