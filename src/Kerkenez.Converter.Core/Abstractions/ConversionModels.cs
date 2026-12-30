namespace Kerkenez.Converter.Core.Abstractions;

public sealed record ConversionProgress
{
    public ConversionProgress(double fraction, string? message = null)
    {
        Fraction = Math.Clamp(double.IsNaN(fraction) ? 0d : fraction, 0d, 1d);
        Message = message;
    }

    public double Fraction { get; }
    public string? Message { get; }
}

public sealed record ConversionRequest(
    IReadOnlyList<string> InputPaths,
    string OutputPath,
    ToolOptionValues Options,
    bool Overwrite = false,
    bool DryRun = false,
    string? TextInput = null);

public sealed record ConversionResult(
    bool Succeeded,
    IReadOnlyList<string> OutputPaths,
    long InputBytes,
    long OutputBytes,
    string? Summary = null,
    string? ErrorMessage = null,
    IReadOnlyDictionary<string, string>? Metadata = null);
