using System.Globalization;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class AudioExtendTool : IConversionTool
{
    public const string ToolId = "audio-extend";

    private readonly IExternalProcessRunner _processRunner;
    private readonly IMediaProbeService _probeService;
    private readonly Func<string?> _ffmpegResolver;

    public AudioExtendTool()
        : this(new ExternalProcessRunner(), null, null)
    {
    }

    public AudioExtendTool(
        IExternalProcessRunner processRunner,
        IMediaProbeService? probeService = null,
        Func<string?>? ffmpegResolver = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _probeService = probeService ?? new MediaProbeService(_processRunner);
        _ffmpegResolver = ffmpegResolver ?? FfmpegToolHelpers.ResolveFfmpeg;
    }

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.VideoAndAudio,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Loop / Extend Audio",
        Description: "Loops an audio track to a target total duration or fixed repeat count with optional smooth fade-out.",
        CliCommand: "audio extend",
        CliAliases: ["extendmyaudio"],
        SupportedExtensions: FfmpegToolHelpers.AudioExtensions,
        Options:
        [
            new ToolOptionDefinition("duration", "Target duration", "Total target duration (e.g. 00:05:00 or 30). Takes precedence over loops.", ToolOptionKind.String),
            new ToolOptionDefinition("loops", "Total plays (loops)", "Repeat count when duration is not specified (2+).", ToolOptionKind.Integer, 0, MinValue: 0, MaxValue: 1000),
            new ToolOptionDefinition("format", "Output format", "Keep original container/codec or transcode.", ToolOptionKind.Enum, "keep", ["keep", "mp3", "wav", "flac", "m4a", "opus", "ogg"], Choices: FfmpegToolHelpers.AudioFormatWithKeepChoices),
            new ToolOptionDefinition("bitrate-kbps", "Bitrate kbps", "Target bitrate when encoding lossy audio.", ToolOptionKind.Integer, 192, MinValue: 32, MaxValue: 320),
            new ToolOptionDefinition("fade-out-seconds", "Fade-out (s)", "Optional fade-out length at the end of the extended track.", ToolOptionKind.Double, 0.0, MinValue: 0.0, MaxValue: 30.0)
        ],
        RequiredDependencies: ["FFmpeg"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Audio file path is required.");
        var format = options.GetString("format", "keep")!.ToLowerInvariant();
        var ext = format == "keep"
            ? (string.IsNullOrWhiteSpace(Path.GetExtension(input)) ? ".mp3" : Path.GetExtension(input))
            : FfmpegToolHelpers.GetAudioExtension(format);
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ext, "-extended");
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var durRaw = request.Options.GetString("duration");
        var loops = request.Options.GetInt("loops", 0);
        var formatOpt = request.Options.GetString("format", "keep")!.ToLowerInvariant();
        var bitrateKbps = request.Options.GetInt("bitrate-kbps", 192);
        var fadeOutSeconds = request.Options.GetDouble("fade-out-seconds", 0.0);

        TimeSpan? targetDuration = null;
        if (!string.IsNullOrWhiteSpace(durRaw))
        {
            if (!FfmpegToolHelpers.TryParseTimestamp(durRaw, out var parsed) || parsed <= TimeSpan.Zero)
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Invalid target duration '{durRaw}'. Must be > 0.");
            }
            targetDuration = parsed;
        }
        else if (loops < 2)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "Specify either --duration (e.g. 00:02:00 or 30) or --loops >= 2.");
        }

        if (request.DryRun)
        {
            var desc = targetDuration.HasValue
                ? $"duration {FfmpegToolHelpers.FormatFfmpegSeconds(targetDuration.Value)}s"
                : $"{loops} plays";
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would extend '{Path.GetFileName(inputPath)}' to {desc}.");
        }

        var ffmpeg = _ffmpegResolver();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.MissingFfmpegMessage);
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var effectiveFormat = formatOpt == "keep"
            ? Path.GetExtension(request.OutputPath).TrimStart('.').ToLowerInvariant()
            : formatOpt;
        if (effectiveFormat is not ("mp3" or "wav" or "flac" or "m4a" or "aac" or "opus" or "ogg"))
        {
            effectiveFormat = "mp3";
        }

        double? estimatedTotalSeconds = targetDuration?.TotalSeconds;
        if (!estimatedTotalSeconds.HasValue && fadeOutSeconds > 0)
        {
            var probe = await _probeService.ProbeAsync(inputPath, cancellationToken).ConfigureAwait(false);
            if (probe is not null && probe.Duration > TimeSpan.Zero)
            {
                estimatedTotalSeconds = probe.Duration.TotalSeconds * loops;
            }
        }

        var args = new List<string> { "-y" };
        if (targetDuration.HasValue)
        {
            args.AddRange(["-stream_loop", "-1", "-i", inputPath, "-t", FfmpegToolHelpers.FormatFfmpegSeconds(targetDuration.Value)]);
        }
        else
        {
            args.AddRange(["-stream_loop", (loops - 1).ToString(CultureInfo.InvariantCulture), "-i", inputPath]);
        }

        if (fadeOutSeconds > 0 && estimatedTotalSeconds.HasValue && estimatedTotalSeconds.Value > 0.1)
        {
            var actualFade = Math.Min(fadeOutSeconds, estimatedTotalSeconds.Value);
            var fadeStart = Math.Max(0d, estimatedTotalSeconds.Value - actualFade);
            args.AddRange([
                "-af",
                $"afade=t=out:st={fadeStart.ToString("0.###", CultureInfo.InvariantCulture)}:d={actualFade.ToString("0.###", CultureInfo.InvariantCulture)}"
            ]);
        }

        FfmpegToolHelpers.AppendAudioCodecArgs(args, effectiveFormat, bitrateKbps);
        args.Add(request.OutputPath);

        var res = await _processRunner.RunAsync(
            new ProcessRunRequest(ffmpeg, args, Timeout: TimeSpan.FromMinutes(20)),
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
            targetDuration.HasValue
                ? $"Extended '{Path.GetFileName(inputPath)}' to {FfmpegToolHelpers.FormatFfmpegSeconds(targetDuration.Value)}s -> '{Path.GetFileName(request.OutputPath)}'."
                : $"Looped '{Path.GetFileName(inputPath)}' {loops}x -> '{Path.GetFileName(request.OutputPath)}'.",
            Metadata: new Dictionary<string, string>
            {
                ["mode"] = targetDuration.HasValue ? "duration" : "loops",
                ["format"] = effectiveFormat
            });
    }
}
