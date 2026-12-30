using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Execution;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Pdf;

public sealed class OfficeToPdfTool : IConversionTool
{
    public const string ToolId = "office-pdf";

    private readonly IExternalProcessRunner _processRunner;
    private readonly IStaComRunner _staComRunner;
    private readonly Func<string?> _libreOfficePathResolver;
    private readonly Func<string, bool> _progIdExists;

    public OfficeToPdfTool()
        : this(new ExternalProcessRunner(), new StaComRunner(), null, null)
    {
    }

    public OfficeToPdfTool(
        IExternalProcessRunner processRunner,
        IStaComRunner staComRunner,
        Func<string?>? libreOfficePathResolver = null,
        Func<string, bool>? progIdExists = null)
    {
        _processRunner = processRunner ?? throw new ArgumentNullException(nameof(processRunner));
        _staComRunner = staComRunner ?? throw new ArgumentNullException(nameof(staComRunner));
        _libreOfficePathResolver = libreOfficePathResolver ?? ResolveLibreOfficePath;
        _progIdExists = progIdExists ?? (progId => OperatingSystem.IsWindows() && Type.GetTypeFromProgID(progId) is not null);
    }

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.PdfAndDocuments,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Office to PDF",
        Description: "Converts PowerPoint (.pptx), Word (.docx), and Excel (.xlsx) files to PDF via Office COM or LibreOffice.",
        CliCommand: "office pdf",
        CliAliases: ["ppttopdf"],
        SupportedExtensions: [".pptx", ".ppt", ".docx", ".doc", ".xlsx", ".xls"],
        Options:
        [
            new ToolOptionDefinition("engine", "Engine", "Prefer Office COM, LibreOffice, or auto-detect.", ToolOptionKind.Enum, "auto", ["auto", "office-com", "libreoffice"], Choices:
            [
                new("auto", "Auto", Details: "Best available"),
                new("office-com", "Microsoft Office", Details: "COM automation"),
                new("libreoffice", "LibreOffice", Details: "Headless CLI")
            ]),
            new ToolOptionDefinition("timeout-sec", "Timeout (sec)", "Hard timeout for Office COM / LibreOffice conversion.", ToolOptionKind.Integer, 120, MinValue: 10, MaxValue: 600)
        ],
        RequiredDependencies: ["Microsoft Office COM or LibreOffice"]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Office document path is required.");
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, ".pdf");
    }

    public async Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var engine = request.Options.GetString("engine", "auto")!.ToLowerInvariant();
        var timeout = TimeSpan.FromSeconds(Math.Clamp(request.Options.GetInt("timeout-sec", 120), 10, 600));
        var ext = Path.GetExtension(inputPath).ToLowerInvariant();

        if (request.DryRun)
        {
            return new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would convert '{Path.GetFileName(inputPath)}' to PDF (engine={engine}).");
        }

        var progId = ext switch
        {
            ".pptx" or ".ppt" => "PowerPoint.Application",
            ".docx" or ".doc" => "Word.Application",
            ".xlsx" or ".xls" => "Excel.Application",
            _ => throw new NotSupportedException($"Unsupported Office extension '{ext}'.")
        };

        var useCom = engine == "office-com" || (engine == "auto" && _progIdExists(progId));
        if (useCom)
        {
            if (!_progIdExists(progId))
            {
                return new ConversionResult(
                    false,
                    [],
                    inputBytes,
                    0,
                    ErrorMessage: $"Microsoft Office COM ProgID '{progId}' is not registered on this machine.");
            }

            ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
            progress?.Report(new ConversionProgress(0.3, $"Converting via {progId}..."));

            await _staComRunner.RunAsync(
                ct =>
                {
                    ct.ThrowIfCancellationRequested();
                    ConvertViaLateBoundCom(progId, inputPath, request.OutputPath);
                    return true;
                },
                timeout,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var outBytes = File.Exists(request.OutputPath) ? new FileInfo(request.OutputPath).Length : 0L;
            return new ConversionResult(
                outBytes > 0,
                outBytes > 0 ? [request.OutputPath] : [],
                inputBytes,
                outBytes,
                outBytes > 0 ? $"Converted '{Path.GetFileName(inputPath)}' via Office COM." : null,
                outBytes > 0 ? null : "Office COM finished without producing a PDF file.");
        }

        var soffice = _libreOfficePathResolver();
        if (string.IsNullOrWhiteSpace(soffice))
        {
            return new ConversionResult(
                false,
                [],
                inputBytes,
                0,
                ErrorMessage: $"Neither '{progId}' (Microsoft Office) nor LibreOffice (soffice.exe) was found on this machine.");
        }

        var outDir = Path.GetDirectoryName(Path.GetFullPath(request.OutputPath)) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(outDir);
        progress?.Report(new ConversionProgress(0.3, "Converting via LibreOffice headless..."));

        var proc = await _processRunner.RunAsync(
            new ProcessRunRequest(
                soffice,
                ["--headless", "--convert-to", "pdf", "--outdir", outDir, inputPath],
                Timeout: timeout),
            cancellationToken).ConfigureAwait(false);

        if (proc.TimedOut)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "LibreOffice timed out during conversion.");
        }

        if (proc.ExitCode != 0)
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: proc.StandardError.Trim());
        }

        var producedPath = Path.Combine(outDir, Path.GetFileNameWithoutExtension(inputPath) + ".pdf");
        if (!string.Equals(producedPath, Path.GetFullPath(request.OutputPath), StringComparison.OrdinalIgnoreCase) &&
            File.Exists(producedPath))
        {
            File.Move(producedPath, request.OutputPath, overwrite: request.Overwrite);
        }

        if (!File.Exists(request.OutputPath))
        {
            return new ConversionResult(false, [], inputBytes, 0, ErrorMessage: "LibreOffice exited successfully but PDF output was not found.");
        }

        return new ConversionResult(
            true,
            [request.OutputPath],
            inputBytes,
            new FileInfo(request.OutputPath).Length,
            $"Converted '{Path.GetFileName(inputPath)}' via LibreOffice.");
    }

    private static void ConvertViaLateBoundCom(string progId, string inputPath, string outputPath)
    {
        object? app = null;
        object? docs = null;
        object? doc = null;

        try
        {
            var comType = Type.GetTypeFromProgID(progId, throwOnError: true)!;
            app = Activator.CreateInstance(comType)!;
            dynamic dApp = app;

            if (progId == "PowerPoint.Application")
            {
                docs = dApp.Presentations;
                doc = ((dynamic)docs).Open(inputPath, -1, 0, 0); // ReadOnly, Untitled=false, WithWindow=false
                ((dynamic)doc).SaveAs(outputPath, 32);           // ppSaveAsPDF = 32
                ((dynamic)doc).Close();
                dApp.Quit();
            }
            else if (progId == "Word.Application")
            {
                dApp.Visible = false;
                docs = dApp.Documents;
                doc = ((dynamic)docs).Open(inputPath, ReadOnly: true);
                ((dynamic)doc).ExportAsFixedFormat(outputPath, 17); // wdExportFormatPDF = 17
                ((dynamic)doc).Close(SaveChanges: false);
                dApp.Quit();
            }
            else if (progId == "Excel.Application")
            {
                dApp.Visible = false;
                dApp.DisplayAlerts = false;
                docs = dApp.Workbooks;
                doc = ((dynamic)docs).Open(inputPath, ReadOnly: true);
                ((dynamic)doc).ExportAsFixedFormat(0, outputPath); // xlTypePDF = 0
                ((dynamic)doc).Close(SaveChanges: false);
                dApp.Quit();
            }
        }
        finally
        {
            ComCleanup.SafeFinalRelease(doc);
            ComCleanup.SafeFinalRelease(docs);
            ComCleanup.SafeFinalRelease(app);
        }
    }

    private static string? ResolveLibreOfficePath()
    {
        var report = new DependencyDetector().DetectAsync().GetAwaiter().GetResult();
        return report.Items.FirstOrDefault(i => i.Kind == DependencyKind.LibreOffice)?.ResolvedPath;
    }
}
