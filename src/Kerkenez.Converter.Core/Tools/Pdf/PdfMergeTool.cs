using System.Globalization;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class PdfMergeTool : IConversionTool
{
    public const string ToolId = "pdf-merge";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.PdfAndDocuments,
        Cardinality: ToolCardinality.ManyToOne,
        Title: "Merge PDFs",
        Description: "Combines multiple ordered PDF documents into a single PDF file.",
        CliCommand: "pdf merge",
        CliAliases: ["mergepdfs"],
        SupportedExtensions: [".pdf"],
        Options: []);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var first = inputPaths.FirstOrDefault() ?? throw new ArgumentException("At least one PDF path is required.");
        if (string.IsNullOrWhiteSpace(outputDirectoryOrFile))
        {
            return Path.Combine(Path.GetDirectoryName(first) ?? Environment.CurrentDirectory, "merged.pdf");
        }

        var trimmed = outputDirectoryOrFile.Trim();
        if (Directory.Exists(trimmed) || trimmed.EndsWith('\\') || trimmed.EndsWith('/') || !Path.HasExtension(trimmed))
        {
            return Path.Combine(Path.GetFullPath(trimmed), "merged.pdf");
        }

        return Path.GetFullPath(trimmed);
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var totalInputBytes = request.InputPaths.Sum(p => File.Exists(p) ? new FileInfo(p).Length : 0L);

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                totalInputBytes,
                0,
                $"Dry run: would merge {request.InputPaths.Count} PDF(s) -> '{Path.GetFileName(request.OutputPath)}'."));
        }

        using var outputDoc = new PdfDocument();
        for (var i = 0; i < request.InputPaths.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var inputDoc = PdfReader.Open(request.InputPaths[i], PdfDocumentOpenMode.Import);
            for (var p = 0; p < inputDoc.PageCount; p++)
            {
                outputDoc.AddPage(inputDoc.Pages[p]);
            }

            progress?.Report(new ConversionProgress(
                (i + 1) / (double)request.InputPaths.Count,
                $"Merged {Path.GetFileName(request.InputPaths[i])}"));
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
        var pageCount = outputDoc.PageCount;
        outputDoc.Save(request.OutputPath);
        var outputBytes = new FileInfo(request.OutputPath).Length;

        return Task.FromResult(new ConversionResult(
            true,
            [request.OutputPath],
            totalInputBytes,
            outputBytes,
            $"Merged {request.InputPaths.Count} PDF(s) into {pageCount} page(s).",
            Metadata: new Dictionary<string, string>
            {
                ["pageCount"] = pageCount.ToString(CultureInfo.InvariantCulture)
            }));
    }
}
