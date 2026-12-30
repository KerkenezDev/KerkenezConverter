using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class VideoSubtitleTool : IConversionTool
{
    public const string ToolId = "video-subtitles";

    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _ffmpegResolver;

    public VideoSubtitleTool()
        : this(new ExternalProcessRunner(), null)
    {
    }

    public VideoSubtitleTool(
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
        Title: "Burn / Extract Subtitles",
        Description: "Hard-burns .srt/.vtt subtitles safely on Windows (temp relative path) or extracts embedded subtitle streams.",
        CliCommand: "video subtitles",
        CliAliases: ["subtitles"],
        SupportedExtensions: FfmpegToolHelpers.VideoExtensions,
        Options:
        [
            new ToolOptionDefinition("action", "Action", "Burn external subtitles or extract embedded stream.", ToolOptionKind.Enum, "burn", ["burn", "extract"], Choices:
            [
                new("burn", "Burn In", Details: "Hardcode to video"),
                new("extract", "Extract", Details: "Save .srt / .vtt")
            ]),
            new ToolOptionDefinition("subtitle-path", "Subtitle file", "Path to .srt or .vtt file (required for burn).", ToolOptionKind.FilePath, VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "burn"),
            new ToolOptionDefinition("stream-index", "Stream index", "0-based subtitle stream index (extract mode).", ToolOptionKind.Integer, 0, MinValue: 0, MaxValue: 32, VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "extract"),
            new ToolOptionDefinition("format", "Extract format", "Subtitle output format (extract mode).", ToolOptionKind.Enum, "srt", ["srt", "vtt"], Choices:
            [
                new("srt", "SRT", Details: "SubRip"),
                new("vtt", "WebVTT", Details: "Web subtitles")
            ], VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "extract")
        ],
        RequiredDependencies: ["FFmpeg"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Video file path is required.");
        var action = options.GetString("action", "burn")!.ToLowerInvariant();
        if (action == "extract")
        {
            var fmt = options.GetString("format", "srt")!.ToLowerInvariant();
            return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, "." + fmt);
        }

        var ext = Path.GetExtension(input);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".mp4";
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ext, "-subtitled");
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = Path.GetFullPath(request.InputPaths[0]);
        var outputPath = Path.GetFullPath(request.OutputPath);
        var inputBytes = new FileInfo(inputPath).Length;
        var action = request.Options.GetString("action", "burn")!.ToLowerInvariant();
        var subtitlePath = request.Options.GetString("subtitle-path");
        var streamIndex = request.Options.GetInt("stream-index", 0);
        var format = request.Options.GetString("format", "srt")!.ToLowerInvariant();

        if (action == "burn")
        {
            if (string.IsNullOrWhiteSpace(subtitlePath))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "Option 'subtitle-path' is required when action is 'burn'.");
            }
            if (!request.DryRun && !File.Exists(subtitlePath))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Subtitle file not found: '{subtitlePath}'.");
            }
        }

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [outputPath],
                inputBytes,
                0,
                $"Dry run: would {action} subtitles for '{Path.GetFileName(inputPath)}'.");
        }

        var ffmpeg = _ffmpegResolver();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.MissingFfmpegMessage);
        }

        ImageToolHelpers.EnsureParentDirectory(outputPath);

        if (action == "extract")
        {
            var codec = format == "vtt" ? "webvtt" : "srt";
            var extractArgs = new List<string>
            {
                "-y", "-i", inputPath,
                "-map", $"0:s:{streamIndex}",
                "-c:s", codec,
                outputPath
            };

            var res = await _processRunner.RunAsync(
                new ProcessRunRequest(ffmpeg, extractArgs, Timeout: TimeSpan.FromMinutes(10)),
                cancellationToken).ConfigureAwait(false);

            if (res.ExitCode != 0 || !File.Exists(outputPath))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.TrimError(res));
            }

            var outBytes = new FileInfo(outputPath).Length;
            progress?.Report(new ConversionProgress(1d, "Done"));
            return new ConversionResult(
                true,
                [outputPath],
                inputBytes,
                outBytes,
                $"Extracted subtitle stream #{streamIndex} -> '{Path.GetFileName(outputPath)}'.",
                Metadata: new Dictionary<string, string> { ["action"] = "extract", ["format"] = format, ["streamIndex"] = streamIndex.ToString() });
        }

        // CRITICAL Windows fix: copy subtitle file into a temp working directory with a simple relative filename
        // so FFmpeg's libass `subtitles=` filter never chokes on drive colons (C:\) or spaces/quotes.
        var tempDir = Path.Combine(Path.GetTempPath(), $"kconv-subs-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var srcExt = string.Equals(Path.GetExtension(subtitlePath), ".vtt", StringComparison.OrdinalIgnoreCase)
            ? ".vtt"
            : ".srt";
        var relativeSubName = "subs" + srcExt;
        var stagedSubPath = Path.Combine(tempDir, relativeSubName);

        try
        {
            File.Copy(subtitlePath!, stagedSubPath, overwrite: true);

            var burnArgs = new List<string>
            {
                "-y",
                "-i", inputPath,
                "-vf", $"subtitles={relativeSubName}",
                "-c:v", "libx264",
                "-crf", "20",
                "-pix_fmt", "yuv420p",
                "-c:a", "copy",
                outputPath
            };

            progress?.Report(new ConversionProgress(0.1, "Burning subtitles into video..."));
            var res = await _processRunner.RunAsync(
                new ProcessRunRequest(
                    ffmpeg,
                    burnArgs,
                    WorkingDirectory: tempDir,
                    Timeout: TimeSpan.FromMinutes(30)),
                cancellationToken).ConfigureAwait(false);

            if (res.ExitCode != 0 || !File.Exists(outputPath))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.TrimError(res));
            }

            var outBytes = new FileInfo(outputPath).Length;
            progress?.Report(new ConversionProgress(1d, "Done"));
            return new ConversionResult(
                true,
                [outputPath],
                inputBytes,
                outBytes,
                $"Burned subtitles into '{Path.GetFileName(outputPath)}'.",
                Metadata: new Dictionary<string, string> { ["action"] = "burn", ["subtitleFile"] = Path.GetFileName(subtitlePath!) });
        }
        finally
        {
            FfmpegToolHelpers.TryDeleteDirectory(tempDir);
        }
    }
}
