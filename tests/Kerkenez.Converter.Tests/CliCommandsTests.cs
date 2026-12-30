using System.IO;
using System.Text.Json;
using Kerkenez.Converter.Cli;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Install;
using Kerkenez.Converter.Core.Tools;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class CliCommandsTests : IDisposable
{
    private readonly string _root;

    public CliCommandsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task ListJson_AndCategoryFilter_ReturnsRegisteredToolsWithSchemas()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = await CliHost.InvokeAsync(["list", "--json"], stdout, stderr);
        Assert.Equal(0, exit);
        Assert.Empty(stderr.ToString());

        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(38, doc.RootElement.GetProperty("count").GetInt32());
        }

        stdout.GetStringBuilder().Clear();
        var imagesExit = await CliHost.InvokeAsync(["list", "--category", "images", "--json"], stdout, stderr);
        Assert.Equal(0, imagesExit);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.Equal(6, doc.RootElement.GetProperty("count").GetInt32());
        }

        stdout.GetStringBuilder().Clear();
        var pdfExit = await CliHost.InvokeAsync(["list", "--category", "pdfanddocuments", "--json"], stdout, stderr);
        Assert.Equal(0, pdfExit);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.Equal(9, doc.RootElement.GetProperty("count").GetInt32());
        }

        stdout.GetStringBuilder().Clear();
        var ocrExit = await CliHost.InvokeAsync(["list", "--category", "ocrandai", "--json"], stdout, stderr);
        Assert.Equal(0, ocrExit);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.Equal(3, doc.RootElement.GetProperty("count").GetInt32());
        }

        stdout.GetStringBuilder().Clear();
        var filteredExit = await CliHost.InvokeAsync(["list", "--category", "videoandaudio", "--json"], stdout, stderr);
        Assert.Equal(0, filteredExit);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.Equal(10, doc.RootElement.GetProperty("count").GetInt32());
        }

        stdout.GetStringBuilder().Clear();
        var badExit = await CliHost.InvokeAsync(["list", "--category", "nonexistent", "--json"], stdout, stderr);
        Assert.Equal(2, badExit);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
        }
    }

    [Fact]
    public async Task DepsJson_AndHumanMode_ReportsMockedDependenciesAndOcrLanguages()
    {
        var detector = new StubDetector();
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit = await CliHost.InvokeAsync(["deps", "--json"], stdout, stderr, dependencyDetector: detector);
        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(stdout.ToString());
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(1, doc.RootElement.GetProperty("dependencies").GetArrayLength());
        Assert.Equal("tr-TR", doc.RootElement.GetProperty("ocrLanguages")[0].GetProperty("languageTag").GetString());

        stdout.GetStringBuilder().Clear();
        var humanExit = await CliHost.InvokeAsync(["deps"], stdout, stderr, dependencyDetector: detector);
        Assert.Equal(0, humanExit);
        Assert.Contains("FFmpeg", stdout.ToString());
    }

    [Fact]
    public async Task Base64_VerbNounAndAlias_RoundTripsFileWithJsonOutput()
    {
        var input = Path.Combine(_root, "sample.bin");
        var payload = new byte[] { 1, 2, 3, 4, 5, 42, 99, 250 };
        await File.WriteAllBytesAsync(input, payload);

        var outDir = Path.Combine(_root, "enc");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var encExit = await CliHost.InvokeAsync(
            ["util", "base64", input, "--output", outDir, "--line-wrap", "--json"],
            stdout,
            stderr);

        Assert.Equal(0, encExit);
        string encodedPath;
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            encodedPath = doc.RootElement.GetProperty("items")[0].GetProperty("outputPaths")[0].GetString()!;
        }
        Assert.True(File.Exists(encodedPath));

        stdout.GetStringBuilder().Clear();
        var decDir = Path.Combine(_root, "dec");
        var decExit = await CliHost.InvokeAsync(
            ["base64file", encodedPath, "--mode", "decode", "--output", decDir, "--json"],
            stdout,
            stderr);

        Assert.Equal(0, decExit);
        using var decDoc = JsonDocument.Parse(stdout.ToString());
        var decodedPath = decDoc.RootElement.GetProperty("items")[0].GetProperty("outputPaths")[0].GetString()!;
        Assert.Equal(payload, await File.ReadAllBytesAsync(decodedPath));
    }

    [Fact]
    public async Task ZipPackAndExtract_RecursiveFoldersAndSavings_WorkEndToEnd()
    {
        var srcDir = Path.Combine(_root, "src");
        Directory.CreateDirectory(Path.Combine(srcDir, "nested"));
        await File.WriteAllTextAsync(Path.Combine(srcDir, "a.txt"), new string('A', 2000));
        await File.WriteAllTextAsync(Path.Combine(srcDir, "nested", "b.txt"), new string('B', 2000));

        var zipPath = Path.Combine(_root, "bundle.zip");
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var packExit = await CliHost.InvokeAsync(
            ["util", "zip-pack", srcDir, "--recursive", "--compression", "smallest", "--output", zipPath, "--json"],
            stdout,
            stderr);

        Assert.Equal(0, packExit);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.True(doc.RootElement.GetProperty("bytesSaved").GetInt64() > 0);
        }

        stdout.GetStringBuilder().Clear();
        var extractDir = Path.Combine(_root, "unpacked");
        var extractExit = await CliHost.InvokeAsync(
            ["zipextract", zipPath, "--output", extractDir, "--json"],
            stdout,
            stderr);

        Assert.Equal(0, extractExit);
        using var exDoc = JsonDocument.Parse(stdout.ToString());
        Assert.Equal(2, exDoc.RootElement.GetProperty("items")[0].GetProperty("outputPaths").GetArrayLength());
    }

    [Fact]
    public async Task TextHash_SupportsTextFlagAndPipedStdin()
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit1 = await CliHost.InvokeAsync(["util", "text-hash", "--text", "hello", "--json"], stdout, stderr);
        Assert.Equal(0, exit1);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            var digest = doc.RootElement.GetProperty("items")[0].GetProperty("metadata").GetProperty("digest").GetString();
            Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", digest);
            Assert.Equal(0, doc.RootElement.GetProperty("bytesSaved").GetInt64());
            Assert.Equal(0, doc.RootElement.GetProperty("savingsPercent").GetDouble());
        }

        stdout.GetStringBuilder().Clear();
        using var stdin = new StringReader("hello");
        var exit2 = await CliHost.InvokeAsync(["texthash", "--stdin", "--uppercase", "--json"], stdout, stderr, stdin: stdin);
        Assert.Equal(0, exit2);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            var digest = doc.RootElement.GetProperty("items")[0].GetProperty("metadata").GetProperty("digest").GetString();
            Assert.Equal("2CF24DBA5FB0A30E26E83B2AC5B9E29E1B161E5C1FA7425E73043362938B9824", digest);
        }
    }

    [Fact]
    public async Task DryRunAndInvalidOptions_ReturnExpectedExitCodesAndValidJson()
    {
        var input = Path.Combine(_root, "dry.txt");
        await File.WriteAllTextAsync(input, "dry");
        var outDir = Path.Combine(_root, "dryout");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var dryExit = await CliHost.InvokeAsync(["util", "base64", input, "--output", outDir, "--dry-run", "--json"], stdout, stderr);
        Assert.Equal(0, dryExit);
        Assert.False(Directory.Exists(outDir));
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.True(doc.RootElement.GetProperty("dryRun").GetBoolean());
        }

        stdout.GetStringBuilder().Clear();
        var badExit = await CliHost.InvokeAsync(["texthash", "--text", "x", "--algorithm", "bogus", "--json"], stdout, stderr);
        Assert.Equal(1, badExit);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.False(doc.RootElement.GetProperty("ok").GetBoolean());
            Assert.Equal(1, doc.RootElement.GetProperty("failed").GetInt32());
        }
    }

    [Fact]
    public async Task InstallAliases_IsIdempotent_SupportsDryRunAndRemove_PreservesExistingProfile()
    {
        var profile = Path.Combine(_root, "Microsoft.PowerShell_profile.ps1");
        await File.WriteAllTextAsync(profile, "# existing user line\r\nSet-Alias ll Get-ChildItem\r\n");

        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        // Dry run does not modify file
        var dryExit = await CliHost.InvokeAsync(["install-aliases", "--profile", profile, "--dry-run", "--json"], stdout, stderr);
        Assert.Equal(0, dryExit);
        var afterDry = await File.ReadAllTextAsync(profile);
        Assert.DoesNotContain("kconv aliases", afterDry);

        // Install
        stdout.GetStringBuilder().Clear();
        var installExit = await CliHost.InvokeAsync(["install-aliases", "--profile", profile, "--json"], stdout, stderr);
        Assert.Equal(0, installExit);
        var afterInstall = await File.ReadAllTextAsync(profile);
        Assert.Contains("Set-Alias ll Get-ChildItem", afterInstall);
        Assert.Contains("function base64file { & kconv base64file @args }", afterInstall);
        Assert.Contains("function texthash { & kconv texthash @args }", afterInstall);

        // Re-run is idempotent (exactly one start marker)
        stdout.GetStringBuilder().Clear();
        var updateExit = await CliHost.InvokeAsync(["install-aliases", "--profile", profile, "--json"], stdout, stderr);
        Assert.Equal(0, updateExit);
        var afterUpdate = await File.ReadAllTextAsync(profile);
        Assert.Single(afterUpdate.Split(PowerShellAliasInstaller.StartMarker, StringSplitOptions.None)[1..]);

        // Remove strips only marked block
        stdout.GetStringBuilder().Clear();
        var removeExit = await CliHost.InvokeAsync(["install-aliases", "--profile", profile, "--remove", "--json"], stdout, stderr);
        Assert.Equal(0, removeExit);
        var afterRemove = await File.ReadAllTextAsync(profile);
        Assert.Contains("Set-Alias ll Get-ChildItem", afterRemove);
        Assert.DoesNotContain("kconv aliases", afterRemove);
    }

    [Fact]
    public async Task CustomToolWithThemeOption_AutomaticallyGetsCommandAliasAndThemeFlag()
    {
        var registry = new ToolRegistry().Register(new MockMarkdownPdfTool());
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exit1 = await CliHost.InvokeAsync(["md", "pdf", "--text", "# Title", "--theme", "dark.json", "--json"], stdout, stderr, registry: registry);
        Assert.Equal(0, exit1);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.Equal("dark.json", doc.RootElement.GetProperty("items")[0].GetProperty("metadata").GetProperty("theme").GetString());
        }

        stdout.GetStringBuilder().Clear();
        var exit2 = await CliHost.InvokeAsync(["pdfmymd", "--text", "# Title", "--theme", "sepia", "--json"], stdout, stderr, registry: registry);
        Assert.Equal(0, exit2);
        using (var doc = JsonDocument.Parse(stdout.ToString()))
        {
            Assert.Equal("sepia", doc.RootElement.GetProperty("items")[0].GetProperty("metadata").GetProperty("theme").GetString());
        }
    }

    private sealed class StubDetector : IDependencyDetector
    {
        public Task<DependencyReport> DetectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DependencyReport(
                DateTimeOffset.UtcNow,
                [new DependencyStatus(DependencyKind.Ffmpeg, "FFmpeg", DependencyAvailability.Available, @"C:\ffmpeg\bin\ffmpeg.exe", "7.1")],
                [new OcrLanguageInfo("tr-TR", "Turkish")]));
    }

    private sealed class MockMarkdownPdfTool : IConversionTool
    {
        public ToolMetadata Metadata { get; } = new(
            "md-pdf",
            ToolCategory.PdfAndDocuments,
            ToolCardinality.NoFileInput,
            "Markdown to PDF",
            "Test mock for themed markdown rendering.",
            "md pdf",
            ["pdfmymd"],
            [".md"],
            [new ToolOptionDefinition("theme", "Theme", "Theme name or JSON path", ToolOptionKind.Theme, DefaultValue: "light")]);

        public string ResolveDefaultOutputPath(IReadOnlyList<string> inputPaths, string? outputDirectoryOrFile, ToolOptionValues options) =>
            string.Empty;

        public Task<ConversionResult> ExecuteAsync(
            ConversionRequest request,
            IProgress<ConversionProgress>? progress = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ConversionResult(
                true,
                [],
                request.TextInput?.Length ?? 0,
                0,
                Summary: "Rendered",
                Metadata: new Dictionary<string, string> { ["theme"] = request.Options.GetString("theme", "light")! }));
    }
}
