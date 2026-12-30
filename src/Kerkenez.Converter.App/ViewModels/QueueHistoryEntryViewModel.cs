using Kerkenez.Converter.Core.Batch;

namespace Kerkenez.Converter.App.ViewModels;

public sealed class QueueHistoryEntryViewModel
{
    public QueueHistoryEntryViewModel(
        DateTimeOffset timestamp,
        string toolTitle,
        BatchResult result)
    {
        TimestampLocal = timestamp.ToLocalTime().ToString("HH:mm:ss");
        ToolTitle = toolTitle;
        CliCommand = result.CliCommand;
        DurationDisplay = $"{result.TotalDuration.TotalMilliseconds:0} ms";
        Succeeded = !result.WasCancelled && result.FailedCount == 0 && result.SucceededCount > 0;

        StatusSummary = result.WasCancelled
            ? "Cancelled"
            : result.DryRun
                ? "Dry run"
                : result.FailedCount > 0
                    ? $"{result.FailedCount} failed"
                    : "Succeeded";

        ItemCountSummary = $"{result.SucceededCount}/{result.Items.Count} ok";

        SavingsSummary = result.TotalInputBytes > 0 && result.TotalOutputBytes > 0
            ? result.BytesSaved >= 0
                ? $"Saved {FileMetadataInspector.FormatBytes(result.BytesSaved)} ({result.SavingsPercent:0.0}%)"
                : $"+{FileMetadataInspector.FormatBytes(-result.BytesSaved)}"
            : FileMetadataInspector.FormatBytes(result.TotalOutputBytes);

        Details = result.Items.FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.ErrorMessage))?.ErrorMessage
            ?? result.Items.FirstOrDefault(i => !string.IsNullOrWhiteSpace(i.Summary))?.Summary
            ?? string.Empty;
    }

    public string TimestampLocal { get; }
    public string ToolTitle { get; }
    public string StatusSummary { get; }
    public string ItemCountSummary { get; }
    public string SavingsSummary { get; }
    public string DurationDisplay { get; }
    public string CliCommand { get; }
    public string Details { get; }
    public bool Succeeded { get; }
}
