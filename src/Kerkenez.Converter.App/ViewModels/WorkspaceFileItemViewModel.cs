using CommunityToolkit.Mvvm.ComponentModel;
using Kerkenez.Converter.Core.Batch;

namespace Kerkenez.Converter.App.ViewModels;

public sealed partial class WorkspaceFileItemViewModel : ObservableObject
{
    public WorkspaceFileItemViewModel(FileMetadataInfo metadata, int orderIndex = 1)
    {
        Metadata = metadata ?? throw new ArgumentNullException(nameof(metadata));
        _orderIndex = orderIndex;
    }

    public FileMetadataInfo Metadata { get; }
    public string FullPath => Metadata.FullPath;
    public string FileName => Metadata.FileName;
    public string DirectoryPath => Metadata.DirectoryPath;
    public string ExtensionBadge => string.IsNullOrEmpty(Metadata.Extension)
        ? "FILE"
        : Metadata.Extension.TrimStart('.').ToUpperInvariant();
    public string FormattedSize => FileMetadataInspector.FormatBytes(Metadata.SizeBytes);

    public string DimensionsDisplay => (Metadata.PixelWidth, Metadata.PixelHeight) switch
    {
        (not null, not null) => $"{Metadata.PixelWidth}×{Metadata.PixelHeight}",
        _ => "—"
    };

    public bool IsImage => Metadata.Extension is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".tiff";

    [ObservableProperty]
    private int _orderIndex;

    [ObservableProperty]
    private BatchItemStatus _lastStatus = BatchItemStatus.Pending;

    [ObservableProperty]
    private string? _lastOutputPath;

    [ObservableProperty]
    private string? _lastMessage;

    public string StatusText => LastStatus switch
    {
        BatchItemStatus.Pending => "Ready",
        BatchItemStatus.Running => "Running",
        BatchItemStatus.Succeeded => "Done",
        BatchItemStatus.Failed => "Failed",
        BatchItemStatus.Cancelled => "Cancelled",
        BatchItemStatus.Skipped => "Skipped",
        _ => "Ready"
    };

    public string StatusTooltip
    {
        get
        {
            if (string.IsNullOrWhiteSpace(LastOutputPath))
            {
                return LastMessage ?? StatusText;
            }

            return string.IsNullOrWhiteSpace(LastMessage)
                ? $"Output: {LastOutputPath}"
                : $"{LastMessage}{Environment.NewLine}Output: {LastOutputPath}";
        }
    }

    partial void OnLastStatusChanged(BatchItemStatus value)
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(StatusTooltip));
    }

    partial void OnLastOutputPathChanged(string? value) => OnPropertyChanged(nameof(StatusTooltip));
    partial void OnLastMessageChanged(string? value) => OnPropertyChanged(nameof(StatusTooltip));
}
