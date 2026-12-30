using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Tools;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class ToolRegistryAndOptionsTests
{
    [Fact]
    public void DefaultRegistry_ContainsAllFourCardinalities_AndResolvesAliases()
    {
        var registry = CoreToolRegistration.CreateDefaultRegistry();

        Assert.Equal(38, registry.All.Count);
        Assert.Equal(6, registry.GetByCategory(ToolCategory.Images).Count);
        Assert.Equal(9, registry.GetByCategory(ToolCategory.PdfAndDocuments).Count);
        Assert.Equal(3, registry.GetByCategory(ToolCategory.OcrAndAi).Count);
        Assert.Equal(10, registry.GetByCategory(ToolCategory.VideoAndAudio).Count);
        Assert.Equal(10, registry.GetByCategory(ToolCategory.Utilities).Count);

        Assert.Equal(ToolCardinality.OneToOne, registry.GetById(Base64FileTool.ToolId)!.Metadata.Cardinality);
        Assert.Equal(ToolCardinality.ManyToOne, registry.GetById(ZipPackTool.ToolId)!.Metadata.Cardinality);
        Assert.Equal(ToolCardinality.OneToMany, registry.GetById(ZipExtractTool.ToolId)!.Metadata.Cardinality);
        Assert.Equal(ToolCardinality.NoFileInput, registry.GetById(TextHashTool.ToolId)!.Metadata.Cardinality);

        Assert.Equal(ZipPackTool.ToolId, registry.FindByCommandOrAlias("zippack")!.Metadata.Id);
        Assert.Equal(Base64FileTool.ToolId, registry.FindByCommandOrAlias("util base64")!.Metadata.Id);
        Assert.Equal("img-format", registry.FindByCommandOrAlias("changeimageformat")!.Metadata.Id);
        Assert.Equal("img-compress", registry.FindByCommandOrAlias("compressmyimage")!.Metadata.Id);
        Assert.Equal("img-ico", registry.FindByCommandOrAlias("icomypng")!.Metadata.Id);
        Assert.Equal("img-stitch", registry.FindByCommandOrAlias("stitchimages")!.Metadata.Id);
        Assert.Equal("pdf-from-images", registry.FindByCommandOrAlias("imagetopdf")!.Metadata.Id);
        Assert.Equal("pdf-merge", registry.FindByCommandOrAlias("mergepdfs")!.Metadata.Id);
        Assert.Equal("pdf-pages", registry.FindByCommandOrAlias("splitpdf")!.Metadata.Id);
        Assert.Equal("pdf-to-images", registry.FindByCommandOrAlias("pdftoimages")!.Metadata.Id);
        Assert.Equal("pdf-compress", registry.FindByCommandOrAlias("compresspdf")!.Metadata.Id);
        Assert.Equal("pdf-security", registry.FindByCommandOrAlias("protectpdf")!.Metadata.Id);
        Assert.Equal("pdf-security", registry.FindByCommandOrAlias("unlockpdf")!.Metadata.Id);
        Assert.Equal("pdf-watermark", registry.FindByCommandOrAlias("watermarkpdf")!.Metadata.Id);
        Assert.Equal("md-pdf", registry.FindByCommandOrAlias("pdfmymd")!.Metadata.Id);
        Assert.Equal("office-pdf", registry.FindByCommandOrAlias("ppttopdf")!.Metadata.Id);
        Assert.Equal("ocr-image", registry.FindByCommandOrAlias("ocrimg")!.Metadata.Id);
        Assert.Equal("ocr-pdf", registry.FindByCommandOrAlias("ocrpdf")!.Metadata.Id);
        Assert.Equal("ai-transcribe", registry.FindByCommandOrAlias("videototext")!.Metadata.Id);
        Assert.Equal("video-compress", registry.FindByCommandOrAlias("compressmyvideo")!.Metadata.Id);
        Assert.Equal("audio-compress", registry.FindByCommandOrAlias("compressmyaudio")!.Metadata.Id);
        Assert.Equal("video-format", registry.FindByCommandOrAlias("convertvideo")!.Metadata.Id);
        Assert.Equal("video-trim", registry.FindByCommandOrAlias("trimvideo")!.Metadata.Id);
        Assert.Equal("video-gif", registry.FindByCommandOrAlias("videotogif")!.Metadata.Id);
        Assert.Equal("video-audio", registry.FindByCommandOrAlias("mp3myvideo")!.Metadata.Id);
        Assert.Equal("video-subtitles", registry.FindByCommandOrAlias("subtitles")!.Metadata.Id);
        Assert.Equal("audio-format", registry.FindByCommandOrAlias("convertaudio")!.Metadata.Id);
        Assert.Equal("audio-merge", registry.FindByCommandOrAlias("mergeaudio")!.Metadata.Id);
        Assert.Equal("audio-extend", registry.FindByCommandOrAlias("extendmyaudio")!.Metadata.Id);
        Assert.Equal("data-convert", registry.FindByCommandOrAlias("convertdata")!.Metadata.Id);
        Assert.Equal("util-qr", registry.FindByCommandOrAlias("makeqr")!.Metadata.Id);
        Assert.Equal("archive-extract", registry.FindByCommandOrAlias("extractarchive")!.Metadata.Id);
        Assert.Equal("archive-convert", registry.FindByCommandOrAlias("tozip")!.Metadata.Id);
        Assert.Equal("file-hash", registry.FindByCommandOrAlias("filehash")!.Metadata.Id);
        Assert.Equal("base64-text", registry.FindByCommandOrAlias("base64text")!.Metadata.Id);
    }

    [Fact]
    public void Register_RejectsDuplicateIdAndAlias()
    {
        var registry = new ToolRegistry().Register(new Base64FileTool());
        Assert.Throws<ArgumentException>(() => registry.Register(new Base64FileTool()));
    }

    [Fact]
    public void ToolOptionValidator_ChecksRequiredEnumBoundsAndHexColor()
    {
        ToolOptionDefinition[] defs =
        [
            new("name", "Name", "Required name", ToolOptionKind.String, Required: true),
            new("mode", "Mode", "Enum", ToolOptionKind.Enum, DefaultValue: "a", AllowedValues: ["a", "b"]),
            new("quality", "Quality", "Int", ToolOptionKind.Integer, MinValue: 1, MaxValue: 100),
            new("accent", "Accent", "Color", ToolOptionKind.Color)
        ];

        var bad = new ToolOptionValues(new Dictionary<string, object?>
        {
            ["mode"] = "z",
            ["quality"] = 150,
            ["accent"] = "not-a-color"
        });

        var errors = ToolOptionValidator.Validate(defs, bad);
        Assert.Equal(4, errors.Count);

        var good = new ToolOptionValues(new Dictionary<string, object?>
        {
            ["name"] = "ok",
            ["mode"] = "B",
            ["quality"] = 80,
            ["accent"] = "#3B82F6"
        });
        Assert.Empty(ToolOptionValidator.Validate(defs, good));
    }

    [Fact]
    public void CliCommandFormatter_QuotesSpacesAndOmitsDefaultOptions()
    {
        var tool = new Base64FileTool();
        var options = new ToolOptionValues(new Dictionary<string, object?>
        {
            ["mode"] = "encode",   // default, should be omitted
            ["line-wrap"] = true   // non-default, should appear
        });

        var cmd = CliCommandFormatter.FormatCommand(
            tool,
            [@"C:\My Files\hello world.bin"],
            @"C:\Out Dir",
            options,
            recursive: true,
            overwrite: true,
            dryRun: true,
            json: true);

        Assert.Contains("kconv util base64", cmd);
        Assert.Contains("\"C:\\My Files\\hello world.bin\"", cmd);
        Assert.Contains("--output \"C:\\Out Dir\"", cmd);
        Assert.DoesNotContain("--mode", cmd);
        Assert.Contains("--line-wrap", cmd);
        Assert.Contains("--recursive", cmd);
        Assert.Contains("--overwrite", cmd);
        Assert.Contains("--dry-run", cmd);
        Assert.Contains("--json", cmd);
    }
}
