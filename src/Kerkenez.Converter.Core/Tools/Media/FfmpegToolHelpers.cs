using System.Globalization;
using System.Text.RegularExpressions;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Execution;

namespace Kerkenez.Converter.Core.Tools.Media;

internal static partial class FfmpegToolHelpers
{
    public const string MissingFfmpegMessage =
        "FFmpeg was not found on this machine. Install via WinGet: winget install Gyan.FFmpeg";

    public const string MissingFfprobeMessage =
        "FFprobe was not found on this machine. It installs together with FFmpeg: winget install Gyan.FFmpeg";

    public static readonly string[] VideoExtensions =
    [
        ".mp4", ".mkv", ".mov", ".webm", ".avi", ".m4v", ".wmv", ".flv", ".ts"
    ];

    public static readonly string[] AudioExtensions =
    [
        ".mp3", ".wav", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wma"
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> CompressionPresetChoices =
    [
        new("discord-10mb", "Discord", Details: "10 MB"),
        new("whatsapp-16mb", "WhatsApp", Details: "16 MB"),
        new("email-25mb", "Email", Details: "25 MB"),
        new("custom", "Custom Size", Details: "Use Target MB")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> VideoCompressEncoderChoices =
    [
        new("libx264", "H.264 (CPU)", Details: "Universal · 2-pass"),
        new("h264_nvenc", "H.264 (NVIDIA)", Details: "NVENC GPU · Fast"),
        new("libx265", "H.265 / HEVC", Details: "Smaller · 2-pass")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> VideoContainerChoices =
    [
        new("mp4", "MP4", Details: "Best compatibility"),
        new("mkv", "MKV", Details: "Multi-track"),
        new("webm", "WebM", Details: "Web / VP9"),
        new("mov", "MOV", Details: "QuickTime")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> VideoEncoderChoices =
    [
        new("auto", "Auto", Details: "Match container"),
        new("libx264", "H.264 (CPU)", Details: "Universal"),
        new("libx265", "H.265 / HEVC", Details: "Smaller"),
        new("libvpx-vp9", "VP9", Details: "WebM"),
        new("h264_nvenc", "H.264 (NVIDIA)", Details: "NVENC GPU")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> LossyAudioFormatChoices =
    [
        new("mp3", "MP3", Details: "Universal"),
        new("opus", "Opus", Details: "Best small size"),
        new("m4a", "M4A (AAC)", Details: "Apple / Web"),
        new("ogg", "OGG Vorbis", Details: "Open lossy")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> AudioFormatChoices =
    [
        new("mp3", "MP3", Group: "Lossy", Details: "Universal"),
        new("m4a", "M4A (AAC)", Group: "Lossy", Details: "Apple / Web"),
        new("opus", "Opus", Group: "Lossy", Details: "Best small size"),
        new("ogg", "OGG Vorbis", Group: "Lossy", Details: "Open lossy"),
        new("wav", "WAV (PCM)", Group: "Lossless", Details: "Uncompressed"),
        new("flac", "FLAC", Group: "Lossless", Details: "Lossless compressed")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> AudioFormatWithKeepChoices =
    [
        new("keep", "Keep Original", Group: "Original", Details: "No re-encode"),
        new("mp3", "MP3", Group: "Lossy", Details: "Universal"),
        new("m4a", "M4A (AAC)", Group: "Lossy", Details: "Apple / Web"),
        new("opus", "Opus", Group: "Lossy", Details: "Best small size"),
        new("ogg", "OGG Vorbis", Group: "Lossy", Details: "Open lossy"),
        new("wav", "WAV (PCM)", Group: "Lossless", Details: "Uncompressed"),
        new("flac", "FLAC", Group: "Lossless", Details: "Lossless compressed")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> VideoExtractAudioFormatChoices =
    [
        new("mp3", "MP3", Group: "Lossy", Details: "Universal"),
        new("m4a", "M4A (AAC)", Group: "Lossy", Details: "Apple / Web"),
        new("opus", "Opus", Group: "Lossy", Details: "Best small size"),
        new("wav", "WAV (PCM)", Group: "Lossless", Details: "Uncompressed"),
        new("flac", "FLAC", Group: "Lossless", Details: "Lossless compressed")
    ];

    public static readonly IReadOnlyList<ToolOptionChoice> AudioChannelChoices =
    [
        new("keep", "Keep Original", Details: "Unchanged"),
        new("mono", "Mono", Details: "1 ch · Speech"),
        new("stereo", "Stereo", Details: "2 ch")
    ];

    [GeneratedRegex(@"time=(\d+):(\d{2}):(\d{2}(?:\.\d+)?)")]
    private static partial Regex FfmpegTimeRegex();

    public static string? ResolveFfmpeg() => FindExecutable("ffmpeg.exe");

    public static string? ResolveFfprobe() => FindExecutable("ffprobe.exe");

    private static string? FindExecutable(string fileName)
    {
        var pathVar = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrWhiteSpace(pathVar))
        {
            foreach (var rawDir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var candidate = Path.Combine(rawDir.Trim('"'), fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(local))
        {
            var wingetLink = Path.Combine(local, "Microsoft", "WinGet", "Links", fileName);
            if (File.Exists(wingetLink)) return wingetLink;

            var kerkenezTool = Path.Combine(local, "Programs", "Kerkenez", "tools", "ffmpeg", "bin", fileName);
            if (File.Exists(kerkenezTool)) return kerkenezTool;
        }

        const string systemFfmpeg = @"C:\ffmpeg\bin";
        var sysCandidate = Path.Combine(systemFfmpeg, fileName);
        if (File.Exists(sysCandidate)) return sysCandidate;

        // Final fallback through DependencyDetector in case probes/overrides expand resolution later.
        var kind = fileName.StartsWith("ffprobe", StringComparison.OrdinalIgnoreCase)
            ? DependencyKind.Ffprobe
            : DependencyKind.Ffmpeg;
        var report = new DependencyDetector().DetectAsync().GetAwaiter().GetResult();
        return report.Items.FirstOrDefault(i => i.Kind == kind)?.ResolvedPath;
    }

    public static bool TryParseTimestamp(string? raw, out TimeSpan value)
    {
        value = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var trimmed = raw.Trim();
        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            if (seconds < 0 || double.IsNaN(seconds) || double.IsInfinity(seconds))
            {
                return false;
            }

            value = TimeSpan.FromSeconds(seconds);
            return true;
        }

        var parts = trimmed.Split(':');
        if (parts.Length == 2)
        {
            if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mins) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var secs) &&
                mins >= 0 && secs >= 0 && secs < 60)
            {
                value = TimeSpan.FromSeconds(mins * 60d + secs);
                return true;
            }
            return false;
        }

        if (parts.Length == 3)
        {
            if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hrs) &&
                int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var mins) &&
                double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var secs) &&
                hrs >= 0 && mins is >= 0 and < 60 && secs >= 0 && secs < 60)
            {
                value = TimeSpan.FromSeconds(hrs * 3600d + mins * 60d + secs);
                return true;
            }
            return false;
        }

        return false;
    }

    public static string FormatFfmpegSeconds(TimeSpan ts) =>
        Math.Max(0d, ts.TotalSeconds).ToString("0.###", CultureInfo.InvariantCulture);

    public static Action<string>? CreateProgressCallback(
        TimeSpan totalDuration,
        IProgress<ConversionProgress>? progress,
        double startFraction = 0d,
        double endFraction = 1d,
        string? phaseLabel = null)
    {
        if (progress is null || totalDuration <= TimeSpan.Zero)
        {
            return null;
        }

        return line =>
        {
            var match = FfmpegTimeRegex().Match(line);
            if (!match.Success) return;

            if (!int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var h) ||
                !int.TryParse(match.Groups[2].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var m) ||
                !double.TryParse(match.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var s))
            {
                return;
            }

            var current = TimeSpan.FromSeconds(h * 3600d + m * 60d + s);
            var ratio = Math.Clamp(current.TotalSeconds / totalDuration.TotalSeconds, 0d, 1d);
            var mapped = startFraction + (endFraction - startFraction) * ratio;
            progress.Report(new ConversionProgress(mapped, phaseLabel ?? $"Processing {current:mm\\:ss} / {totalDuration:mm\\:ss}..."));
        };
    }

