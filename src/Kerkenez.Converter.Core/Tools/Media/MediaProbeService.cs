using System.Globalization;
using System.Text.Json;
using Kerkenez.Converter.Core.Execution;

namespace Kerkenez.Converter.Core.Tools.Media;

public sealed record MediaProbeInfo(
    TimeSpan Duration,
    int? Width,
    int? Height,
    double? FrameRate,
    string? VideoCodec,
    string? AudioCodec,
    int? AudioChannels,
    int? AudioSampleRate,
    long? OverallBitrateBps,
    long FileSizeBytes,
    int SubtitleStreamCount,
    bool HasVideo,
    bool HasAudio);

public interface IMediaProbeService
{
    Task<MediaProbeInfo?> ProbeAsync(string mediaPath, CancellationToken cancellationToken = default);
}

public sealed class MediaProbeService : IMediaProbeService
{
    private readonly IExternalProcessRunner _processRunner;
    private readonly Func<string?> _ffprobeResolver;

    public MediaProbeService()
        : this(new ExternalProcessRunner(), null)
    {
    }

    public MediaProbeService(
        IExternalProcessRunner processRunner,
        Func<string?>? ffprobeResolver = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _ffprobeResolver = ffprobeResolver ?? FfmpegToolHelpers.ResolveFfprobe;
    }

    public async Task<MediaProbeInfo?> ProbeAsync(string mediaPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
        {
            return null;
        }

        var ffprobe = _ffprobeResolver();
        if (string.IsNullOrWhiteSpace(ffprobe))
        {
            return null;
        }

        var result = await _processRunner.RunAsync(
            new ProcessRunRequest(
                ffprobe,
                ["-v", "quiet", "-print_format", "json", "-show_format", "-show_streams", mediaPath],
                Timeout: TimeSpan.FromSeconds(15)),
            cancellationToken).ConfigureAwait(false);

        if (result.TimedOut || result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            return null;
        }

        var fallbackSize = new FileInfo(mediaPath).Length;
        return ParseFfprobeJson(result.StandardOutput, fallbackSize);
    }

    internal static MediaProbeInfo? ParseFfprobeJson(string json, long fallbackFileSizeBytes = 0)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var duration = TimeSpan.Zero;
            long? overallBitrate = null;
            var fileSize = fallbackFileSizeBytes;

            if (root.TryGetProperty("format", out var formatEl) && formatEl.ValueKind == JsonValueKind.Object)
            {
                if (TryReadDouble(formatEl, "duration", out var formatSeconds) && formatSeconds > 0)
                {
                    duration = TimeSpan.FromSeconds(formatSeconds);
                }

                if (TryReadInt64(formatEl, "bit_rate", out var bps) && bps > 0)
                {
                    overallBitrate = bps;
                }

                if (TryReadInt64(formatEl, "size", out var sz) && sz > 0)
                {
                    fileSize = sz;
                }
            }

            int? width = null;
            int? height = null;
            double? frameRate = null;
            string? videoCodec = null;
            string? audioCodec = null;
            int? audioChannels = null;
            int? audioSampleRate = null;
            var subtitleCount = 0;
            var hasVideo = false;
            var hasAudio = false;

            if (root.TryGetProperty("streams", out var streamsEl) && streamsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streamsEl.EnumerateArray())
                {
                    if (stream.ValueKind != JsonValueKind.Object) continue;

                    var codecType = TryReadString(stream, "codec_type")?.ToLowerInvariant();
                    if (codecType == "video")
                    {
                        if (!hasVideo)
                        {
                            hasVideo = true;
                            videoCodec = TryReadString(stream, "codec_name");
                            if (TryReadInt32(stream, "width", out var w) && w > 0) width = w;
                            if (TryReadInt32(stream, "height", out var h) && h > 0) height = h;
                            frameRate = ParseFrameRate(TryReadString(stream, "r_frame_rate"))
                                ?? ParseFrameRate(TryReadString(stream, "avg_frame_rate"));
                        }

                        if (duration <= TimeSpan.Zero && TryReadDouble(stream, "duration", out var vs) && vs > 0)
                        {
                            duration = TimeSpan.FromSeconds(vs);
                        }
                    }
                    else if (codecType == "audio")
                    {
                        if (!hasAudio)
                        {
                            hasAudio = true;
                            audioCodec = TryReadString(stream, "codec_name");
                            if (TryReadInt32(stream, "channels", out var ch) && ch > 0) audioChannels = ch;
                            if (TryReadInt32(stream, "sample_rate", out var sr) && sr > 0) audioSampleRate = sr;
                        }

                        if (duration <= TimeSpan.Zero && TryReadDouble(stream, "duration", out var aSec) && aSec > 0)
                        {
                            duration = TimeSpan.FromSeconds(aSec);
                        }
                    }
                    else if (codecType == "subtitle")
                    {
                        subtitleCount++;
                    }
                }
            }

            return new MediaProbeInfo(
                Duration: duration,
                Width: width,
                Height: height,
                FrameRate: frameRate,
                VideoCodec: videoCodec,
                AudioCodec: audioCodec,
                AudioChannels: audioChannels,
                AudioSampleRate: audioSampleRate,
                OverallBitrateBps: overallBitrate,
                FileSizeBytes: fileSize,
                SubtitleStreamCount: subtitleCount,
                HasVideo: hasVideo,
                HasAudio: hasAudio);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? TryReadString(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var el)) return null;
        return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }

    private static bool TryReadDouble(JsonElement obj, string propertyName, out double value)
    {
        value = 0;
        if (!obj.TryGetProperty(propertyName, out var el)) return false;
        if (el.ValueKind == JsonValueKind.Number) return el.TryGetDouble(out value);
        if (el.ValueKind == JsonValueKind.String)
        {
            return double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
        return false;
    }

    private static bool TryReadInt64(JsonElement obj, string propertyName, out long value)
    {
        value = 0;
        if (!obj.TryGetProperty(propertyName, out var el)) return false;
        if (el.ValueKind == JsonValueKind.Number) return el.TryGetInt64(out value);
        if (el.ValueKind == JsonValueKind.String)
        {
            return long.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
        return false;
    }

    private static bool TryReadInt32(JsonElement obj, string propertyName, out int value)
    {
        value = 0;
        if (!obj.TryGetProperty(propertyName, out var el)) return false;
        if (el.ValueKind == JsonValueKind.Number) return el.TryGetInt32(out value);
        if (el.ValueKind == JsonValueKind.String)
        {
            return int.TryParse(el.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }
        return false;
    }

    private static double? ParseFrameRate(string? fraction)
    {
        if (string.IsNullOrWhiteSpace(fraction)) return null;

        var parts = fraction.Split('/', 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 2 &&
            double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) &&
            den > 0 &&
            num > 0)
        {
            return Math.Round(num / den, 3);
        }

        if (double.TryParse(fraction, NumberStyles.Float, CultureInfo.InvariantCulture, out var direct) && direct > 0)
        {
            return Math.Round(direct, 3);
        }

        return null;
    }
}
