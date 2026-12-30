using System.IO;
using System.Text;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Media;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class MediaSuiteToolsTests : IDisposable
{
    private readonly string _root;

    public MediaSuiteToolsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-media-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
        }
    }

    // --- Pure unit tests ---

    [Fact]
    public void BitrateCalculator_ResolvesPresets_AndAppliesOverheadAndWarnings()
    {
        Assert.Equal(10.0, FfmpegBitrateCalculator.ResolvePresetMegabytes("discord-10mb", 5.0));
        Assert.Equal(16.0, FfmpegBitrateCalculator.ResolvePresetMegabytes("whatsapp-16mb", 5.0));
        Assert.Equal(25.0, FfmpegBitrateCalculator.ResolvePresetMegabytes("email-25mb", 5.0));
        Assert.Equal(7.5, FfmpegBitrateCalculator.ResolvePresetMegabytes("custom", 7.5));

        // 10 MB for 10 seconds with 3% overhead => ~7760 kbps total.
        var roomy = FfmpegBitrateCalculator.CalculateVideoPlan(
            TimeSpan.FromSeconds(10), 10.0, sourceHeight: 1080, preferredAudioKbps: 128);
        Assert.InRange(roomy.EffectiveBitrateKbps, 7700, 7800);
        Assert.Equal(128, roomy.AudioBitrateKbps);
        Assert.Equal(1080, roomy.TargetHeight);
        Assert.False(roomy.UseMonoAudio);
        Assert.Empty(roomy.Warnings);

        // 10 MB for 200 seconds => ~388 kbps total => triggers downscale + low bitrate warning.
        var tight = FfmpegBitrateCalculator.CalculateVideoPlan(
            TimeSpan.FromSeconds(200), 10.0, sourceHeight: 1080, preferredAudioKbps: 128, autoDownscale: true);
        Assert.True(tight.VideoBitrateKbps < 350);
        Assert.Equal(480, tight.TargetHeight);
        Assert.NotEmpty(tight.Warnings);

        // Explicit maxHeight respected even when bitrate is roomy.
        var capped = FfmpegBitrateCalculator.CalculateVideoPlan(
            TimeSpan.FromSeconds(10), 25.0, sourceHeight: 2160, maxHeight: 720);
        Assert.Equal(720, capped.TargetHeight);

        // Extremely long clip for tiny size throws clear error.
        var ex = Assert.Throws<InvalidOperationException>(() =>
            FfmpegBitrateCalculator.CalculateVideoPlan(TimeSpan.FromHours(1), 1.0, sourceHeight: 1080));
        Assert.Contains("too long", ex.Message, StringComparison.OrdinalIgnoreCase);

        // Very tight audio plan triggers mono fallback.
        var audioTight = FfmpegBitrateCalculator.CalculateAudioPlan(
            TimeSpan.FromMinutes(30), 10.0, "mp3", monoFallback: true);
        Assert.True(audioTight.UseMonoAudio);
        Assert.InRange(audioTight.AudioBitrateKbps, 35, 50);
        Assert.NotEmpty(audioTight.Warnings);
    }

    [Fact]
    public void MediaProbeService_ParseFfprobeJson_ExtractsAllFields()
    {
        const string sampleJson = """
            {
              "streams": [
                { "codec_type": "video", "codec_name": "h264", "width": 1920, "height": 1080, "r_frame_rate": "30000/1001" },
                { "codec_type": "audio", "codec_name": "aac", "channels": 2, "sample_rate": "48000" },
                { "codec_type": "subtitle", "codec_name": "subrip" }
              ],
              "format": {
                "duration": "12.500000",
                "size": "4567890",
                "bit_rate": "2923449"
              }
            }
            """;

        var info = MediaProbeService.ParseFfprobeJson(sampleJson);
        Assert.NotNull(info);
        Assert.Equal(12.5, info.Duration.TotalSeconds, 3);
        Assert.Equal(1920, info.Width);
        Assert.Equal(1080, info.Height);
        Assert.Equal(29.97, info.FrameRate!.Value, 2);
        Assert.Equal("h264", info.VideoCodec);
        Assert.Equal("aac", info.AudioCodec);
        Assert.Equal(2, info.AudioChannels);
        Assert.Equal(48000, info.AudioSampleRate);
        Assert.Equal(4567890, info.FileSizeBytes);
        Assert.Equal(2923449, info.OverallBitrateBps);
        Assert.Equal(1, info.SubtitleStreamCount);
        Assert.True(info.HasVideo);
        Assert.True(info.HasAudio);
    }

    [Theory]
    [InlineData("00:01:30.5", 90.5)]
    [InlineData("02:15", 135.0)]
    [InlineData("12.25", 12.25)]
    [InlineData("0", 0.0)]
    public void TryParseTimestamp_AcceptsValidFormats(string input, double expectedSeconds)
    {
        Assert.True(FfmpegToolHelpers.TryParseTimestamp(input, out var ts));
        Assert.Equal(expectedSeconds, ts.TotalSeconds, 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-5")]
    [InlineData("00:75:00")]
    [InlineData("abc")]
    public void TryParseTimestamp_RejectsInvalidFormats(string input)
    {
        Assert.False(FfmpegToolHelpers.TryParseTimestamp(input, out _));
    }

    // --- Mocked runner tests (exact FFmpeg CLI contract verification) ---

    [Fact]
    public async Task VideoCompressTool_Libx264RunsTwoPass_AndNvencRunsSingleInvocationMultipass()
    {
        var input = Path.Combine(_root, "dummy.mp4");
        var outX264 = Path.Combine(_root, "out-x264.mp4");
        var outNvenc = Path.Combine(_root, "out-nvenc.mp4");
        await File.WriteAllBytesAsync(input, new byte[1024]);

        var probe = new StubProbe(new MediaProbeInfo(
            TimeSpan.FromSeconds(30), 1920, 1080, 30, "h264", "aac", 2, 48000, 5_000_000, 1024, 0, true, true));

        // 1) libx264 => 2 invocations with -pass 1 then -pass 2, temp dir cleaned up
        var x264Runner = new RecordingRunner(createOutputFile: true);
        var x264Tool = new VideoCompressTool(x264Runner, probe, () => "ffmpeg.exe");
        var x264Res = await x264Tool.ExecuteAsync(new ConversionRequest([input], outX264, new ToolOptionValues(new Dictionary<string, object?>
        {
            ["preset"] = "discord-10mb",
            ["encoder"] = "libx264"
        })));

        Assert.True(x264Res.Succeeded, x264Res.ErrorMessage);
        Assert.Equal(2, x264Runner.Requests.Count);
        Assert.Contains("-pass:v", x264Runner.Requests[0].Arguments);
        Assert.Contains("1", x264Runner.Requests[0].Arguments);
        Assert.Contains("null", x264Runner.Requests[0].Arguments);
        Assert.Contains("-pass:v", x264Runner.Requests[1].Arguments);
        Assert.Contains("2", x264Runner.Requests[1].Arguments);
        var passLogIdx = x264Runner.Requests[0].Arguments.ToList().IndexOf("-passlogfile:v");
        var passLogDir = Path.GetDirectoryName(x264Runner.Requests[0].Arguments[passLogIdx + 1]);
        Assert.False(Directory.Exists(passLogDir));

        // 2) h264_nvenc => single invocation with -multipass fullres -rc vbr -b:v -maxrate -bufsize
        var nvencRunner = new RecordingRunner(createOutputFile: true);
        var nvencTool = new VideoCompressTool(nvencRunner, probe, () => "ffmpeg.exe");
        var nvencRes = await nvencTool.ExecuteAsync(new ConversionRequest([input], outNvenc, new ToolOptionValues(new Dictionary<string, object?>
        {
            ["preset"] = "discord-10mb",
            ["encoder"] = "h264_nvenc"
        })));

        Assert.True(nvencRes.Succeeded, nvencRes.ErrorMessage);
        Assert.Single(nvencRunner.Requests);
        var args = nvencRunner.Requests[0].Arguments;
        Assert.Contains("h264_nvenc", args);
        Assert.Contains("-multipass", args);
        Assert.Contains("fullres", args);
        Assert.Contains("-rc", args);
        Assert.Contains("vbr", args);
        Assert.Contains("-maxrate", args);
        Assert.Contains("-bufsize", args);
        Assert.DoesNotContain("-pass:v", args);
        Assert.DoesNotContain("-pass", args);
    }

    [Fact]
    public async Task VideoSubtitleTool_BurnCopiesToTempWorkingDirWithRelativeFilename()
    {
        var inputDir = Path.Combine(_root, "folder with spaces");
        Directory.CreateDirectory(inputDir);
        var input = Path.Combine(inputDir, "clip.mp4");
        var sub = Path.Combine(inputDir, "my subtitle's file.srt");
        var output = Path.Combine(inputDir, "out.mp4");
        await File.WriteAllBytesAsync(input, new byte[256]);
        await File.WriteAllTextAsync(sub, "1\n00:00:00,000 --> 00:00:01,000\nHello\n");

        var runner = new RecordingRunner(createOutputFile: true);
        var tool = new VideoSubtitleTool(runner, () => "ffmpeg.exe");
        var res = await tool.ExecuteAsync(new ConversionRequest([input], output, new ToolOptionValues(new Dictionary<string, object?>
        {
            ["action"] = "burn",
            ["subtitle-path"] = sub
        })));

        Assert.True(res.Succeeded, res.ErrorMessage);
        var req = Assert.Single(runner.Requests);
        Assert.NotNull(req.WorkingDirectory);
        Assert.Contains("subtitles=subs.srt", req.Arguments);
        Assert.DoesNotContain(req.Arguments, a => a.StartsWith("subtitles=", StringComparison.Ordinal) && a.Contains(':'));
        Assert.False(Directory.Exists(req.WorkingDirectory));
    }

    [Fact]
    public async Task MissingFfmpeg_ReturnsCleanErrorWithWingetHint()
    {
        var input = Path.Combine(_root, "sample.mp4");
        await File.WriteAllBytesAsync(input, new byte[64]);

        var tool = new VideoFormatTool(new RecordingRunner(false), new StubProbe(null), () => null);
        var res = await tool.ExecuteAsync(new ConversionRequest([input], Path.Combine(_root, "o.mp4"), ToolOptionValues.Empty));

        Assert.False(res.Succeeded);
        Assert.Contains("winget install Gyan.FFmpeg", res.ErrorMessage);
    }

    [Fact]
    public async Task AudioMergeAndExtend_BuildExpectedArguments()
    {
        var a = Path.Combine(_root, "a.wav");
        var b = Path.Combine(_root, "b.wav");
        await File.WriteAllBytesAsync(a, new byte[64]);
        await File.WriteAllBytesAsync(b, new byte[64]);

        var mergeRunner = new RecordingRunner(createOutputFile: true);
        var mergeTool = new AudioMergeTool(mergeRunner, () => "ffmpeg.exe");
        var mRes = await mergeTool.ExecuteAsync(new ConversionRequest([a, b], Path.Combine(_root, "m.mp3"), new ToolOptionValues(new Dictionary<string, object?>
        {
            ["format"] = "mp3",
            ["normalize"] = true
        })));
        Assert.True(mRes.Succeeded);
        var mArgs = Assert.Single(mergeRunner.Requests).Arguments;
        Assert.Contains(mArgs, x => x.Contains("concat=n=2:v=0:a=1") && x.Contains("loudnorm="));

        var losslessRunner = new RecordingRunner(createOutputFile: true);
        var losslessTool = new AudioMergeTool(losslessRunner, () => "ffmpeg.exe");
        var lRes = await losslessTool.ExecuteAsync(new ConversionRequest([a, b], Path.Combine(_root, "ml.wav"), new ToolOptionValues(new Dictionary<string, object?>
        {
            ["lossless-concat"] = true
        })));
        Assert.True(lRes.Succeeded);
        var lArgs = Assert.Single(losslessRunner.Requests).Arguments;
        Assert.Contains("concat", lArgs);
        Assert.Contains("-safe", lArgs);
        Assert.Contains("copy", lArgs);

        var extRunner = new RecordingRunner(createOutputFile: true);
        var extTool = new AudioExtendTool(extRunner, new StubProbe(null), () => "ffmpeg.exe");
        var eRes = await extTool.ExecuteAsync(new ConversionRequest([a], Path.Combine(_root, "ext.mp3"), new ToolOptionValues(new Dictionary<string, object?>
        {
            ["duration"] = "30",
            ["format"] = "mp3",
            ["fade-out-seconds"] = 2.0
        })));
        Assert.True(eRes.Succeeded);
        var eArgs = Assert.Single(extRunner.Requests).Arguments;
        Assert.Contains("-stream_loop", eArgs);
        Assert.Contains("-1", eArgs);
        Assert.Contains("-t", eArgs);
        Assert.Contains("30", eArgs);
        Assert.Contains(eArgs, x => x.Contains("afade=t=out:st=28:d=2"));
    }

    [Fact]
    public async Task VideoToGifAndFormatAndAudioFormat_BuildExpectedArguments()
    {
        var input = Path.Combine(_root, "in.mkv");
        await File.WriteAllBytesAsync(input, new byte[64]);

        var remuxRunner = new RecordingRunner(createOutputFile: true);
        var remuxTool = new VideoFormatTool(remuxRunner, new StubProbe(null), () => "ffmpeg.exe");
        var rRes = await remuxTool.ExecuteAsync(new ConversionRequest([input], Path.Combine(_root, "r.mp4"), new ToolOptionValues(new Dictionary<string, object?>
        {
            ["format"] = "mp4",
            ["remux"] = true
        })));
        Assert.True(rRes.Succeeded);
        Assert.Contains("copy", remuxRunner.Requests[0].Arguments);
        Assert.Contains("+faststart", remuxRunner.Requests[0].Arguments);

        var gifRunner = new RecordingRunner(createOutputFile: true);
        var gifTool = new VideoToGifTool(gifRunner, () => "ffmpeg.exe");
        var gRes = await gifTool.ExecuteAsync(new ConversionRequest([input], Path.Combine(_root, "g.gif"), new ToolOptionValues(new Dictionary<string, object?>
        {
            ["format"] = "gif",
            ["fps"] = 10,
            ["width"] = 320
        })));
        Assert.True(gRes.Succeeded);
        Assert.Equal(2, gifRunner.Requests.Count);
        Assert.Contains(gifRunner.Requests[0].Arguments, x => x.Contains("palettegen"));
        Assert.Contains(gifRunner.Requests[1].Arguments, x => x.Contains("paletteuse"));

        var afRunner = new RecordingRunner(createOutputFile: true);
        var afTool = new AudioFormatTool(afRunner, () => "ffmpeg.exe");
        var afRes = await afTool.ExecuteAsync(new ConversionRequest([input], Path.Combine(_root, "norm.mp3"), new ToolOptionValues(new Dictionary<string, object?>
        {
            ["format"] = "mp3",
            ["normalize"] = true
        })));
        Assert.True(afRes.Succeeded);
        Assert.Contains(afRunner.Requests[0].Arguments, x => x.Contains("loudnorm=I=-16"));
    }

    // --- Live FFmpeg / FFprobe integration test ---

    [Fact]
    public async Task LiveFfmpegPipeline_EndToEndSmokeTest_AcrossMediaTools()
    {
        var ffmpeg = FfmpegToolHelpers.ResolveFfmpeg();
        var ffprobe = FfmpegToolHelpers.ResolveFfprobe();
        if (string.IsNullOrWhiteSpace(ffmpeg) || string.IsNullOrWhiteSpace(ffprobe))
        {
            // Host without FFmpeg skips live smoke test cleanly.
            return;
        }

        var runner = new ExternalProcessRunner();
        var probe = new MediaProbeService(runner, () => ffprobe);

        // Create a synthetic 2-second 640x360 H.264/AAC MKV + 1-second stereo WAVs.
        var mkvPath = Path.Combine(_root, "source.mkv");
        var synthVideo = await runner.RunAsync(new ProcessRunRequest(
            ffmpeg,
            [
                "-y",
                "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24:duration=2",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=2",
                "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p",
                "-c:a", "aac", "-b:a", "128k",
                "-shortest",
                mkvPath
            ],
            Timeout: TimeSpan.FromSeconds(30)));
        Assert.True(synthVideo.ExitCode == 0 && File.Exists(mkvPath), synthVideo.StandardError);

        var wav1 = Path.Combine(_root, "tone1.wav");
        var wav2 = Path.Combine(_root, "tone2.wav");
        foreach (var (path, freq) in new[] { (wav1, 440), (wav2, 660) })
        {
            var r = await runner.RunAsync(new ProcessRunRequest(
                ffmpeg,
                ["-y", "-f", "lavfi", "-i", $"sine=frequency={freq}:duration=1", "-ar", "44100", "-ac", "2", path],
                Timeout: TimeSpan.FromSeconds(15)));
            Assert.Equal(0, r.ExitCode);
        }

        // 1) Lossless remux MKV -> MP4
        var remuxedMp4 = Path.Combine(_root, "remuxed.mp4");
        var remuxRes = await new VideoFormatTool(runner, probe, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([mkvPath], remuxedMp4, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "mp4", ["remux"] = true })));
        Assert.True(remuxRes.Succeeded, remuxRes.ErrorMessage);
        var remuxInfo = await probe.ProbeAsync(remuxedMp4);
        Assert.NotNull(remuxInfo);
        Assert.True(remuxInfo.HasVideo && remuxInfo.HasAudio);
        Assert.InRange(remuxInfo.Duration.TotalSeconds, 1.8, 2.3);

        // 2) 2-pass libx264 target MB compression
        var compressedMp4 = Path.Combine(_root, "compressed.mp4");
        var compRes = await new VideoCompressTool(runner, probe, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([remuxedMp4], compressedMp4, new ToolOptionValues(new Dictionary<string, object?>
            {
                ["preset"] = "custom",
                ["target-mb"] = 0.5,
                ["encoder"] = "libx264"
            })));
        Assert.True(compRes.Succeeded, compRes.ErrorMessage);
        Assert.True(new FileInfo(compressedMp4).Length <= 650_000, $"Expected <= 650 KB, got {new FileInfo(compressedMp4).Length} bytes.");
        var compInfo = await probe.ProbeAsync(compressedMp4);
        Assert.NotNull(compInfo);
        Assert.True(compInfo.HasVideo);

        // 3) Trim 0.5s -> 1.5s
        var trimmedMp4 = Path.Combine(_root, "trimmed.mp4");
        var trimRes = await new VideoTrimTool(runner, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([remuxedMp4], trimmedMp4, new ToolOptionValues(new Dictionary<string, object?> { ["start"] = "0.5", ["end"] = "1.5" })));
        Assert.True(trimRes.Succeeded, trimRes.ErrorMessage);
        var trimInfo = await probe.ProbeAsync(trimmedMp4);
        Assert.NotNull(trimInfo);
        Assert.InRange(trimInfo.Duration.TotalSeconds, 0.8, 1.3);

        // 4) Video -> GIF (2-pass palettegen) & animated WebP
        var gifPath = Path.Combine(_root, "clip.gif");
        var gifRes = await new VideoToGifTool(runner, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([remuxedMp4], gifPath, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "gif", ["fps"] = 8, ["width"] = 240, ["duration"] = "1" })));
        Assert.True(gifRes.Succeeded, gifRes.ErrorMessage);
        var gifHeader = Encoding.ASCII.GetString(File.ReadAllBytes(gifPath), 0, 6);
        Assert.StartsWith("GIF8", gifHeader);

        var webpPath = Path.Combine(_root, "clip.webp");
        var webpRes = await new VideoToGifTool(runner, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([remuxedMp4], webpPath, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "webp", ["fps"] = 8, ["width"] = 240, ["duration"] = "1" })));
        Assert.True(webpRes.Succeeded, webpRes.ErrorMessage);
        var webpBytes = await File.ReadAllBytesAsync(webpPath);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(webpBytes, 0, 4));
        Assert.Equal("WEBP", Encoding.ASCII.GetString(webpBytes, 8, 4));

        // 5) Extract MP3 + Mute video
        var extractedMp3 = Path.Combine(_root, "extracted.mp3");
        var extAudioRes = await new VideoAudioTrackTool(runner, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([remuxedMp4], extractedMp3, new ToolOptionValues(new Dictionary<string, object?> { ["action"] = "extract", ["format"] = "mp3" })));
        Assert.True(extAudioRes.Succeeded, extAudioRes.ErrorMessage);
        var extInfo = await probe.ProbeAsync(extractedMp3);
        Assert.NotNull(extInfo);
        Assert.True(extInfo.HasAudio && !extInfo.HasVideo);

        var mutedMp4 = Path.Combine(_root, "muted.mp4");
        var muteRes = await new VideoAudioTrackTool(runner, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([remuxedMp4], mutedMp4, new ToolOptionValues(new Dictionary<string, object?> { ["action"] = "mute" })));
        Assert.True(muteRes.Succeeded, muteRes.ErrorMessage);
        var muteInfo = await probe.ProbeAsync(mutedMp4);
        Assert.NotNull(muteInfo);
        Assert.True(muteInfo.HasVideo && !muteInfo.HasAudio);

        // 6) Burn subtitles from a Windows path containing spaces and drive letter
        var subDir = Path.Combine(_root, "Sub Folder With Spaces");
        Directory.CreateDirectory(subDir);
        var srtPath = Path.Combine(subDir, "test subs.srt");
        await File.WriteAllTextAsync(srtPath, "1\r\n00:00:00,000 --> 00:00:01,800\r\nKerkenez Converter\r\n", new UTF8Encoding(false));
        var burnedMp4 = Path.Combine(_root, "burned.mp4");
        var subRes = await new VideoSubtitleTool(runner, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([remuxedMp4], burnedMp4, new ToolOptionValues(new Dictionary<string, object?> { ["action"] = "burn", ["subtitle-path"] = srtPath })));
        Assert.True(subRes.Succeeded, subRes.ErrorMessage);
        var subInfo = await probe.ProbeAsync(burnedMp4);
        Assert.NotNull(subInfo);
        Assert.True(subInfo.HasVideo && subInfo.HasAudio);

        // 7) Audio normalize, merge, and extend (1s -> 3s with fade-out)
        var normMp3 = Path.Combine(_root, "norm.mp3");
        var normRes = await new AudioFormatTool(runner, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([wav1], normMp3, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "mp3", ["normalize"] = true })));
        Assert.True(normRes.Succeeded, normRes.ErrorMessage);

        var mergedMp3 = Path.Combine(_root, "merged.mp3");
        var mergeRes = await new AudioMergeTool(runner, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([wav1, wav2], mergedMp3, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "mp3" })));
        Assert.True(mergeRes.Succeeded, mergeRes.ErrorMessage);
        var mergedInfo = await probe.ProbeAsync(mergedMp3);
        Assert.NotNull(mergedInfo);
        Assert.InRange(mergedInfo.Duration.TotalSeconds, 1.8, 2.3);

        var extendedMp3 = Path.Combine(_root, "extended.mp3");
        var extendRes = await new AudioExtendTool(runner, probe, () => ffmpeg).ExecuteAsync(
            new ConversionRequest([wav1], extendedMp3, new ToolOptionValues(new Dictionary<string, object?> { ["duration"] = "3", ["format"] = "mp3", ["fade-out-seconds"] = 0.5 })));
        Assert.True(extendRes.Succeeded, extendRes.ErrorMessage);
        var extendedInfo = await probe.ProbeAsync(extendedMp3);
        Assert.NotNull(extendedInfo);
        Assert.InRange(extendedInfo.Duration.TotalSeconds, 2.8, 3.3);
    }

    private sealed class StubProbe(MediaProbeInfo? info) : IMediaProbeService
    {
        public Task<MediaProbeInfo?> ProbeAsync(string mediaPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(info);
    }

    private sealed class RecordingRunner(bool createOutputFile) : IExternalProcessRunner
    {
        public List<ProcessRunRequest> Requests { get; } = [];

        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default)
        {
            Requests.Add(request);
            if (createOutputFile && request.Arguments.Count > 0)
            {
                var outPath = request.Arguments[^1];
                if (!outPath.Equals("NUL", StringComparison.OrdinalIgnoreCase) &&
                    !outPath.Equals("/dev/null", StringComparison.OrdinalIgnoreCase) &&
                    Path.IsPathRooted(outPath))
                {
                    var dir = Path.GetDirectoryName(outPath);
                    if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                    File.WriteAllBytes(outPath, new byte[128]);
                }
            }

            return Task.FromResult(new ProcessRunResult(0, string.Empty, string.Empty, false, false, TimeSpan.FromMilliseconds(5)));
        }
    }
}
