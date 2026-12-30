using System.IO;
using System.IO.Compression;
using System.Text;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Tools;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class BatchRunnerVerticalSliceTests : IDisposable
{
    private readonly string _root;
    private readonly IToolRegistry _registry;
    private readonly BatchRunner _runner;

    public BatchRunnerVerticalSliceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-batch-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
        _registry = CoreToolRegistration.CreateDefaultRegistry();
        _runner = new BatchRunner(_registry);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task OneToOne_Base64EncodeAndDecodeRoundTrip_AndDryRun()
    {
        var input = Path.Combine(_root, "sample.bin");
        var original = Encoding.UTF8.GetBytes("Kerkenez Converter vertical slice payload 12345");
        await File.WriteAllBytesAsync(input, original);

        var outDir = Path.Combine(_root, "out");
        var dryRun = await _runner.RunAsync(new BatchRequest(
            Base64FileTool.ToolId,
            [input],
            OutputPath: outDir,
            DryRun: true));

        Assert.Equal(1, dryRun.SucceededCount);
        Assert.True(dryRun.DryRun);
        Assert.False(File.Exists(dryRun.Items[0].OutputPaths[0]));

        var encoded = await _runner.RunAsync(new BatchRequest(
            Base64FileTool.ToolId,
            [input],
            OutputPath: outDir,
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["line-wrap"] = true })));

        Assert.Equal(1, encoded.SucceededCount);
        var encodedFile = encoded.Items[0].OutputPaths[0];
        Assert.True(File.Exists(encodedFile));

        var decodedDir = Path.Combine(_root, "decoded");
        var decoded = await _runner.RunAsync(new BatchRequest(
            Base64FileTool.ToolId,
            [encodedFile],
            OutputPath: decodedDir,
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["mode"] = "decode" })));

        Assert.Equal(1, decoded.SucceededCount);
        var restored = await File.ReadAllBytesAsync(decoded.Items[0].OutputPaths[0]);
        Assert.Equal(original, restored);
    }

    [Fact]
    public async Task ManyToOne_ZipPack_HandlesNaturalOrderAndDuplicateLeafNames()
    {
        var dirA = Path.Combine(_root, "a");
        var dirB = Path.Combine(_root, "b");
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        var f1 = Path.Combine(dirA, "note.txt");
        var f2 = Path.Combine(dirB, "note.txt");
        await File.WriteAllTextAsync(f1, new string('A', 2048));
        await File.WriteAllTextAsync(f2, new string('B', 2048));

        var archivePath = Path.Combine(_root, "packed.zip");
        var result = await _runner.RunAsync(new BatchRequest(
            ZipPackTool.ToolId,
            [f1, f2],
            OutputPath: archivePath,
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["compression"] = "smallest" })));

        Assert.Equal(1, result.SucceededCount);
        Assert.True(result.BytesSaved > 0);
        Assert.True(result.SavingsPercent > 50);

        using var zip = ZipFile.OpenRead(archivePath);
        Assert.Equal(2, zip.Entries.Count);
        Assert.Equal(["note.txt", "note (1).txt"], zip.Entries.Select(e => e.Name).ToArray());
    }

    [Fact]
    public async Task OneToMany_ZipExtract_ExtractsValidArchive_AndBlocksZipSlip()
    {
        var validZip = Path.Combine(_root, "valid.zip");
        using (var z = ZipFile.Open(validZip, ZipArchiveMode.Create))
        {
            var e1 = z.CreateEntry("sub/hello.txt");
            using (var w = new StreamWriter(e1.Open())) w.Write("hello");
        }

        var extractDir = Path.Combine(_root, "extracted");
        var ok = await _runner.RunAsync(new BatchRequest(
            ZipExtractTool.ToolId,
            [validZip],
            OutputPath: extractDir));

        Assert.Equal(1, ok.SucceededCount);
        Assert.Single(ok.Items[0].OutputPaths);
        Assert.Equal("hello", await File.ReadAllTextAsync(ok.Items[0].OutputPaths[0]));

        // Craft malicious Zip-Slip archive.
        var evilZip = Path.Combine(_root, "evil.zip");
        using (var z = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var e = z.CreateEntry("../../escaped.txt");
            using (var w = new StreamWriter(e.Open())) w.Write("pwned");
        }

        var blocked = await _runner.RunAsync(new BatchRequest(
            ZipExtractTool.ToolId,
            [evilZip],
            OutputPath: extractDir));

        Assert.Equal(0, blocked.SucceededCount);
        Assert.Equal(1, blocked.FailedCount);
        Assert.Contains("path traversal", blocked.Items[0].ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NoFileInput_TextHash_MatchesKnownSha256Vector_AndWritesOptionalFile()
    {
        var outFile = Path.Combine(_root, "hash.txt");
        var result = await _runner.RunAsync(new BatchRequest(
            TextHashTool.ToolId,
            [],
            OutputPath: outFile,
            TextInput: "hello"));

        Assert.Equal(1, result.SucceededCount);
        var digest = result.Items[0].Metadata!["digest"];
        Assert.Equal("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", digest);
        Assert.Equal(digest, await File.ReadAllTextAsync(outFile));

        var upper = await _runner.RunAsync(new BatchRequest(
            TextHashTool.ToolId,
            [],
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["uppercase"] = true }),
            TextInput: "hello"));

        Assert.Equal("2CF24DBA5FB0A30E26E83B2AC5B9E29E1B161E5C1FA7425E73043362938B9824", upper.Items[0].Metadata!["digest"]);
    }

    [Fact]
    public async Task UnknownToolAndInvalidOptions_ReturnCleanFailures()
    {
        var unknown = await _runner.RunAsync(new BatchRequest("no-such-tool", []));
        Assert.Equal(1, unknown.FailedCount);

        var invalid = await _runner.RunAsync(new BatchRequest(
            TextHashTool.ToolId,
            [],
            Options: new ToolOptionValues(new Dictionary<string, object?> { ["algorithm"] = "bogus" }),
            TextInput: "x"));
        Assert.Equal(1, invalid.FailedCount);
        Assert.Contains("algorithm", invalid.Items[0].ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cancellation_MarksWasCancelled_AndCleansPartialOutput()
    {
        var input = Path.Combine(_root, "c.txt");
        await File.WriteAllTextAsync(input, "content");

        var registry = new ToolRegistry().Register(new SlowCancellingTool());
        var runner = new BatchRunner(registry);
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(80));

        var result = await runner.RunAsync(
            new BatchRequest("slow-cancel", [input], OutputPath: _root),
            cancellationToken: cts.Token);

        Assert.True(result.WasCancelled);
        Assert.Equal(1, result.CancelledCount);
        Assert.False(File.Exists(Path.Combine(_root, "partial.tmp")));
    }

    private sealed class SlowCancellingTool : IConversionTool
    {
        public ToolMetadata Metadata { get; } = new(
            "slow-cancel",
            ToolCategory.Utilities,
            ToolCardinality.OneToOne,
            "Slow Tool",
            "Test tool that writes partial output and waits.",
            "test slow",
            [],
            [],
            []);

        public string ResolveDefaultOutputPath(IReadOnlyList<string> inputPaths, string? outputDirectoryOrFile, ToolOptionValues options) =>
            Path.Combine(outputDirectoryOrFile!, "partial.tmp");

        public async Task<ConversionResult> ExecuteAsync(
            ConversionRequest request,
            IProgress<ConversionProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            await File.WriteAllTextAsync(request.OutputPath, "partial", cancellationToken);
            await Task.Delay(TimeSpan.FromSeconds(10), cancellationToken);
            return new ConversionResult(true, [request.OutputPath], 0, 7);
        }
    }
}
