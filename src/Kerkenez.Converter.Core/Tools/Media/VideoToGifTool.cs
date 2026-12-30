using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class VideoToGifTool : IConversionTool
{
    public const string ToolId = "video-gif";

    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _ffmpegResolver;

    public VideoToGifTool()
        : this(new ExternalProcessRunner(), null)
    {
    }

    public VideoToGifTool(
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
        Title: "Video to GIF / Animated WebP",
        Description: "Converts video clips into crisp 2-pass palettegen GIFs or compact animated WebP files with FPS and width controls.",
        CliCommand: "video gif",
        CliAliases: ["videotogif"],
        SupportedExtensions: FfmpegToolHelpers.VideoExtensions,
        Options:
        [
            new ToolOptionDefinition("format", "Output format", "Animated output format.", ToolOptionKind.Enum, "gif", ["gif", "webp"], Choices:
            [
                new("gif", "GIF", Details: "2-pass palette"),
                new("webp", "Animated WebP", Details: "Smaller · True color")
            ]),
            new ToolOptionDefinition("fps", "FPS", "Frames per second.", ToolOptionKind.Integer, 12, MinValue: 1, MaxValue: 30),
            new ToolOptionDefinition("width", "Width", "Output width in pixels (aspect ratio preserved).", ToolOptionKind.Integer, 480, MinValue: 120, MaxValue: 1920),
            new ToolOptionDefinition("start", "Start time", "Optional start timestamp.", ToolOptionKind.String),
            new ToolOptionDefinition("duration", "Duration", "Optional clip duration.", ToolOptionKind.String),
            new ToolOptionDefinition("quality", "Quality (WebP)", "Lossy WebP quality (1-100).", ToolOptionKind.Integer, 75, MinValue: 1, MaxValue: 100),
            new ToolOptionDefinition("loop", "Loop count", "0 = loop forever.", ToolOptionKind.Integer, 0, MinValue: 0, MaxValue: 100)
        ],
        RequiredDependencies: ["FFmpeg"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Video file path is required.");
        var format = options.GetString("format", "gif")!.ToLowerInvariant();
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, "." + format);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var format = request.Options.GetString("format", "gif")!.ToLowerInvariant();
        var fps = request.Options.GetInt("fps", 12);
        var width = request.Options.GetInt("width", 480);
        var startRaw = request.Options.GetString("start");
        var durRaw = request.Options.GetString("duration");
        var quality = request.Options.GetInt("quality", 75);
        var loop = request.Options.GetInt("loop", 0);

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
        if (!string.IsNullOrWhiteSpace(durRaw))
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
                $"Dry run: would render '{Path.GetFileName(inputPath)}' -> {format.ToUpperInvariant()} ({fps} fps, {width}px wide).");
        }

        var ffmpeg = _ffmpegResolver();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.MissingFfmpegMessage);
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var scaleChain = $"fps={fps},scale={width}:-1:flags=lanczos";

        if (format == "webp")
        {
            var webpArgs = new List<string> { "-y" };
            AppendSeekArgs(webpArgs, startTs, durTs);
            webpArgs.AddRange([
                "-i", inputPath,
                "-vf", scaleChain,
                "-c:v", "libwebp",
                "-lossless", "0",
                "-q:v", quality.ToString(),
                "-loop", loop.ToString(),
                "-an",
                request.OutputPath
            ]);

            progress?.Report(new ConversionProgress(0.1, "Encoding animated WebP..."));
            var res = await _processRunner.RunAsync(
                new ProcessRunRequest(ffmpeg, webpArgs, Timeout: TimeSpan.FromMinutes(10)),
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
                $"Created animated WebP '{Path.GetFileName(request.OutputPath)}' ({fps} fps, {width}px wide).",
                Metadata: new Dictionary<string, string> { ["format"] = "webp", ["fps"] = fps.ToString(), ["width"] = width.ToString() });
        }

        // 2-pass palettegen/paletteuse GIF generation for crisp colors and low banding.
        var tempDir = Path.Combine(Path.GetTempPath(), $"kconv-gif-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var palettePath = Path.Combine(tempDir, "palette.png");

        try
        {
            var pass1Args = new List<string> { "-y" };
            AppendSeekArgs(pass1Args, startTs, durTs);
            pass1Args.AddRange(["-i", inputPath, "-vf", $"{scaleChain},palettegen=stats_mode=diff", palettePath]);

            progress?.Report(new ConversionProgress(0.1, "Generating optimal GIF palette (pass 1/2)..."));
            var p1 = await _processRunner.RunAsync(
                new ProcessRunRequest(ffmpeg, pass1Args, Timeout: TimeSpan.FromMinutes(10)),
                cancellationToken).ConfigureAwait(false);

            if (p1.ExitCode != 0)
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"GIF palette pass failed: {FfmpegToolHelpers.TrimError(p1)}");
            }

            var pass2Args = new List<string> { "-y" };
            AppendSeekArgs(pass2Args, startTs, durTs);
            pass2Args.AddRange([
                "-i", inputPath,
                "-i", palettePath,
                "-lavfi", $"{scaleChain}[x];[x][1:v]paletteuse=dither=bayer:bayer_scale=5",
                "-loop", loop.ToString(),
                request.OutputPath
            ]);

            progress?.Report(new ConversionProgress(0.55, "Rendering GIF (pass 2/2)..."));
            var p2 = await _processRunner.RunAsync(
                new ProcessRunRequest(ffmpeg, pass2Args, Timeout: TimeSpan.FromMinutes(10)),
                cancellationToken).ConfigureAwait(false);

            if (p2.ExitCode != 0 || !File.Exists(request.OutputPath))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.TrimError(p2));
            }

            var outBytes = new FileInfo(request.OutputPath).Length;
            progress?.Report(new ConversionProgress(1d, "Done"));
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                outBytes,
                $"Created 2-pass GIF '{Path.GetFileName(request.OutputPath)}' ({fps} fps, {width}px wide).",
                Metadata: new Dictionary<string, string> { ["format"] = "gif", ["fps"] = fps.ToString(), ["width"] = width.ToString() });
        }
        finally
        {
            FfmpegToolHelpers.TryDeleteDirectory(tempDir);
        }
    }

    private static void AppendSeekArgs(List<string> args, TimeSpan? startTs, TimeSpan? durTs)
    {
        if (startTs.HasValue) args.AddRange(["-ss", FfmpegToolHelpers.FormatFfmpegSeconds(startTs.Value)]);
        if (durTs.HasValue) args.AddRange(["-t", FfmpegToolHelpers.FormatFfmpegSeconds(durTs.Value)]);
    }
}
