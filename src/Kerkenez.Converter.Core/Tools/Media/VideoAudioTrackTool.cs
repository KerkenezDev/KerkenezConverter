using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class VideoAudioTrackTool : IConversionTool
{
    public const string ToolId = "video-audio";

    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _ffmpegResolver;

    public VideoAudioTrackTool()
        : this(new ExternalProcessRunner(), null)
    {
    }

    public VideoAudioTrackTool(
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
        Title: "Extract / Mute / Replace Audio",
        Description: "Extracts audio (MP3, WAV, FLAC, M4A, Opus), strips audio losslessly, or replaces a video's audio track.",
        CliCommand: "video audio",
        CliAliases: ["mp3myvideo"],
        SupportedExtensions: FfmpegToolHelpers.VideoExtensions,
        Options:
        [
            new ToolOptionDefinition("action", "Action", "Operation on the video's audio track.", ToolOptionKind.Enum, "extract", ["extract", "mute", "replace"], Choices:
            [
                new("extract", "Extract Audio", Details: "Save track"),
                new("mute", "Mute Video", Details: "Lossless strip"),
                new("replace", "Replace Audio", Details: "Mux new file")
            ]),
            new ToolOptionDefinition("format", "Audio format", "Output audio format for extract mode.", ToolOptionKind.Enum, "mp3", ["mp3", "wav", "flac", "m4a", "opus"], Choices: FfmpegToolHelpers.VideoExtractAudioFormatChoices, VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "extract"),
            new ToolOptionDefinition("bitrate-kbps", "Bitrate kbps", "Target audio bitrate for lossy extract/replace.", ToolOptionKind.Integer, 192, MinValue: 32, MaxValue: 320, VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "extract|replace"),
            new ToolOptionDefinition("replace-audio-path", "Replacement audio file", "Audio file to mux in when action is replace.", ToolOptionKind.FilePath, VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "replace"),
            new ToolOptionDefinition("shortest", "Trim to shortest", "Stop output when the shorter stream ends (replace mode).", ToolOptionKind.Boolean, true, VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "replace")
        ],
        RequiredDependencies: ["FFmpeg"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Video file path is required.");
        var action = options.GetString("action", "extract")!.ToLowerInvariant();
        if (action == "extract")
        {
            var fmt = options.GetString("format", "mp3")!;
            return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, FfmpegToolHelpers.GetAudioExtension(fmt));
        }

        var ext = Path.GetExtension(input);
        if (string.IsNullOrWhiteSpace(ext)) ext = ".mp4";
        var suffix = action == "mute" ? "-muted" : "-audio";
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ext, suffix);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var action = request.Options.GetString("action", "extract")!.ToLowerInvariant();
        var format = request.Options.GetString("format", "mp3")!.ToLowerInvariant();
        var bitrateKbps = request.Options.GetInt("bitrate-kbps", 192);
        var replacePath = request.Options.GetString("replace-audio-path");
        var shortest = request.Options.GetBool("shortest", true);

        if (action == "replace")
        {
            if (string.IsNullOrWhiteSpace(replacePath))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "Option 'replace-audio-path' is required when action is 'replace'.");
            }
            if (!request.DryRun && !File.Exists(replacePath))
            {
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Replacement audio file not found: '{replacePath}'.");
            }
        }

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would run '{action}' on '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}'.");
        }

        var ffmpeg = _ffmpegResolver();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.MissingFfmpegMessage);
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        var args = new List<string> { "-y", "-i", inputPath };
        switch (action)
        {
            case "extract":
                args.Add("-vn");
                FfmpegToolHelpers.AppendAudioCodecArgs(args, format, bitrateKbps);
                args.Add(request.OutputPath);
                break;

            case "mute":
                args.AddRange(["-c:v", "copy", "-an", request.OutputPath]);
                break;

            case "replace":
                args.AddRange([
                    "-i", replacePath!,
                    "-map", "0:v:0",
                    "-map", "1:a:0",
                    "-c:v", "copy",
                    "-c:a", "aac",
                    "-b:a", $"{bitrateKbps}k"
                ]);
                if (shortest) args.Add("-shortest");
                args.Add(request.OutputPath);
                break;

            default:
                return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: $"Unsupported action '{action}'.");
        }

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
            action switch
            {
                "extract" => $"Extracted audio ({format.ToUpperInvariant()}) -> '{Path.GetFileName(request.OutputPath)}'.",
                "mute" => $"Muted video (lossless copy) -> '{Path.GetFileName(request.OutputPath)}'.",
                _ => $"Replaced audio track -> '{Path.GetFileName(request.OutputPath)}'."
            },
            Metadata: new Dictionary<string, string> { ["action"] = action, ["format"] = format });
    }
}
