namespace Kerkenez.Converter.Core.Tools.Media;

public sealed record TargetSizePlan(
    double TargetMegabytes,
    double EffectiveBitrateKbps,
    int VideoBitrateKbps,
    int AudioBitrateKbps,
    int? TargetHeight,
    bool UseMonoAudio,
    IReadOnlyList<string> Warnings);

public static class FfmpegBitrateCalculator
{
    public const int MinimumVideoBitrateKbps = 80;
    public const int MinimumAudioBitrateKbps = 16;

    public static double ResolvePresetMegabytes(string? preset, double customMegabytes) =>
        (preset ?? "custom").Trim().ToLowerInvariant() switch
        {
            "discord-10mb" => 10.0,
            "whatsapp-16mb" => 16.0,
            "email-25mb" => 25.0,
            _ => customMegabytes
        };

    public static TargetSizePlan CalculateVideoPlan(
        TimeSpan duration,
        double targetMegabytes,
        int? sourceHeight,
        int preferredAudioKbps = 128,
        bool autoDownscale = true,
        int maxHeight = 0,
        bool monoFallback = true,
        double containerOverheadRatio = 0.03)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Media duration must be greater than zero.");
        }

        if (targetMegabytes <= 0 || double.IsNaN(targetMegabytes) || double.IsInfinity(targetMegabytes))
        {
            throw new ArgumentOutOfRangeException(nameof(targetMegabytes), "Target size in MB must be a positive number.");
        }

        var overhead = Math.Clamp(containerOverheadRatio, 0d, 0.25d);
        // Decimal MB (1,000,000 bytes) keeps output safely under both 10 MB and 10 MiB upload caps.
        var usableBits = targetMegabytes * 1_000_000d * 8d * (1d - overhead);
        var totalKbps = usableBits / duration.TotalSeconds / 1000d;

        var warnings = new List<string>();
        var audioKbps = Math.Clamp(preferredAudioKbps, 32, 320);
        var useMono = false;

        // Keep audio within 30% of the total bitrate budget when space is tight.
        var maxAudioShare = (int)Math.Floor(totalKbps * 0.30d);
        if (audioKbps > maxAudioShare)
        {
            if (monoFallback && maxAudioShare <= 64)
            {
                audioKbps = Math.Clamp(maxAudioShare, 32, 48);
                useMono = true;
                warnings.Add($"Tight bitrate budget: switched audio to {audioKbps} kbps mono to preserve video quality.");
            }
            else
            {
                audioKbps = Math.Max(64, maxAudioShare);
                if (audioKbps < preferredAudioKbps)
                {
                    warnings.Add($"Audio bitrate lowered from {preferredAudioKbps} kbps to {audioKbps} kbps to fit {targetMegabytes:0.##} MB.");
                }
            }
        }
        else if (monoFallback && audioKbps <= 64)
        {
            useMono = true;
            warnings.Add($"Audio bitrate is {audioKbps} kbps; switching to mono for cleaner speech clarity.");
        }

        var videoKbps = (int)Math.Floor(totalKbps - audioKbps);
        if (videoKbps < MinimumVideoBitrateKbps)
        {
            var minTotalKbps = MinimumVideoBitrateKbps + 32;
            var minMb = minTotalKbps * 1000d * duration.TotalSeconds / (8d * 1_000_000d * (1d - overhead));
            throw new InvalidOperationException(
                $"Clip duration ({duration:mm\\:ss}) is too long for {targetMegabytes:0.##} MB (calculated video bitrate {videoKbps} kbps < {MinimumVideoBitrateKbps} kbps floor). " +
                $"Trim the clip or increase target size to at least {minMb:0.##} MB.");
        }

        int? targetHeight = sourceHeight;
        if (maxHeight > 0 && (targetHeight is null || targetHeight > maxHeight))
        {
            targetHeight = maxHeight;
        }

        if (autoDownscale)
        {
            if (videoKbps < 220 && (targetHeight is null || targetHeight > 360))
            {
                targetHeight = 360;
                warnings.Add($"Low video bitrate ({videoKbps} kbps): auto-downscaling height to 360p for cleaner compression.");
            }
            else if (videoKbps < 450 && (targetHeight is null || targetHeight > 480))
            {
                targetHeight = 480;
                warnings.Add($"Low video bitrate ({videoKbps} kbps): auto-downscaling height to 480p for cleaner compression.");
            }
            else if (videoKbps < 1000 && (targetHeight is null || targetHeight > 720))
            {
                targetHeight = 720;
                warnings.Add($"Moderate-low video bitrate ({videoKbps} kbps): auto-downscaling height to 720p.");
            }
        }
        else if (videoKbps < 500 && (sourceHeight ?? 1080) >= 720)
        {
            warnings.Add($"Low video bitrate ({videoKbps} kbps) at {sourceHeight ?? 1080}p; consider enabling auto-downscale or lowering max-height.");
        }

        if (videoKbps < 300)
        {
            warnings.Add($"Very low video bitrate ({videoKbps} kbps) may show visible blocking on high-motion scenes.");
        }

        return new TargetSizePlan(
            TargetMegabytes: targetMegabytes,
            EffectiveBitrateKbps: Math.Round(totalKbps, 1),
            VideoBitrateKbps: videoKbps,
            AudioBitrateKbps: audioKbps,
            TargetHeight: targetHeight,
            UseMonoAudio: useMono,
            Warnings: warnings);
    }

    public static TargetSizePlan CalculateAudioPlan(
        TimeSpan duration,
        double targetMegabytes,
        string format,
        bool monoFallback = true,
        double containerOverheadRatio = 0.025)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), "Media duration must be greater than zero.");
        }

        if (targetMegabytes <= 0 || double.IsNaN(targetMegabytes) || double.IsInfinity(targetMegabytes))
        {
            throw new ArgumentOutOfRangeException(nameof(targetMegabytes), "Target size in MB must be a positive number.");
        }

        var normalizedFormat = (format ?? "mp3").Trim().ToLowerInvariant();
        var overhead = Math.Clamp(containerOverheadRatio, 0d, 0.25d);
        var usableBits = targetMegabytes * 1_000_000d * 8d * (1d - overhead);
        var totalKbps = usableBits / duration.TotalSeconds / 1000d;
        var rawAudioKbps = (int)Math.Floor(totalKbps);

        if (rawAudioKbps < MinimumAudioBitrateKbps)
        {
            var minMb = MinimumAudioBitrateKbps * 1000d * duration.TotalSeconds / (8d * 1_000_000d * (1d - overhead));
            throw new InvalidOperationException(
                $"Audio duration ({duration:mm\\:ss}) is too long for {targetMegabytes:0.##} MB (calculated bitrate {rawAudioKbps} kbps < {MinimumAudioBitrateKbps} kbps floor). " +
                $"Trim the audio or increase target size to at least {minMb:0.##} MB.");
        }

        var codecMax = normalizedFormat == "opus" ? 256 : 320;
        var audioKbps = Math.Min(rawAudioKbps, codecMax);
        var warnings = new List<string>();

        var monoThreshold = normalizedFormat == "opus" ? 48 : 64;
        var useMono = false;
        if (monoFallback && audioKbps <= monoThreshold)
        {
            useMono = true;
            warnings.Add($"Low audio bitrate ({audioKbps} kbps for {normalizedFormat.ToUpperInvariant()}): switching to mono to improve clarity.");
        }

        if (audioKbps < 32)
        {
            warnings.Add($"Very low audio bitrate ({audioKbps} kbps) may cause audible compression artifacts.");
        }

        return new TargetSizePlan(
            TargetMegabytes: targetMegabytes,
            EffectiveBitrateKbps: Math.Round(totalKbps, 1),
            VideoBitrateKbps: 0,
            AudioBitrateKbps: audioKbps,
            TargetHeight: null,
            UseMonoAudio: useMono,
            Warnings: warnings);
    }
}
