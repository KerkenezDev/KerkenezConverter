using System.Formats.Tar;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Kerkenez.Converter.Cli;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Utilities;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class UtilitiesSuiteToolsTests : IDisposable
{
    private readonly string _root;

    public UtilitiesSuiteToolsTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-util-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            try { Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
        }
    }

    [Fact]
    public async Task DataConvert_FourWayRoundTrip_CsvJsonYamlXlsxCsv()
    {
        var tool = new DataConvertTool();
        var srcCsv = Path.Combine(_root, "people.csv");
        await File.WriteAllTextAsync(srcCsv,
            "name,age,active,note\r\n" +
            "Alice,30,true,\"Hello, world\"\r\n" +
            "Bob,25,false,\"Quoted \"\"text\"\"\"\r\n",
            new UTF8Encoding(false));

        // CSV -> JSON
        var jsonPath = Path.Combine(_root, "people.json");
        var r1 = await tool.ExecuteAsync(new ConversionRequest([srcCsv], jsonPath, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "json" })));
        Assert.True(r1.Succeeded, r1.ErrorMessage);
        var arr = JsonNode.Parse(await File.ReadAllTextAsync(jsonPath))!.AsArray();
        Assert.Equal(2, arr.Count);
        Assert.Equal("Alice", arr[0]!["name"]!.GetValue<string>());
        Assert.Equal(30, arr[0]!["age"]!.GetValue<long>());
        Assert.True(arr[0]!["active"]!.GetValue<bool>());
        Assert.Equal("Hello, world", arr[0]!["note"]!.GetValue<string>());

        // JSON -> YAML
        var yamlPath = Path.Combine(_root, "people.yaml");
        var r2 = await tool.ExecuteAsync(new ConversionRequest([jsonPath], yamlPath, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "yaml" })));
        Assert.True(r2.Succeeded, r2.ErrorMessage);
        Assert.Contains("Alice", await File.ReadAllTextAsync(yamlPath));

        // YAML -> XLSX
        var xlsxPath = Path.Combine(_root, "people.xlsx");
        var r3 = await tool.ExecuteAsync(new ConversionRequest([yamlPath], xlsxPath, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "xlsx", ["sheet"] = "Roster" })));
        Assert.True(r3.Succeeded, r3.ErrorMessage);
        Assert.True(File.Exists(xlsxPath));

        // XLSX -> CSV
        var roundTripCsv = Path.Combine(_root, "roundtrip.csv");
        var r4 = await tool.ExecuteAsync(new ConversionRequest([xlsxPath], roundTripCsv, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "csv", ["sheet"] = "Roster" })));
        Assert.True(r4.Succeeded, r4.ErrorMessage);
        var csvText = await File.ReadAllTextAsync(roundTripCsv);
        Assert.Contains("Alice", csvText);
        Assert.Contains("Bob", csvText);
        Assert.Contains("Hello, world", csvText);
    }

    [Fact]
    public async Task DataConvert_NestedJsonYaml_RoundTripsLosslessly_AndHandlesLegacyXls()
    {
        var tool = new DataConvertTool();
        var nestedJson = Path.Combine(_root, "nested.json");
        await File.WriteAllTextAsync(nestedJson,
            """
            {
              "app": "Kerkenez Converter",
              "version": 1,
              "enabled": true,
              "tags": ["local", "mit"],
              "nested": { "theme": "dark" }
            }
            """);

        var yamlPath = Path.Combine(_root, "nested.yaml");
        var r1 = await tool.ExecuteAsync(new ConversionRequest([nestedJson], yamlPath, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "yaml" })));
        Assert.True(r1.Succeeded, r1.ErrorMessage);

        var backJson = Path.Combine(_root, "back.json");
        var r2 = await tool.ExecuteAsync(new ConversionRequest([yamlPath], backJson, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "json" })));
        Assert.True(r2.Succeeded, r2.ErrorMessage);

        var parsed = JsonNode.Parse(await File.ReadAllTextAsync(backJson))!.AsObject();
        Assert.Equal("Kerkenez Converter", parsed["app"]!.GetValue<string>());
        Assert.Equal(1, parsed["version"]!.GetValue<long>());
        Assert.True(parsed["enabled"]!.GetValue<bool>());
        Assert.Equal("mit", parsed["tags"]!.AsArray()[1]!.GetValue<string>());
        Assert.Equal("dark", parsed["nested"]!["theme"]!.GetValue<string>());

        // Legacy .xls fails cleanly with explicit guidance
        var xlsPath = Path.Combine(_root, "legacy.xls");
        await File.WriteAllBytesAsync(xlsPath, [0xD0, 0xCF, 0x11, 0xE0]);
        var r3 = await tool.ExecuteAsync(new ConversionRequest([xlsPath], Path.Combine(_root, "x.json"), new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "json" })));
        Assert.False(r3.Succeeded);
        Assert.Contains(".xls", r3.ErrorMessage);
    }

    [Fact]
    public async Task DataConvert_MultiSheetSparseXlsx_SelectsByNameAndIndex()
    {
        var xlsxPath = Path.Combine(_root, "multi.xlsx");
        using (var doc = SpreadsheetDocument.Create(xlsxPath, SpreadsheetDocumentType.Workbook))
        {
            var wbPart = doc.AddWorkbookPart();
            wbPart.Workbook = new Workbook();
            var sheets = wbPart.Workbook.AppendChild(new Sheets());

            var ws1 = wbPart.AddNewPart<WorksheetPart>();
            ws1.Worksheet = new Worksheet(new SheetData(new Row(new Cell { CellReference = "A1", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("Skip")) })));
            sheets.AppendChild(new Sheet { Id = wbPart.GetIdOfPart(ws1), SheetId = 1, Name = "First" });

            var ws2 = wbPart.AddNewPart<WorksheetPart>();
            var sd2 = new SheetData(
                new Row(
                    new Cell { CellReference = "A1", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("colA")) },
                    new Cell { CellReference = "C1", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("colC")) }),
                new Row(
                    new Cell { CellReference = "A2", DataType = CellValues.InlineString, InlineString = new InlineString(new Text("valA")) },
                    new Cell { CellReference = "C2", DataType = CellValues.Number, CellValue = new CellValue("42") }));
            ws2.Worksheet = new Worksheet(sd2);
            sheets.AppendChild(new Sheet { Id = wbPart.GetIdOfPart(ws2), SheetId = 2, Name = "Target" });
            wbPart.Workbook.Save();
        }

        var tool = new DataConvertTool();
        var outByName = Path.Combine(_root, "byname.json");
        var r1 = await tool.ExecuteAsync(new ConversionRequest([xlsxPath], outByName, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "json", ["sheet"] = "Target" })));
        Assert.True(r1.Succeeded, r1.ErrorMessage);
        var arr = JsonNode.Parse(await File.ReadAllTextAsync(outByName))!.AsArray();
        Assert.Equal("valA", arr[0]!["colA"]!.GetValue<string>());
        Assert.Equal(42, arr[0]!["colC"]!.GetValue<long>());

        var outByIdx = Path.Combine(_root, "byidx.json");
        var r2 = await tool.ExecuteAsync(new ConversionRequest([xlsxPath], outByIdx, new ToolOptionValues(new Dictionary<string, object?> { ["format"] = "json", ["sheet"] = "2" })));
        Assert.True(r2.Succeeded, r2.ErrorMessage);
    }

    [Fact]
    public async Task QrCodeTool_GeneratesPngSvgWifi_AndWorksViaCli()
    {
        var tool = new QrCodeTool();

        // PNG file output
        var pngPath = Path.Combine(_root, "qr.png");
        var pngRes = await tool.ExecuteAsync(new ConversionRequest([], pngPath, new ToolOptionValues(new Dictionary<string, object?>
        {
            ["format"] = "png",
            ["ecc"] = "H",
            ["foreground"] = "#1E293B",
            ["background"] = "#F8FAFC"
        }), TextInput: "https://kerkenez.dev"));
        Assert.True(pngRes.Succeeded, pngRes.ErrorMessage);
        var bytes = await File.ReadAllBytesAsync(pngPath);
        Assert.True(bytes.Length > 100);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], bytes[..4]);

        // SVG in-memory Wi-Fi payload
        var svgRes = await tool.ExecuteAsync(new ConversionRequest([], string.Empty, new ToolOptionValues(new Dictionary<string, object?>
        {
            ["payload-type"] = "wifi",
            ["format"] = "svg",
            ["wifi-ssid"] = "Home;Net",
            ["wifi-password"] = "secret123",
            ["wifi-auth"] = "WPA"
        })));
        Assert.True(svgRes.Succeeded, svgRes.ErrorMessage);
        Assert.Contains("<svg", svgRes.Metadata!["svg"]);
        Assert.Equal(@"WIFI:T:WPA;S:Home\;Net;P:secret123;H:false;;", svgRes.Metadata["payload"]);

        // CLI alias smoke test
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var exit = await CliHost.InvokeAsync(["makeqr", "--text", "https://kerkenez.dev", "--format", "svg", "--json"], stdout, stderr);
        Assert.Equal(0, exit);
        using var doc = JsonDocument.Parse(stdout.ToString());
        Assert.True(doc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("<svg", doc.RootElement.GetProperty("items")[0].GetProperty("metadata").GetProperty("svg").GetString());
    }

    [Fact]
    public async Task ArchiveExtractAndConvert_HandlesTarGz_AndBlocksZipSlip()
    {
        // Build a real .tar.gz with nested files using .NET TarWriter + GZipStream.
        var tarGzPath = Path.Combine(_root, "bundle.tar.gz");
        await using (var fs = File.Create(tarGzPath))
        await using (var gz = new GZipStream(fs, CompressionLevel.Optimal))
        await using (var tar = new TarWriter(gz, TarEntryFormat.Pax))
        {
            var e1 = new PaxTarEntry(TarEntryType.RegularFile, "readme.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("hello tar"))
            };
            await tar.WriteEntryAsync(e1);

            var e2 = new PaxTarEntry(TarEntryType.RegularFile, "sub/data.txt")
            {
                DataStream = new MemoryStream(Encoding.UTF8.GetBytes("nested content"))
            };
            await tar.WriteEntryAsync(e2);
        }

        // Extract .tar.gz via SharpCompress
        var extractTool = new ArchiveExtractTool();
        var outDir = Path.Combine(_root, "extracted");
        var exRes = await extractTool.ExecuteAsync(new ConversionRequest([tarGzPath], outDir, ToolOptionValues.Empty));
        Assert.True(exRes.Succeeded, exRes.ErrorMessage);
        Assert.Equal("hello tar", await File.ReadAllTextAsync(Path.Combine(outDir, "readme.txt")));
        Assert.Equal("nested content", await File.ReadAllTextAsync(Path.Combine(outDir, "sub", "data.txt")));

        // Convert .tar.gz -> .zip
        var convertTool = new ArchiveConvertTool();
        var zipPath = Path.Combine(_root, "converted.zip");
        var convRes = await convertTool.ExecuteAsync(new ConversionRequest([tarGzPath], zipPath, ToolOptionValues.Empty));
        Assert.True(convRes.Succeeded, convRes.ErrorMessage);
        using (var zip = ZipFile.OpenRead(zipPath))
        {
            Assert.Equal(2, zip.Entries.Count);
            Assert.NotNull(zip.GetEntry("readme.txt"));
            Assert.NotNull(zip.GetEntry("sub/data.txt"));
        }

        // Zip-Slip attack blocked before writing
        var evilZip = Path.Combine(_root, "evil.zip");
        using (var zip = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var bad = zip.CreateEntry("../../escape.txt");
            await using var s = bad.Open();
            await s.WriteAsync(Encoding.UTF8.GetBytes("pwn"));
        }
        var evilOut = Path.Combine(_root, "evil-out");
        var evilRes = await extractTool.ExecuteAsync(new ConversionRequest([evilZip], evilOut, ToolOptionValues.Empty));
        Assert.False(evilRes.Succeeded);
        Assert.Contains("path traversal", evilRes.ErrorMessage, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(_root, "escape.txt")));
    }

    [Fact]
    public async Task FileHashTool_ComputesVerifiesAndWritesChecksumFile()
    {
        var file = Path.Combine(_root, "hello.txt");
        await File.WriteAllTextAsync(file, "hello", new UTF8Encoding(false));
        const string expectedSha256 = "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824";
        const string expectedMd5 = "5d41402abc4b2a76b9719d911017c592";

        var tool = new FileHashTool();
        var sumPath = Path.Combine(_root, "hello.txt.sha256");
        var okRes = await tool.ExecuteAsync(new ConversionRequest([file], sumPath, new ToolOptionValues(new Dictionary<string, object?>
        {
            ["algorithm"] = "sha256",
            ["expected"] = expectedSha256.ToUpperInvariant(),
            ["write-file"] = true
        })));
        Assert.True(okRes.Succeeded, okRes.ErrorMessage);
        Assert.Equal(expectedSha256, okRes.Metadata!["digest"]);
        Assert.Equal("true", okRes.Metadata["verified"]);
        Assert.Contains(expectedSha256, await File.ReadAllTextAsync(sumPath));

        var md5Res = await tool.ExecuteAsync(new ConversionRequest([file], string.Empty, new ToolOptionValues(new Dictionary<string, object?> { ["algorithm"] = "md5" })));
        Assert.True(md5Res.Succeeded);
        Assert.Equal(expectedMd5, md5Res.Metadata!["digest"]);

        var mismatchRes = await tool.ExecuteAsync(new ConversionRequest([file], string.Empty, new ToolOptionValues(new Dictionary<string, object?>
        {
            ["algorithm"] = "sha256",
            ["expected"] = "deadbeef"
        })));
        Assert.False(mismatchRes.Succeeded);
        Assert.Equal("false", mismatchRes.Metadata!["verified"]);
    }

    [Fact]
    public async Task Base64TextTool_StandardAndUrlSafeRoundTrip_AndErrorHandling()
    {
        var tool = new Base64TextTool();
        const string sample = "Kerkenez Converter — Türkçe şğıöüç! ?>";

        var enc = await tool.ExecuteAsync(new ConversionRequest([], string.Empty, new ToolOptionValues(new Dictionary<string, object?> { ["mode"] = "encode", ["url-safe"] = true }), TextInput: sample));
        Assert.True(enc.Succeeded);
        var encoded = enc.Metadata!["result"];
        Assert.DoesNotContain("+", encoded);
        Assert.DoesNotContain("/", encoded);
        Assert.DoesNotContain("=", encoded);

        var dec = await tool.ExecuteAsync(new ConversionRequest([], string.Empty, new ToolOptionValues(new Dictionary<string, object?> { ["mode"] = "decode", ["url-safe"] = true }), TextInput: encoded));
        Assert.True(dec.Succeeded, dec.ErrorMessage);
        Assert.Equal(sample, dec.Metadata!["result"]);

        var bad = await tool.ExecuteAsync(new ConversionRequest([], string.Empty, new ToolOptionValues(new Dictionary<string, object?> { ["mode"] = "decode" }), TextInput: "%%%not-base64%%%"));
        Assert.False(bad.Succeeded);
        Assert.Contains("Invalid Base64", bad.ErrorMessage);
    }
}
