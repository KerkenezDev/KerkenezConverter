using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Batch;

public enum BatchItemStatus
{
    Pending,
    Running,
    Succeeded,
    Failed,
    Cancelled,
    Skipped
}

public sealed record BatchRequest(
    string ToolId,
    IReadOnlyList<string> RawInputs,
    string? OutputPath = null,
    ToolOptionValues? Options = null,
    bool Recursive = false,
    bool Overwrite = false,
    bool DryRun = false,
    int MaxDegreeOfParallelism = 0,
    string? TextInput = null);

public sealed record BatchItemResult(
    IReadOnlyList<string> InputPaths,
    IReadOnlyList<string> OutputPaths,
    BatchItemStatus Status,
    long InputBytes,
    long OutputBytes,
    TimeSpan Duration,
    string? Summary = null,
    string? ErrorMessage = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

public sealed record BatchProgress(
    int CompletedItems,
    int TotalItems,
    string? CurrentItemLabel,
    double OverallFraction);

public sealed record BatchResult(
    string ToolId,
    IReadOnlyList<BatchItemResult> Items,
    bool WasCancelled,
    bool DryRun,
    string CliCommand,
    TimeSpan TotalDuration)
{
    public int SucceededCount => Items.Count(i => i.Status == BatchItemStatus.Succeeded);
    public int FailedCount => Items.Count(i => i.Status == BatchItemStatus.Failed);
    public int CancelledCount => Items.Count(i => i.Status == BatchItemStatus.Cancelled);
    public long TotalInputBytes => Items.Sum(i => i.InputBytes);
    public long TotalOutputBytes => Items.Sum(i => i.OutputBytes);
    public long BytesSaved => (DryRun || TotalOutputBytes <= 0) ? 0L : TotalInputBytes - TotalOutputBytes;

    public double SavingsPercent =>
        (DryRun || TotalInputBytes <= 0 || TotalOutputBytes <= 0) ? 0d : (BytesSaved / (double)TotalInputBytes) * 100d;
}
