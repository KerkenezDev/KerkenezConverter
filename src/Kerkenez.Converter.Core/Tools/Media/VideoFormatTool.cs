using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class VideoFormatTool : IConversionTool
{
    public const string ToolId = "video-format";

    private readonly IExternalProcessRunner _processRunner;
    private readonly IMediaProbeService _probeService;
    private readonly Func<string?> _ffmpegResolver;

    public VideoFormatTool()
        : this(new ExternalProcessRunner(), null, null)
    {
    }

    public VideoFormatTool(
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
        Title: "Convert / Remux Video",
        Description: "Instant lossless container remux (e.g. MKV -> MP4 via -c copy) or transcode to MP4, MKV, WebM, or MOV.",
        CliCommand: "video format",
        CliAliases: ["convertvideo"],
        SupportedExtensions: FfmpegToolHelpers.VideoExtensions,
        Options:
        [
            new ToolOptionDefinition("format", "Target format", "Output video container.", ToolOptionKind.Enum, "mp4", ["mp4", "mkv", "webm", "mov"], Choices: FfmpegToolHelpers.VideoContainerChoices),
            new ToolOptionDefinition("remux", "Instant remux (-c copy)", "Copy streams without re-encoding (lossless and near-instant when codecs are compatible).", ToolOptionKind.Boolean, false),
            new ToolOptionDefinition("encoder", "Encoder", "Video encoder when transcoding.", ToolOptionKind.Enum, "auto", ["auto", "libx264", "libx265", "libvpx-vp9", "h264_nvenc"], Choices: FfmpegToolHelpers.VideoEncoderChoices, VisibleWhenOptionKey: "remux", VisibleWhenOptionValue: "false"),
            new ToolOptionDefinition("crf", "Quality (CRF/CQ)", "Lower values yield higher quality and larger files.", ToolOptionKind.Integer, 23, MinValue: 0, MaxValue: 51, VisibleWhenOptionKey: "remux", VisibleWhenOptionValue: "false"),
            new ToolOptionDefinition("audio-kbps", "Audio kbps", "Target audio bitrate when transcoding.", ToolOptionKind.Integer, 160, MinValue: 64, MaxValue: 320, VisibleWhenOptionKey: "remux", VisibleWhenOptionValue: "false")
        ],
        RequiredDependencies: ["FFmpeg"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Video file path is required.");
        var format = options.GetString("format", "mp4")!.ToLowerInvariant();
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
        var format = request.Options.GetString("format", "mp4")!.ToLowerInvariant();
        var remux = request.Options.GetBool("remux", false);
        var encoderOpt = request.Options.GetString("encoder", "auto")!.ToLowerInvariant();
        var crf = request.Options.GetInt("crf", 23);
        var audioKbps = request.Options.GetInt("audio-kbps", 160);

        if (request.DryRun)
        {
            var mode = remux ? "lossless remux" : $"transcode ({encoderOpt}, CRF {crf})";
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would convert '{Path.GetFileName(inputPath)}' -> {format.ToUpperInvariant()} ({mode}).");
        }

        var ffmpeg = _ffmpegResolver();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.MissingFfmpegMessage);
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var probe = await _probeService.ProbeAsync(inputPath, cancellationToken).ConfigureAwait(false);
        var duration = probe?.Duration ?? TimeSpan.Zero;
        var args = new List<string> { "-y", "-i", inputPath };

        string selectedEncoder;
        if (remux)
        {
            selectedEncoder = "copy";
            args.AddRange(["-c", "copy"]);
            if (format is "mp4" or "mov") args.AddRange(["-movflags", "+faststart"]);
        }
        else
        {
            selectedEncoder = encoderOpt == "auto"
                ? (format == "webm" ? "libvpx-vp9" : "libx264")
                : encoderOpt;

            args.AddRange(["-c:v", selectedEncoder]);
            switch (selectedEncoder)
            {
                case "libvpx-vp9":
                    args.AddRange(["-crf", crf.ToString(), "-b:v", "0"]);
                    break;
                case "h264_nvenc":
                    args.AddRange(["-rc", "vbr", "-cq", crf.ToString(), "-pix_fmt", "yuv420p"]);
                    break;
                default:
                    args.AddRange(["-crf", crf.ToString(), "-pix_fmt", "yuv420p"]);
                    break;
            }

            if (probe is null || probe.HasAudio)
            {
                if (format == "webm")
                {
                    args.AddRange(["-c:a", "libopus", "-b:a", $"{Math.Min(audioKbps, 256)}k"]);
                }
                else
                {
                    args.AddRange(["-c:a", "aac", "-b:a", $"{audioKbps}k"]);
                }
            }
            else
            {
                args.Add("-an");
            }

            if (format is "mp4" or "mov") args.AddRange(["-movflags", "+faststart"]);
        }

        args.Add(request.OutputPath);

        var res = await _processRunner.RunAsync(
            new ProcessRunRequest(
                ffmpeg,
                args,
                Timeout: TimeSpan.FromMinutes(30),
                OnStderrLine: FfmpegToolHelpers.CreateProgressCallback(duration, progress, 0.05, 0.98)),
            cancellationToken).ConfigureAwait(false);

        if (res.ExitCode != 0 || !File.Exists(request.OutputPath))
        {
            var err = FfmpegToolHelpers.TrimError(res);
            if (remux) err += " Tip: retry with --remux false to transcode incompatible streams.";
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: err);
        }

        var outBytes = new FileInfo(request.OutputPath).Length;
        progress?.Report(new ConversionProgress(1d, "Done"));
        return new ConversionResult(
            true,
            [request.OutputPath],
            inputBytes,
            outBytes,
            remux
                ? $"Remuxed '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}' (lossless stream copy)."
                : $"Converted '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}' ({selectedEncoder}, CRF {crf}).",
            Metadata: new Dictionary<string, string>
            {
                ["format"] = format,
                ["remux"] = remux ? "true" : "false",
                ["encoder"] = selectedEncoder
            });
    }
}
