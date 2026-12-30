using System.IO;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Execution;
using Microsoft.Win32;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class DependencyDetectorTests
{
    [Fact]
    public async Task DetectAsync_WithMockedProbes_ReportsAllNineStatusesAccurately()
    {
        var env = new FakeEnvProbe(
            files: new Dictionary<string, string?>
            {
                [@"C:\ffmpeg\bin\ffmpeg.exe"] = "7.1",
                [@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"] = "131.0.0.0",
                [@"C:\Tools\ocrmypdf.exe"] = "16.0.0",
                [@"C:\LocalAppData\Programs\Kerkenez\bin\kconv.exe"] = "0.0.1"
            },
            pathVar: @"C:\Tools",
            regKeys: ["PowerPoint.Application", "Word.Application"]);

        var ocr = new FakeOcrProbe([new OcrLanguageInfo("en-US", "English (United States)"), new OcrLanguageInfo("tr-TR", "Turkish")]);
        var proc = new FakeProcessRunner("ffmpeg version 7.1-essentials_build");
        var detector = new DependencyDetector(env, ocr, proc);

        var report = await detector.DetectAsync();

        Assert.Equal(11, report.Items.Count);
        var byKind = report.Items.ToDictionary(i => i.Kind);

        Assert.Equal(DependencyAvailability.Available, byKind[DependencyKind.Ffmpeg].Availability);
        Assert.Equal("ffmpeg version 7.1-essentials_build", byKind[DependencyKind.Ffmpeg].Version);
        Assert.Equal(DependencyAvailability.Missing, byKind[DependencyKind.Ffprobe].Availability);
        Assert.Equal(DependencyAvailability.Available, byKind[DependencyKind.EdgeOrChromeHeadless].Availability);
        Assert.Equal(DependencyAvailability.Partial, byKind[DependencyKind.OfficeCom].Availability);
        Assert.Contains("PowerPoint, Word", byKind[DependencyKind.OfficeCom].Details);
        Assert.Equal(DependencyAvailability.Missing, byKind[DependencyKind.LibreOffice].Availability);
        Assert.Equal(DependencyAvailability.Available, byKind[DependencyKind.WindowsOcr].Availability);
        Assert.Contains("tr-TR", byKind[DependencyKind.WindowsOcr].Details);
        Assert.Equal(DependencyAvailability.Available, byKind[DependencyKind.Ocrmypdf].Availability);
        Assert.Equal(DependencyAvailability.Missing, byKind[DependencyKind.FasterWhisper].Availability);
        Assert.Contains(DependencyKind.WhisperRuntime, byKind.Keys);
        Assert.Contains(DependencyKind.WhisperModels, byKind.Keys);
        Assert.Equal(DependencyAvailability.Outdated, byKind[DependencyKind.KconvCli].Availability);
    }

    [Fact]
    public async Task DetectAsync_LiveHostSmokeTest_ReturnsAllDependencyKinds()
    {
        var detector = new DependencyDetector();
        var report = await detector.DetectAsync();

        Assert.Equal(Enum.GetValues<DependencyKind>().Length, report.Items.Count);
        foreach (var kind in Enum.GetValues<DependencyKind>())
        {
            Assert.Contains(report.Items, i => i.Kind == kind);
        }
    }

    private sealed class FakeEnvProbe(
        Dictionary<string, string?> files,
        string pathVar,
        string[] regKeys) : IEnvironmentProbe
    {
        public bool FileExists(string path) => files.ContainsKey(path);
        public string? GetEnvironmentVariable(string name) => name == "PATH" ? pathVar : null;
        public string GetSpecialFolder(Environment.SpecialFolder folder) => folder switch
        {
            Environment.SpecialFolder.ProgramFiles => @"C:\Program Files",
            Environment.SpecialFolder.ProgramFilesX86 => @"C:\Program Files (x86)",
            Environment.SpecialFolder.LocalApplicationData => @"C:\LocalAppData",
            _ => @"C:\"
        };
        public string? GetFileVersion(string path) => files.TryGetValue(path, out var v) ? v : null;
        public bool RegistrySubKeyExists(RegistryHive hive, string subKeyPath) =>
            hive == RegistryHive.ClassesRoot && regKeys.Contains(subKeyPath, StringComparer.OrdinalIgnoreCase);
    }

    private sealed class FakeOcrProbe(IReadOnlyList<OcrLanguageInfo> languages) : IOcrLanguageProbe
    {
        public IReadOnlyList<OcrLanguageInfo> GetInstalledLanguages() => languages;
    }

    private sealed class FakeProcessRunner(string stdout) : IExternalProcessRunner
    {
        public Task<ProcessRunResult> RunAsync(ProcessRunRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProcessRunResult(0, stdout, string.Empty, false, false, TimeSpan.Zero));
    }
}