    public static void AppendAudioCodecArgs(List<string> args, string format, int bitrateKbps)
    {
        var kbps = Math.Clamp(bitrateKbps, 16, 320);
        switch ((format ?? "mp3").Trim().ToLowerInvariant())
        {
            case "mp3":
                args.AddRange(["-c:a", "libmp3lame", "-b:a", $"{kbps}k"]);
                break;
            case "wav":
                args.AddRange(["-c:a", "pcm_s16le"]);
                break;
            case "flac":
                args.AddRange(["-c:a", "flac"]);
                break;
            case "m4a":
            case "aac":
                args.AddRange(["-c:a", "aac", "-b:a", $"{kbps}k"]);
                break;
            case "opus":
                args.AddRange(["-c:a", "libopus", "-b:a", $"{Math.Min(kbps, 256)}k"]);
                break;
            case "ogg":
                args.AddRange(["-c:a", "libvorbis", "-b:a", $"{kbps}k"]);
                break;
            default:
                throw new ArgumentException($"Unsupported audio format '{format}'.");
        }
    }

    public static string GetAudioExtension(string format) =>
        (format ?? "mp3").Trim().ToLowerInvariant() switch
        {
            "aac" => ".m4a",
            var f => "." + f
        };

    public static string GetNullDevice() => OperatingSystem.IsWindows() ? "NUL" : "/dev/null";

    public static string TrimError(ProcessRunResult result)
    {
        if (result.TimedOut)
        {
            return "FFmpeg timed out before completing.";
        }

        if (result.WasCancelled)
        {
            return "FFmpeg operation was cancelled.";
        }

        var lines = result.StandardError
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        if (lines.Length == 0)
        {
            return $"FFmpeg exited with code {result.ExitCode}.";
        }

        var tail = string.Join(" | ", lines.TakeLast(4));
        return tail.Length > 600 ? tail[^600..] : tail;
    }

    public static void TryDeleteDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }
}
