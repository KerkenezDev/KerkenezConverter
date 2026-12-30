namespace Kerkenez.Converter.Core.Abstractions;

public sealed record ToolMetadata(
    string Id,
    ToolCategory Category,
    ToolCardinality Cardinality,
    string Title,
    string Description,
    string CliCommand,
    IReadOnlyList<string> CliAliases,
    IReadOnlyList<string> SupportedExtensions,
    IReadOnlyList<ToolOptionDefinition> Options,
    IReadOnlyList<string>? RequiredDependencies = null,
    int? MaxDegreeOfParallelism = null);

public interface IConversionTool
{
    ToolMetadata Metadata { get; }

    string ResolveDefaultOutputPath(
        IReadOnlyList<string> inputPaths,
        string? outputDirectoryOrFile,
        ToolOptionValues options);

    Task<ConversionResult> ExecuteAsync(
        ConversionRequest request,
        IProgress<ConversionProgress>? progress = null,
        CancellationToken cancellationToken = default);
}
