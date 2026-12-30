using System.Text;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed class AudioMergeTool : IConversionTool
{
    public const string ToolId = "audio-merge";

    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _ffmpegResolver;

    public AudioMergeTool()
        : this(new ExternalProcessRunner(), null)
    {
    }

    public AudioMergeTool(
        IExternalProcessRunner processRunner,
        Func<string?>? ffmpegResolver = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _ffmpegResolver = ffmpegResolver ?? FfmpegToolHelpers.ResolveFfmpeg;
    }

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.VideoAndAudio,
        Cardinality: ToolCardinality.ManyToOne,
        Title: "Merge Audio Tracks",
        Description: "Concatenates multiple audio files sequentially (supports mixed codecs/sample rates or lossless concat demuxer copy).",
        CliCommand: "audio merge",
        CliAliases: ["mergeaudio"],
        SupportedExtensions: FfmpegToolHelpers.AudioExtensions,
        Options:
        [
            new ToolOptionDefinition("format", "Output format", "Target output format when re-encoding.", ToolOptionKind.Enum, "mp3", ["mp3", "wav", "flac", "m4a", "opus", "ogg"], Choices: FfmpegToolHelpers.AudioFormatChoices),
            new ToolOptionDefinition("bitrate-kbps", "Bitrate kbps", "Target bitrate for lossy output formats.", ToolOptionKind.Integer, 192, MinValue: 32, MaxValue: 320),
            new ToolOptionDefinition("normalize", "Loudness normalize", "Apply EBU R128 loudnorm after concatenating.", ToolOptionKind.Boolean, false),
            new ToolOptionDefinition("lossless-concat", "Lossless concat copy", "Use FFmpeg concat demuxer with -c copy (inputs must share codec/sample rate).", ToolOptionKind.Boolean, false)
        ],
        RequiredDependencies: ["FFmpeg"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var first = inputPaths.FirstOrDefault() ?? throw new ArgumentException("At least one audio file is required.");
        var format = options.GetString("format", "mp3")!;
        var ext = FfmpegToolHelpers.GetAudioExtension(format);
        var defaultFileName = "merged" + ext;

        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            var dir = Path.GetDirectoryName(first) ?? Environment.CurrentDirectory;
            return Path.Combine(dir, defaultFileName);
        }

        var trimmed = outputDirectoryOrFile.Trim();
        var isDir = Directory.Exists(trimmed)
            || trimmed.EndsWith(Path.DirectorySeparatorChar)
            || trimmed.EndsWith(Path.AltDirectorySeparatorChar)
            || !Path.HasExtension(trimmed);

        return isDir ? Path.Combine(Path.GetFullPath(trimmed), defaultFileName) : Path.GetFullPath(trimmed);
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputBytes = request.InputPaths.Sum(p => File.Exists(p) ? new FileInfo(p).Length : 0L);

        if (request.InputPaths.Count < 2)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "At least 2 audio files are required to merge.");
        }

        var format = request.Options.GetString("format", "mp3")!.ToLowerInvariant();
        var bitrateKbps = request.Options.GetInt("bitrate-kbps", 192);
        var normalize = request.Options.GetBool("normalize", false);
        var losslessConcat = request.Options.GetBool("lossless-concat", false);

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would merge {request.InputPaths.Count} audio file(s) -> '{Path.GetFileName(request.OutputPath)}'.");
        }

        var ffmpeg = _ffmpegResolver();
        if (string.IsNullOrWhiteSpace(ffmpeg))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.MissingFfmpegMessage);
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        if (losslessConcat)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"kconv-concat-{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            var listFile = Path.Combine(tempDir, "list.txt");

            try
            {
                var sb = new StringBuilder();
                foreach (var path in request.InputPaths)
                {
                    var escaped = Path.GetFullPath(path).Replace("\\", "/").Replace("'", "'\\''");
                    sb.Append("file '").Append(escaped).AppendLine("'");
                }
                await File.WriteAllTextAsync(listFile, sb.ToString(), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);

                var concatArgs = new List<string>
                {
                    "-y", "-f", "concat", "-safe", "0", "-i", listFile, "-c", "copy", request.OutputPath
                };

                var res = await _processRunner.RunAsync(
                    new ProcessRunRequest(ffmpeg, concatArgs, Timeout: TimeSpan.FromMinutes(20)),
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
                    $"Losslessly merged {request.InputPaths.Count} audio file(s) -> '{Path.GetFileName(request.OutputPath)}'.",
                    Metadata: new Dictionary<string, string> { ["inputCount"] = request.InputPaths.Count.ToString(), ["losslessConcat"] = "true" });
            }
            finally
            {
                FfmpegToolHelpers.TryDeleteDirectory(tempDir);
            }
        }

        // Filter-complex concat handles mixed sample rates, channel counts, and codecs cleanly.
        var args = new List<string> { "-y" };
        var filterInputs = new StringBuilder();
        for (var i = 0; i < request.InputPaths.Count; i++)
        {
            args.AddRange(["-i", request.InputPaths[i]]);
            filterInputs.Append('[').Append(i).Append(":a]");
        }

        var filter = $"{filterInputs}concat=n={request.InputPaths.Count}:v=0:a=1[outa]";
        var mapLabel = "[outa]";
        if (normalize)
        {
            filter += ";[outa]loudnorm=I=-16:TP=-1.5:LRA=11[norma]";
            mapLabel = "[norma]";
        }

        args.AddRange(["-filter_complex", filter, "-map", mapLabel]);
        FfmpegToolHelpers.AppendAudioCodecArgs(args, format, bitrateKbps);
        args.Add(request.OutputPath);

        var runRes = await _processRunner.RunAsync(
            new ProcessRunRequest(ffmpeg, args, Timeout: TimeSpan.FromMinutes(20)),
            cancellationToken).ConfigureAwait(false);

        if (runRes.ExitCode != 0 || !File.Exists(request.OutputPath))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: FfmpegToolHelpers.TrimError(runRes));
        }

        var finalBytes = new FileInfo(request.OutputPath).Length;
        progress?.Report(new ConversionProgress(1d, "Done"));
        return new ConversionResult(
            true,
            [request.OutputPath],
            inputBytes,
            finalBytes,
            $"Merged {request.InputPaths.Count} audio file(s) -> '{Path.GetFileName(request.OutputPath)}'.",
            Metadata: new Dictionary<string, string> { ["inputCount"] = request.InputPaths.Count.ToString(), ["losslessConcat"] = "false", ["normalize"] = normalize ? "true" : "false" });
    }
}
