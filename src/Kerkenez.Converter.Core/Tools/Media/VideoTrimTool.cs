using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class VideoTrimTool : IConversionTool
{
    public const string ToolId = "video-trim";

    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _ffmpegResolver;

    public VideoTrimTool()
        : this(new ExternalProcessRunner(), null)
    {
    }

    public VideoTrimTool(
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
        Title: "Trim / Cut Video",
        Description: "Cuts a clip from a video by start time plus end timestamp or duration, with frame-accurate or lossless stream-copy mode.",
        CliCommand: "video trim",
        CliAliases: ["trimvideo"],
        SupportedExtensions: FfmpegToolHelpers.VideoExtensions,
        Options:
        [
            new ToolOptionDefinition("start", "Start time", "Timestamp (HH:MM:SS(.ms), MM:SS, or seconds).", ToolOptionKind.String, "00:00:00"),
            new ToolOptionDefinition("end", "End time", "Optional end timestamp (mutually exclusive with duration).", ToolOptionKind.String),
            new ToolOptionDefinition("duration", "Duration", "Optional clip duration (mutually exclusive with end).", ToolOptionKind.String),
            new ToolOptionDefinition("lossless-copy", "Lossless stream copy", "Fast keyframe-aligned cut without re-encoding.", ToolOptionKind.Boolean, false)
        ],
        RequiredDependencies: ["FFmpeg"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Video file path is required.");
        var ext = Path.GetExtension(input);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".mp4";
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ext, "-trimmed");
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var startRaw = request.Options.GetString("start", "00:00:00");
        var endRaw = request.Options.GetString("end");
        var durRaw = request.Options.GetString("duration");
        var losslessCopy = request.Options.GetBool("lossless-copy", false);

        if (!FfmpegToolHelpers.TryParseTimestamp(startRaw, out var startTs))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Invalid start timestamp '{startRaw}'.");
        }

        if (!string.IsNullOrWhiteSpace(endRaw) && !string.IsNullOrWhiteSpace(durRaw))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "Specify either --end or --duration, not both.");
        }

        TimeSpan? clipDuration = null;
        if (!string.IsNullOrWhiteSpace(endRaw))
        {
            if (!FfmpegToolHelpers.TryParseTimestamp(endRaw, out var endTs))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Invalid end timestamp '{endRaw}'.");
            }
            if (endTs <= startTs)
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "End timestamp must be greater than start timestamp.");
            }
            clipDuration = endTs - startTs;
        }
        else if (!string.IsNullOrWhiteSpace(durRaw))
        {
            if (!FfmpegToolHelpers.TryParseTimestamp(durRaw, out var parsedDur) || parsedDur <= TimeSpan.Zero)
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Invalid duration '{durRaw}'. Must be > 0.");
            }
            clipDuration = parsedDur;
        }

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would trim '{Path.GetFileName(inputPath)}' starting at {FfmpegToolHelpers.FormatFfmpegSeconds(startTs)}s.");
        }

        var ffmpeg = _ffmpegResolver();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.MissingFfmpegMessage);
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var startStr = FfmpegToolHelpers.FormatFfmpegSeconds(startTs);
        var args = new List<string> { "-y" };

        if (losslessCopy)
        {
            args.AddRange(["-ss", startStr, "-i", inputPath]);
            if (clipDuration.HasValue) args.AddRange(["-t", FfmpegToolHelpers.FormatFfmpegSeconds(clipDuration.Value)]);
            args.AddRange(["-c", "copy", "-avoid_negative_ts", "make_zero", request.OutputPath]);
        }
        else
        {
            args.AddRange(["-i", inputPath, "-ss", startStr]);
            if (clipDuration.HasValue) args.AddRange(["-t", FfmpegToolHelpers.FormatFfmpegSeconds(clipDuration.Value)]);
            args.AddRange(["-c:v", "libx264", "-crf", "20", "-pix_fmt", "yuv420p", "-c:a", "aac", "-b:a", "192k", request.OutputPath]);
        }

        var res = await _processRunner.RunAsync(
            new ProcessRunRequest(
                ffmpeg,
                args,
                Timeout: TimeSpan.FromMinutes(20),
                OnStderrLine: clipDuration.HasValue
                    ? FfmpegToolHelpers.CreateProgressCallback(clipDuration.Value, progress, 0.05, 0.98)
                    : null),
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
            $"Trimmed '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}' ({(losslessCopy ? "lossless copy" : "frame-accurate")}).",
            Metadata: new Dictionary<string, string>
            {
                ["startSeconds"] = startStr,
                ["losslessCopy"] = losslessCopy ? "true" : "false"
            });
    }
}
