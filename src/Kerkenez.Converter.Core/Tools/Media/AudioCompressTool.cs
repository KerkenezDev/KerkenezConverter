using System.Globalization;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class AudioCompressTool : IConversionTool
{
    public const string ToolId = "audio-compress";

    private readonly IExternalProcessRunner _processRunner;
    private readonly IMediaProbeService _probeService;
    private readonly Func<string?> _ffmpegResolver;

    public AudioCompressTool()
        : this(new ExternalProcessRunner(), null, null)
    {
    }

    public AudioCompressTool(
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
        Title: "Compress Audio to Target MB",
        Description: "Compresses audio to a target file size (Discord 10 MB, WhatsApp 16 MB, Email 25 MB, or custom) with smart mono fallback.",
        CliCommand: "audio compress",
        CliAliases: ["compressmyaudio"],
        SupportedExtensions: FfmpegToolHelpers.AudioExtensions,
        Options:
        [
            new ToolOptionDefinition("preset", "Target preset", "Quick upload size target.", ToolOptionKind.Enum, "discord-10mb", ["custom", "discord-10mb", "whatsapp-16mb", "email-25mb"], Choices: FfmpegToolHelpers.CompressionPresetChoices),
            new ToolOptionDefinition("target-mb", "Target MB", "Target size in MB when preset is custom.", ToolOptionKind.Double, 10.0, MinValue: 0.1, MaxValue: 1024.0, VisibleWhenOptionKey: "preset", VisibleWhenOptionValue: "custom"),
            new ToolOptionDefinition("format", "Output format", "Target lossy audio format.", ToolOptionKind.Enum, "mp3", ["mp3", "opus", "m4a", "ogg"], Choices: FfmpegToolHelpers.LossyAudioFormatChoices),
            new ToolOptionDefinition("mono-fallback", "Mono fallback", "Switch low bitrate budgets to mono for cleaner speech.", ToolOptionKind.Boolean, true)
        ],
        RequiredDependencies: ["FFmpeg", "FFprobe"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Audio file path is required.");
        var format = options.GetString("format", "mp3")!;
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, FfmpegToolHelpers.GetAudioExtension(format), "-compressed");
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
        var format = request.Options.GetString("format", "mp3")!.ToLowerInvariant();
        var monoFallback = request.Options.GetBool("mono-fallback", true);

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would compress '{Path.GetFileName(inputPath)}' to ~{targetMb:0.##} MB ({format.ToUpperInvariant()}).");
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
                ErrorMessage: "Could not determine audio duration via FFprobe. " + FfmpegToolHelpers.MissingFfprobeMessage);
        }

        TargetSizePlan plan;
        try
        {
            plan = FfmpegBitrateCalculator.CalculateAudioPlan(probe.Duration, targetMb, format, monoFallback);
        }
        catch (InvalidOperationException ex)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: ex.Message);
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var args = new List<string> { "-y", "-i", inputPath, "-vn" };
        FfmpegToolHelpers.AppendAudioCodecArgs(args, format, plan.AudioBitrateKbps);
        if (plan.UseMonoAudio) args.AddRange(["-ac", "1"]);
        args.Add(request.OutputPath);

        var metadata = new Dictionary<string, string>
        {
            ["targetMb"] = targetMb.ToString("0.##", CultureInfo.InvariantCulture),
            ["audioKbps"] = plan.AudioBitrateKbps.ToString(CultureInfo.InvariantCulture),
            ["format"] = format,
            ["mono"] = plan.UseMonoAudio ? "true" : "false"
        };
        if (plan.Warnings.Count > 0) metadata["warnings"] = string.Join(" ", plan.Warnings);

        var res = await _processRunner.RunAsync(
            new ProcessRunRequest(
                ffmpeg,
                args,
                Timeout: TimeSpan.FromMinutes(15),
                OnStderrLine: FfmpegToolHelpers.CreateProgressCallback(probe.Duration, progress, 0.05, 0.98)),
            cancellationToken).ConfigureAwait(false);

        if (res.ExitCode != 0 || !File.Exists(request.OutputPath))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.TrimError(res), Metadata: metadata);
        }

        var outBytes = new FileInfo(request.OutputPath).Length;
        progress?.Report(new ConversionProgress(1d, "Done"));
        return new ConversionResult(
            true,
            [request.OutputPath],
            inputBytes,
            outBytes,
            $"Compressed audio -> {outBytes / 1_000_000d:0.##} MB ({plan.AudioBitrateKbps} kbps {format.ToUpperInvariant()}).",
            Metadata: metadata);
    }
}
