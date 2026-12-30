using System.Globalization;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Tools.Images;

namespace Kerkenez.Converter.Core.Tools.Utilities;

public sealed class DataConvertTool : IConversionTool
{
    public const string ToolId = "data-convert";

    public ToolMetadata Metadata { get; } = new(
        Id: ToolId,
        Category: ToolCategory.Utilities,
        Cardinality: ToolCardinality.OneToOne,
        Title: "Convert Data (CSV / JSON / XLSX / YAML)",
        Description: "Converts structured and tabular files between CSV/TSV, JSON, Excel (.xlsx only), and YAML offline in pure C#.",
        CliCommand: "data convert",
        CliAliases: ["convertdata"],
        SupportedExtensions: [".csv", ".tsv", ".json", ".xlsx", ".yaml", ".yml", ".xls"],
        Options:
        [
            new ToolOptionDefinition("format", "Target format", "Output data format.", ToolOptionKind.Enum, "json", ["csv", "json", "xlsx", "yaml"], Choices:
            [
                new("json", "JSON", Details: "Structured"),
                new("csv", "CSV", Details: "Comma-separated"),
                new("xlsx", "Excel (.xlsx)", Details: "Spreadsheet"),
                new("yaml", "YAML", Details: "Human-readable")
            ]),
            new ToolOptionDefinition("delimiter", "CSV delimiter", "Delimiter for CSV input/output (auto-tab for .tsv).", ToolOptionKind.String, ","),
            new ToolOptionDefinition("sheet", "Excel sheet", "Worksheet name or 1-based index for reading/writing .xlsx.", ToolOptionKind.String),
            new ToolOptionDefinition("pretty", "Pretty JSON", "Indent JSON output for readability.", ToolOptionKind.Boolean, true),
            new ToolOptionDefinition("has-header", "First row is header", "Treat first row as column names for CSV/XLSX.", ToolOptionKind.Boolean, true)
        ]);

    public string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options)
    {
        var input = inputPaths.FirstOrDefault() ?? throw new ArgumentException("Input data file path is required.");
        var format = options.GetString("format", "json")!.ToLowerInvariant();
        return ImageToolHelpers.ResolveSingleFileOutputPath(input, outputDirectoryOrFile, "." + format);
    }

    public Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var inputPath = request.InputPaths[0];
        var inputBytes = new FileInfo(inputPath).Length;
        var format = request.Options.GetString("format", "json")!.ToLowerInvariant();
        var delimiter = request.Options.GetString("delimiter", ",")!;
        var sheet = request.Options.GetString("sheet");
        var pretty = request.Options.GetBool("pretty", true);
        var hasHeader = request.Options.GetBool("has-header", true);

        if (string.Equals(Path.GetExtension(inputPath), ".xls", StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult(new ConversionResult(
                false,
                [],
                inputBytes,
                0,
                ErrorMessage: "Legacy binary .xls is not supported; please re-save as .xlsx first."));
        }

        if (request.DryRun)
        {
            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                0,
                $"Dry run: would convert '{Path.GetFileName(inputPath)}' -> {format.ToUpperInvariant()}."));
        }

        ImageToolHelpers.EnsureParentDirectory(request.OutputPath);
        progress?.Report(new ConversionProgress(0.25, $"Converting to {format.ToUpperInvariant()}..."));

        try
        {
            var recordCount = DataFormatConverter.ConvertFile(
                inputPath, request.OutputPath, format, delimiter, sheet, pretty, hasHeader);

            var outBytes = new FileInfo(request.OutputPath).Length;
            progress?.Report(new ConversionProgress(1d, "Done"));

            return Task.FromResult(new ConversionResult(
                true,
                [request.OutputPath],
                inputBytes,
                outBytes,
                $"Converted '{Path.GetFileName(inputPath)}' -> '{Path.GetFileName(request.OutputPath)}' ({recordCount} record(s)).",
                Metadata: new Dictionary<string, string>
                {
                    ["targetFormat"] = format,
                    ["recordCount"] = recordCount.ToString(CultureInfo.InvariantCulture)
                }));
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException or FormatException or System.Text.Json.JsonException or YamlDotNet.Core.YamlException)
        {
            return Task.FromResult(new ConversionResult(false, [], inputBytes, 0, ErrorMessage: ex.Message));
        }
    }
}
