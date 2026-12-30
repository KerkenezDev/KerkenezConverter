using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class PdfSecurityTool : IConversionTool
{
    public const string ToolId = "pdf-security";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.PdfAndDocuments,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Protect / Unlock PDF",
        Description: "Password-protects a PDF with permission flags or removes password encryption when the password is known.",
        CliCommand: "pdf security",
        CliAliases: ["protectpdf", "unlockpdf"],
        SupportedExtensions: [".pdf"],
        Options:
        [
            new ToolOptionDefinition("action", "Action", "Encrypt (protect) or decrypt (unlock).", ToolOptionKind.Enum, "protect", ["protect", "unlock"], Choices:
            [
                new("protect", "Protect", Details: "Encrypt PDF"),
                new("unlock", "Unlock", Details: "Remove password")
            ]),
            new ToolOptionDefinition("user-password", "User password", "Password required to open (or unlock) the PDF.", ToolOptionKind.String, ""),
            new ToolOptionDefinition("owner-password", "Owner password", "Optional owner/permissions password.", ToolOptionKind.String, "", VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "protect"),
            new ToolOptionDefinition("allow-print", "Allow printing", "Permit printing when protecting.", ToolOptionKind.Boolean, true, VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "protect"),
            new ToolOptionDefinition("allow-copy", "Allow copy/extract", "Permit text/image copying when protecting.", ToolOptionKind.Boolean, false, VisibleWhenOptionKey: "action", VisibleWhenOptionValue: "protect")
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("PDF file path is required.");
        var action = options.GetString("action", "protect")!.ToLowerInvariant();
        var suffix = action == "unlock" ? "_unlocked" : "_protected";
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ".pdf", suffix);
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var action = request.Options.GetString("action", "protect")!.ToLowerInvariant();
        var userPwd = request.Options.GetString("user-password", "") ?? string.Empty;
        var ownerPwd = request.Options.GetString("owner-password", "") ?? string.Empty;
        var allowPrint = request.Options.GetBool("allow-print", true);
        var allowCopy = request.Options.GetBool("allow-copy", false);

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would {action} '{Path.GetFileName(inputPath)}'."));
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);

        if (action == "protect")
        {
            if (string.IsNullOrEmpty(userPwd) && string.IsNullOrEmpty(ownerPwd))
            {
                return Task.FromResult(new ConversionResult(
                    false,
                    [],
                    inputBytes,
                    0,
                    ErrorMessage: "Provide a user password and/or owner password when protecting a PDF."));
            }

            using var doc = PdfReader.Open(inputPath, PdfDocumentOpenMode.Modify);
            var security = doc.SecuritySettings;
            if (!string.IsNullOrEmpty(userPwd)) security.UserPassword = userPwd;
            security.OwnerPassword = string.IsNullOrEmpty(ownerPwd) ? userPwd : ownerPwd;
            security.PermitPrint = allowPrint;
            security.PermitFullQualityPrint = allowPrint;
            security.PermitExtractContent = allowCopy;

            var pageCount = doc.PageCount;
            doc.Save(request.OutputPath);
            var outBytes = new FileInfo(request.OutputPath).Length;
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                outBytes,
                $"Protected '{Path.GetFileName(request.OutputPath)}' ({pageCount} page(s))."));
        }

        try
        {
            var password = !string.IsNullOrEmpty(userPwd) ? userPwd : ownerPwd;
            using var src = PdfReader.Open(inputPath, password, PdfDocumentOpenMode.Import);
            using var dst = new PdfDocument();
            for (var i = 0; i < src.PageCount; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                dst.AddPage(src.Pages[i]);
            }

            var pageCount = dst.PageCount;
            dst.Save(request.OutputPath);
            var outBytes = new FileInfo(request.OutputPath).Length;
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                outBytes,
                $"Unlocked '{Path.GetFileName(request.OutputPath)}' ({pageCount} page(s))."));
        }
        catch (Exception ex)
        {
            return Task.FromResult(new ConversionResult(
                false,
                [],
                inputBytes,
                0,
                ErrorMessage: $"Could not unlock PDF (check password or AES-256 encryption compatibility): {ex.Message}"));
        }
    }
}
