using System.Globalization;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class PdfPagesTool : IConversionTool
{
    public const string ToolId = "pdf-pages";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.PdfAndDocuments,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Split / Extract / Rotate Pages",
        Description: "Extracts, removes, reorders, rotates, or splits PDF pages using range syntax like 1-3,7.",
        CliCommand: "pdf pages",
        CliAliases: ["splitpdf"],
        SupportedExtensions: [".pdf"],
        Options:
        [
            new ToolOptionDefinition("mode", "Mode", "Extract selected pages, remove them, or split into individual PDFs.", ToolOptionKind.Enum, "extract", ["extract", "remove", "split-each"], Choices:
            [
                new("extract", "Extract Pages", Details: "Keep selected"),
                new("remove", "Remove Pages", Details: "Drop selected"),
                new("split-each", "Split Each Page", Details: "1 PDF per page")
            ]),
            new ToolOptionDefinition("pages", "Page range", "Comma-separated pages/ranges (e.g. 1-3,7 or 3,1,2). Empty = all.", ToolOptionKind.String, "", VisibleWhenOptionKey: "mode", VisibleWhenOptionValue: "extract|remove"),
            new ToolOptionDefinition("rotate", "Rotate (deg)", "Clockwise rotation applied to kept pages.", ToolOptionKind.Enum, "0", ["0", "90", "180", "270"], Choices:
            [
                new("0", "0°", Details: "No rotation"),
                new("90", "90°", Details: "Clockwise"),
                new("180", "180°", Details: "Flip upside down"),
                new("270", "270°", Details: "Counter-clockwise")
            ])
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("PDF file path is required.");
        var mode = options.GetString("mode", "extract")!.ToLowerInvariant();
        if (mode == "split-each")
        {
            var folderName = Path.GetFileNameWithoutExtension(input) + "_pages";
            return string.IsNullOrWhiteSpace(outputDirectoryOrFile)
                ? Path.Combine(Path.GetDirectoryName(input) ?? Environment.CurrentDirectory, folderName)
                : Path.Combine(Path.GetFullPath(outputDirectoryOrFile), folderName);
        }

        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ".pdf", "_pages");
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var mode = request.Options.GetString("mode", "extract")!.ToLowerInvariant();
        var rangeExpr = request.Options.GetString("pages", "");
        var rotateDeg = int.Parse(request.Options.GetString("rotate", "0")!, CultureInfo.InvariantCulture);

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would process pages of '{Path.GetFileName(inputPath)}' (mode={mode})."));
        }

        using var inputDoc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Import);
        var selected = PdfPageRangeParser.Parse(rangeExpr, inputDoc.PageCount);

        if (mode == "split-each")
        {
            var outDir = Path.GetFullPath(request.OutputPath);
            Directory.CreateDirectory(outDir);
            var stem = Path.GetFileNameWithoutExtension(inputPath);
            var outputs = new List<string>(selected.Count);
            long outBytes = 0;

            for (var i = 0; i < selected.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var pageNum = selected[i];
                using var single = new PdfDocument();
                var page = single.AddPage(inputDoc.Pages[pageNum - 1]);
                if (rotateDeg != 0) page.Rotate = (page.Rotate + rotateDeg) % 360;

                var target = Path.Combine(outDir, $"{stem}_page_{pageNum:D3}.pdf");
                single.Save(target);
                outputs.Add(target);
                outBytes += new FileInfo(target).Length;
                progress?.Report(new ConversionProgress((i + 1) / (double)selected.Count, $"Wrote page {pageNum}"));
            }

            return Task.FromResult(new ConversionResult(
                true,
                outputs,
                inputBytes,
                outBytes,
                $"Split {outputs.Count} page(s) into '{outDir}'.",
                Metadata: new Dictionary<string, string>
                {
                    ["pageCount"] = outputs.Count.ToString(CultureInfo.InvariantCulture)
                }));
        }

        using var outputDoc = new PdfDocument();
        IReadOnlyList<int> keptPages = mode == "remove"
            ? Enumerable.Range(1, inputDoc.PageCount).Except(selected).ToArray()
            : selected;

        if (keptPages.Count == 0)
        {
            return Task.FromResult(new ConversionResult(
                false,
                [],
                inputBytes,
                0,
                ErrorMessage: "No pages would remain after applying the selected range."));
        }

        foreach (var pageNum in keptPages)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var page = outputDoc.AddPage(inputDoc.Pages[pageNum - 1]);
            if (rotateDeg != 0) page.Rotate = (page.Rotate + rotateDeg) % 360;
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
        var pageCount = outputDoc.PageCount;
        outputDoc.Save(request.OutputPath);
        var totalOut = new FileInfo(request.OutputPath).Length;

        return Task.FromResult(new ConversionResult(
            true,
            [request.OutputPath],
            inputBytes,
            totalOut,
            $"Saved {pageCount} page(s) -> '{Path.GetFileName(request.OutputPath)}'.",
            Metadata: new Dictionary<string, string>
            {
                ["pageCount"] = pageCount.ToString(CultureInfo.InvariantCulture)
            }));
    }
}
