using System.Globalization;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class VideoCompressTool : IConversionTool
{
    public const string ToolId = "video-compress";

    private readonly IExternalProcessRunner _processRunner;
    private readonly IMediaProbeService _probeService;
    private readonly Func<string?> _ffmpegResolver;

    public VideoCompressTool()
        : this(new ExternalProcessRunner(), null, null)
    {
    }

    public VideoCompressTool(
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
        Title: "Compress Video to Target MB",
        Description: "Compresses video to an exact target size (Discord 10 MB, WhatsApp 16 MB, Email 25 MB, or custom) using 2-pass libx264/libx265 or single-invocation h264_nvenc multipass.",
        CliCommand: "video compress",
        CliAliases: ["compressmyvideo"],
        SupportedExtensions: FfmpegToolHelpers.VideoExtensions,
        Options:
        [
            new ToolOptionDefinition("preset", "Target preset", "Quick upload size target.", ToolOptionKind.Enum, "discord-10mb", ["custom", "discord-10mb", "whatsapp-16mb", "email-25mb"], Choices: FfmpegToolHelpers.CompressionPresetChoices),
            new ToolOptionDefinition("target-mb", "Target MB", "Target size in MB when preset is custom.", ToolOptionKind.Double, 10.0, MinValue: 0.25, MaxValue: 4096.0, VisibleWhenOptionKey: "preset", VisibleWhenOptionValue: "custom"),
            new ToolOptionDefinition("encoder", "Encoder", "Video encoder (libx264/libx265 use 2-pass; h264_nvenc uses single-invocation multipass).", ToolOptionKind.Enum, "libx264", ["libx264", "h264_nvenc", "libx265"], Choices: FfmpegToolHelpers.VideoCompressEncoderChoices),
            new ToolOptionDefinition("audio-kbps", "Audio kbps", "Preferred AAC audio bitrate.", ToolOptionKind.Integer, 128, MinValue: 32, MaxValue: 320),
            new ToolOptionDefinition("auto-downscale", "Auto-downscale", "Automatically downscale resolution when video bitrate drops too low.", ToolOptionKind.Boolean, true),
            new ToolOptionDefinition("max-height", "Max height", "Optional maximum output height in pixels (0 = no cap).", ToolOptionKind.Integer, 0, MinValue: 0, MaxValue: 4320),
            new ToolOptionDefinition("mono-fallback", "Mono fallback", "Switch tight audio budgets to mono for cleaner speech.", ToolOptionKind.Boolean, true)
        ],
        RequiredDependencies: ["FFmpeg", "FFprobe"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Video file path is required.");
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ".mp4", "-compressed");
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;

        var preset = request.Options.GetString("preset", "discord-10mb")!;
        var customMb = request.Options.GetDouble("target-mb", 10.0);
        var targetMb = FfmpegBitrateCalculator.ResolvePresetMegabytes(preset, customMb);
        var encoder = request.Options.GetString("encoder", "libx264")!.ToLowerInvariant();
        var preferredAudioKbps = request.Options.GetInt("audio-kbps", 128);
        var autoDownscale = request.Options.GetBool("auto-downscale", true);
        var maxHeight = request.Options.GetInt("max-height", 0);
        var monoFallback = request.Options.GetBool("mono-fallback", true);

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would compress '{Path.GetFileName(inputPath)}' to ~{targetMb:0.##} MB using {encoder}.");
        }

        var ffmpeg = _ffmpegResolver();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.MissingFfmpegMessage);
        }

        var probe = await _probeService.ProbeAsync(inputPath, cancellationToken).ConfigureAwait(false);
        if (probe is null || probe.Duration <= TimeSpan.Zero)
        {
            return new ConversionResult(
                false,
                [],
                inputBytes,
                0,
                ErrorMessage: "Could not determine video duration via FFprobe. " + FfmpegToolHelpers.MissingFfprobeMessage);
        }

        TargetSizePlan plan;
        try
        {
            plan = FfmpegBitrateCalculator.CalculateVideoPlan(
                probe.Duration,
                targetMb,
                probe.Height,
                preferredAudioKbps,
                autoDownscale,
                maxHeight,
                monoFallback);
        }
        catch (InvalidOperationException ex)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: ex.Message);
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var needsScale = plan.TargetHeight.HasValue && (!probe.Height.HasValue || plan.TargetHeight.Value < probe.Height.Value);
        var scaleFilter = needsScale ? $"scale=-2:{plan.TargetHeight!.Value}" : null;

        var metadata = new Dictionary<string, string>
        {
            ["targetMb"] = targetMb.ToString("0.##", CultureInfo.InvariantCulture),
            ["videoKbps"] = plan.VideoBitrateKbps.ToString(CultureInfo.InvariantCulture),
            ["audioKbps"] = plan.AudioBitrateKbps.ToString(CultureInfo.InvariantCulture),
            ["encoder"] = encoder,
            ["mono"] = plan.UseMonoAudio ? "true" : "false"
        };
        if (plan.TargetHeight.HasValue)
        {
            metadata["targetHeight"] = plan.TargetHeight.Value.ToString(CultureInfo.InvariantCulture);
        }
        if (plan.Warnings.Count > 0)
        {
            metadata["warnings"] = string.Join(" ", plan.Warnings);
        }

        if (encoder == "h264_nvenc")
        {
            var maxRate = (int)Math.Ceiling(plan.VideoBitrateKbps * 1.25);
            var bufSize = plan.VideoBitrateKbps * 2;
            var args = new List<string> { "-y", "-i", inputPath };
            if (scaleFilter is not null) args.AddRange(["-vf", scaleFilter]);
            args.AddRange([
                "-c:v", "h264_nvenc",
                "-multipass", "fullres",
                "-rc", "vbr",
                "-b:v", $"{plan.VideoBitrateKbps}k",
                "-maxrate", $"{maxRate}k",
                "-bufsize", $"{bufSize}k",
                "-pix_fmt", "yuv420p"
            ]);
            if (probe.HasAudio)
            {
                args.AddRange(["-c:a", "aac", "-b:a", $"{plan.AudioBitrateKbps}k"]);
                if (plan.UseMonoAudio) args.AddRange(["-ac", "1"]);
            }
            else
            {
                args.Add("-an");
            }
            args.AddRange(["-movflags", "+faststart", request.OutputPath]);

            progress?.Report(new ConversionProgress(0.05, "Encoding with h264_nvenc multipass..."));
            var res = await _processRunner.RunAsync(
                new ProcessRunRequest(
                    ffmpeg,
                    args,
                    Timeout: TimeSpan.FromMinutes(30),
                    OnStderrLine: FfmpegToolHelpers.CreateProgressCallback(probe.Duration, progress, 0.05, 0.98)),
                cancellationToken).ConfigureAwait(false);

            return BuildFinalResult(res, inputPath, request.OutputPath, inputBytes, targetMb, encoder, plan, metadata, progress);
        }

        // Two-pass encoding for libx264 / libx265 with isolated temp passlog directory.
        var tempPassDir = Path.Combine(Path.GetTempPath(), $"kconv-pass-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempPassDir);
        var passLogPrefix = Path.Combine(tempPassDir, "ffmpeg2pass");
        var x265StatsPath = Path.Combine(tempPassDir, "x265_2pass.log");

        try
        {
            var pass1Args = new List<string> { "-y", "-i", inputPath };
            if (scaleFilter is not null) pass1Args.AddRange(["-vf", scaleFilter]);
            pass1Args.AddRange(["-c:v", encoder, "-b:v", $"{plan.VideoBitrateKbps}k", "-pix_fmt", "yuv420p"]);
            if (encoder == "libx265")
            {
                var safeStats = x265StatsPath.Replace('\\', '/').Replace(":", "\\:");
                pass1Args.AddRange(["-x265-params", $"pass=1:stats='{safeStats}':no-info=1"]);
            }
            else
            {
                pass1Args.AddRange(["-pass:v", "1", "-passlogfile:v", passLogPrefix]);
            }
            pass1Args.AddRange(["-an", "-f", "null", FfmpegToolHelpers.GetNullDevice()]);

            progress?.Report(new ConversionProgress(0.02, $"Pass 1/2 ({encoder})..."));
            var pass1Res = await _processRunner.RunAsync(
                new ProcessRunRequest(
                    ffmpeg,
                    pass1Args,
                    Timeout: TimeSpan.FromMinutes(30),
                    OnStderrLine: FfmpegToolHelpers.CreateProgressCallback(probe.Duration, progress, 0.02, 0.48, "Pass 1/2...")),
                cancellationToken).ConfigureAwait(false);

            if (pass1Res.ExitCode != 0)
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Pass 1 failed: {FfmpegToolHelpers.TrimError(pass1Res)}", Metadata: metadata);
            }

            var pass2Args = new List<string> { "-y", "-i", inputPath };
            if (scaleFilter is not null) pass2Args.AddRange(["-vf", scaleFilter]);
            pass2Args.AddRange(["-c:v", encoder, "-b:v", $"{plan.VideoBitrateKbps}k", "-pix_fmt", "yuv420p"]);
            if (encoder == "libx265")
            {
                var safeStats = x265StatsPath.Replace('\\', '/').Replace(":", "\\:");
                pass2Args.AddRange(["-x265-params", $"pass=2:stats='{safeStats}'"]);
            }
            else
            {
                pass2Args.AddRange(["-pass:v", "2", "-passlogfile:v", passLogPrefix]);
            }
            if (probe.HasAudio)
            {
                pass2Args.AddRange(["-c:a", "aac", "-b:a", $"{plan.AudioBitrateKbps}k"]);
                if (plan.UseMonoAudio) pass2Args.AddRange(["-ac", "1"]);
            }
            else
            {
                pass2Args.Add("-an");
            }
            pass2Args.AddRange(["-movflags", "+faststart", request.OutputPath]);

            progress?.Report(new ConversionProgress(0.50, $"Pass 2/2 ({encoder})..."));
            var pass2Res = await _processRunner.RunAsync(
                new ProcessRunRequest(
                    ffmpeg,
                    pass2Args,
                    Timeout: TimeSpan.FromMinutes(30),
                    OnStderrLine: FfmpegToolHelpers.CreateProgressCallback(probe.Duration, progress, 0.50, 0.98, "Pass 2/2...")),
                cancellationToken).ConfigureAwait(false);

            return BuildFinalResult(pass2Res, inputPath, request.OutputPath, inputBytes, targetMb, encoder, plan, metadata, progress);
        }
        finally
        {
            FfmpegToolHelpers.TryDeleteDirectory(tempPassDir);
        }
    }

    private static ConversionResult BuildFinalResult(
        ProcessRunResult result,
        string inputPath,
        string outputPath,
        long inputBytes,
        double targetMb,
        string encoder,
        TargetSizePlan plan,
        Dictionary<string, string> metadata,
        IProgress<ConversionProgress>? progress)
    {
        if (result.ExitCode != 0 || !File.Exists(outputPath))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.TrimError(result), Metadata: metadata);
        }

        var outBytes = new FileInfo(outputPath).Length;
        var outMb = outBytes / 1_000_000d;
        var warningSuffix = plan.Warnings.Count > 0 ? $" Warnings: {string.Join(" ", plan.Warnings)}" : string.Empty;
        progress?.Report(new ConversionProgress(1d, "Done"));

        return new ConversionResult(
            true,
            [outputPath],
            inputBytes,
            outBytes,
            $"Compressed '{Path.GetFileName(inputPath)}' -> {outMb:0.##} MB (target {targetMb:0.##} MB, {plan.VideoBitrateKbps}k video / {plan.AudioBitrateKbps}k audio, {encoder}).{warningSuffix}",
            Metadata: metadata);
    }
}
