using System.Collections.ObjectModel;
using System.Net.Http;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Kerkenez.Converter.App.Services;
using Kerkenez.Converter.Core;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Install;
using Kerkenez.Converter.Core.Tools;

namespace Kerkenez.Converter.App.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private static readonly HttpClient SharedHttpClient = new() { Timeout = TimeSpan.FromMinutes(2) };

    private readonly IToolRegistry _registry;
    private readonly IBatchRunner _batchRunner;
    private readonly IDependencyDetector _dependencyDetector;
    private readonly ICliInstaller _cliInstaller;
    private readonly IClipboardService _clipboard;
    private readonly IDialogService _dialogs;

    private CancellationTokenSource? _activeRunCts;

    public MainWindowViewModel()
        : this(registry: null, batchRunner: null, dependencyDetector: null, cliInstaller: null, clipboard: null, dialogs: null)
    {
    }

    public MainWindowViewModel(
        IToolRegistry? registry,
        IBatchRunner? batchRunner,
        IDependencyDetector? dependencyDetector,
        ICliInstaller? cliInstaller,
        IClipboardService? clipboard,
        IDialogService? dialogs)
    {
        _registry = registry ?? CoreToolRegistration.CreateDefaultRegistry();
        _batchRunner = batchRunner ?? new BatchRunner(_registry);
        _dependencyDetector = dependencyDetector ?? new DependencyDetector();
        _cliInstaller = cliInstaller ?? new GitHubCliInstaller(SharedHttpClient);
        _clipboard = clipboard ?? new WpfClipboardService();
        _dialogs = dialogs ?? new WpfDialogService();

        AppTitle = AppIdentity.AppName;
        VersionDisplay = $"v{AppIdentity.Version}";
        CliInstallPath = _cliInstaller.InstallPath;
        StatusMessage = "Ready — choose a category or drop files to begin.";
        CliInstallStatusText = $"Target: {CliInstallPath}";

        Categories = new ObservableCollection<CategoryNavViewModel>(BuildCategories(_registry));

        // Open Utilities by default since Phase 1 vertical-slice tools live there.
        var initialCategory = Categories.FirstOrDefault(c => c.HasTools) ?? Categories.FirstOrDefault();
        if (initialCategory is not null)
        {
            SelectCategory(initialCategory);
        }
    }

    public string AppTitle { get; }
    public string VersionDisplay { get; }
    public string CliInstallPath { get; }

    public ObservableCollection<CategoryNavViewModel> Categories { get; }
    public ObservableCollection<WorkspaceFileItemViewModel> WorkspaceFiles { get; } = [];
    public ObservableCollection<OptionFieldViewModel> ActiveOptions { get; } = [];
    public ObservableCollection<QueueHistoryEntryViewModel> QueueHistory { get; } = [];
    public ObservableCollection<DependencyItemViewModel> Dependencies { get; } = [];

    [ObservableProperty]
    private bool _isRailExpanded = true;

    [ObservableProperty]
    private CategoryNavViewModel? _selectedCategory;

    [ObservableProperty]
    private ToolCardViewModel? _selectedTool;

    [ObservableProperty]
    private bool _isShowingOverview = true;

    [ObservableProperty]
    private bool _isThumbnailGridView;

    [ObservableProperty]
    private string _textInput = string.Empty;

    [ObservableProperty]
    private string _textOutputPreview = string.Empty;

    [ObservableProperty]
    private string _outputPath = string.Empty;

    [ObservableProperty]
    private bool _overwriteExisting;

    [ObservableProperty]
    private bool _recursiveFolders;

    [ObservableProperty]
    private bool _dryRunMode;

    [ObservableProperty]
    private string _liveCliCommand = AppIdentity.CliName;

    [ObservableProperty]
    private string _validationSummary = string.Empty;

    [ObservableProperty]
    private bool _isRunning;

    [ObservableProperty]
    private double _progressFraction;

    [ObservableProperty]
    private string _progressText = string.Empty;

    [ObservableProperty]
    private string _savingsSummary = string.Empty;

    [ObservableProperty]
    private string _statusMessage;

    [ObservableProperty]
    private bool _isDrawerOpen;

    [ObservableProperty]
    private int _selectedDrawerTabIndex;

    [ObservableProperty]
    private string _ocrLanguagesSummary = "Not scanned yet.";

    [ObservableProperty]
    private string _cliInstallStatusText;

    [ObservableProperty]
    private string _cliInstallButtonText = "Install kconv CLI";

    [ObservableProperty]
    private bool _isCliBusy;

    [ObservableProperty]
    private double _cliDownloadProgress;

    public bool IsFileToolWorkspace => !IsShowingOverview && SelectedTool is not null && !IsTextInputTool;
    public bool IsTextInputTool => !IsShowingOverview && SelectedTool?.Cardinality == ToolCardinality.NoFileInput;
    public bool HasWorkspaceFiles => WorkspaceFiles.Count > 0;
    public bool HasNoWorkspaceFiles => WorkspaceFiles.Count == 0;
    public bool HasValidationErrors => !string.IsNullOrEmpty(ValidationSummary);
    public bool HasQueueHistory => QueueHistory.Count > 0;
    public bool HasSavingsSummary => !string.IsNullOrEmpty(SavingsSummary);
    public string ActiveHeaderTitle => IsShowingOverview
        ? SelectedCategory?.Title ?? AppTitle
        : SelectedTool?.Title ?? AppTitle;
    public string ActiveHeaderDescription => IsShowingOverview
        ? SelectedCategory?.Description ?? "Select a conversion category from the left rail."
        : SelectedTool?.Description ?? string.Empty;
    public string ViewModeToggleLabel => IsThumbnailGridView ? "List View" : "Grid View";

    public string TextInputStats
    {
        get
        {
            var bytes = System.Text.Encoding.UTF8.GetByteCount(TextInput ?? string.Empty);
            return $"{(TextInput ?? string.Empty).Length} chars · {FileMetadataInspector.FormatBytes(bytes)}";
        }
    }

    partial void OnIsShowingOverviewChanged(bool value) => NotifyWorkspaceStateChanged();

    partial void OnSelectedCategoryChanged(CategoryNavViewModel? value) => NotifyWorkspaceStateChanged();

    partial void OnSelectedToolChanged(ToolCardViewModel? value)
    {
        RebuildActiveOptions(value);
        IsThumbnailGridView = value?.Cardinality == ToolCardinality.ManyToOne;
        SavingsSummary = string.Empty;
        TextOutputPreview = string.Empty;
        NotifyWorkspaceStateChanged();
        UpdateLiveCliCommandAndValidation();
    }

    partial void OnIsThumbnailGridViewChanged(bool value) => OnPropertyChanged(nameof(ViewModeToggleLabel));

    partial void OnTextInputChanged(string value)
    {
        OnPropertyChanged(nameof(TextInputStats));
        UpdateLiveCliCommandAndValidation();
    }

    partial void OnOutputPathChanged(string value) => UpdateLiveCliCommandAndValidation();
    partial void OnOverwriteExistingChanged(bool value) => UpdateLiveCliCommandAndValidation();
    partial void OnRecursiveFoldersChanged(bool value) => UpdateLiveCliCommandAndValidation();
    partial void OnDryRunModeChanged(bool value) => UpdateLiveCliCommandAndValidation();
    partial void OnValidationSummaryChanged(string value) => OnPropertyChanged(nameof(HasValidationErrors));
    partial void OnSavingsSummaryChanged(string value) => OnPropertyChanged(nameof(HasSavingsSummary));

    [RelayCommand]
    private void ToggleRail()
    {
        IsRailExpanded = !IsRailExpanded;
    }

    [RelayCommand]
    private void SelectCategory(CategoryNavViewModel? category)
    {
        if (category is null) return;

        foreach (var cat in Categories)
        {
            cat.IsSelected = cat == category;
        }

        category.IsExpanded = !category.IsExpanded || !IsShowingOverview || SelectedCategory != category;
        SelectedCategory = category;
        IsShowingOverview = true;
        StatusMessage = category.HasTools
            ? $"Viewing {category.Title} ({category.Tools.Count} tool(s))."
            : $"{category.Title} tools arrive in upcoming phases.";
    }

    [RelayCommand]
    private void SelectTool(ToolCardViewModel? tool)
    {
        if (tool is null) return;

        var owningCategory = Categories.FirstOrDefault(c => c.Category == tool.Category);
        if (owningCategory is not null)
        {
            foreach (var cat in Categories)
            {
                cat.IsSelected = cat == owningCategory;
            }
            owningCategory.IsExpanded = true;
            SelectedCategory = owningCategory;
        }

        SelectedTool = tool;
        IsShowingOverview = false;
        StatusMessage = $"Selected {tool.Title} ({tool.CardinalityBadge}).";
    }

    [RelayCommand]
    private void ToggleViewMode()
    {
        IsThumbnailGridView = !IsThumbnailGridView;
    }

    [RelayCommand]
    private void AddFiles()
    {
        var extensions = SelectedTool?.Metadata.SupportedExtensions ?? [];
        var picked = _dialogs.PickFiles(extensions);
        if (picked.Count > 0)
        {
            AddPaths(picked);
        }
    }

    [RelayCommand]
    private void AddFolder()
    {
        var folder = _dialogs.PickFolder();
        if (!string.IsNullOrWhiteSpace(folder))
        {
            AddPaths([folder]);
        }
    }

    [RelayCommand]
    private void BrowseOutputFolder()
    {
        var folder = _dialogs.PickFolder(OutputPath);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            OutputPath = folder;
        }
    }

    public int AddPaths(IEnumerable<string> rawPaths)
    {
        ArgumentNullException.ThrowIfNull(rawPaths);

        var extensions = SelectedTool?.Metadata.SupportedExtensions;
        var expanded = InputExpander.Expand(rawPaths, RecursiveFolders, extensions);
        var existing = new HashSet<string>(WorkspaceFiles.Select(f => f.FullPath), StringComparer.OrdinalIgnoreCase);

        var added = 0;
        foreach (var file in expanded.Files)
        {
            if (existing.Add(file))
            {
                var meta = FileMetadataInspector.Inspect(file);
                WorkspaceFiles.Add(new WorkspaceFileItemViewModel(meta, WorkspaceFiles.Count + 1));
                added++;
            }
        }

        ReindexFiles();
        OnPropertyChanged(nameof(HasWorkspaceFiles));
        OnPropertyChanged(nameof(HasNoWorkspaceFiles));
        UpdateLiveCliCommandAndValidation();

        StatusMessage = added > 0
            ? $"Added {added} file(s). Total: {WorkspaceFiles.Count}."
            : expanded.MissingInputs.Count > 0
                ? $"No matching files found ({expanded.MissingInputs.Count} missing input(s))."
                : "No new matching files were added.";

        return added;
    }

    [RelayCommand]
    private void SortNaturally()
    {
        var ordered = WorkspaceFiles
            .OrderBy(f => f.FullPath, NaturalSortComparer.OrdinalIgnoreCase)
            .ToArray();

        WorkspaceFiles.Clear();
        foreach (var item in ordered)
        {
            WorkspaceFiles.Add(item);
        }

        ReindexFiles();
        UpdateLiveCliCommandAndValidation();
        StatusMessage = $"Sorted {WorkspaceFiles.Count} file(s) naturally.";
    }

    [RelayCommand]
    private void ClearFiles()
    {
        WorkspaceFiles.Clear();
        SavingsSummary = string.Empty;
        OnPropertyChanged(nameof(HasWorkspaceFiles));
        OnPropertyChanged(nameof(HasNoWorkspaceFiles));
        UpdateLiveCliCommandAndValidation();
        StatusMessage = "Workspace cleared.";
    }

    [RelayCommand]
    private void RemoveFile(WorkspaceFileItemViewModel? item)
    {
        if (item is null) return;
        WorkspaceFiles.Remove(item);
        ReindexFiles();
        OnPropertyChanged(nameof(HasWorkspaceFiles));
        OnPropertyChanged(nameof(HasNoWorkspaceFiles));
        UpdateLiveCliCommandAndValidation();
    }

    [RelayCommand]
    private void MoveFileUp(WorkspaceFileItemViewModel? item)
    {
        if (item is null) return;
        var index = WorkspaceFiles.IndexOf(item);
        if (index > 0) ReorderFile(index, index - 1);
    }

    [RelayCommand]
    private void MoveFileDown(WorkspaceFileItemViewModel? item)
    {
        if (item is null) return;
        var index = WorkspaceFiles.IndexOf(item);
        if (index >= 0 && index < WorkspaceFiles.Count - 1) ReorderFile(index, index + 1);
    }

    public void ReorderFile(int oldIndex, int newIndex)
    {
        if (oldIndex < 0 || oldIndex >= WorkspaceFiles.Count ||
            newIndex < 0 || newIndex >= WorkspaceFiles.Count ||
            oldIndex == newIndex)
        {
            return;
        }

        WorkspaceFiles.Move(oldIndex, newIndex);
        ReindexFiles();
        UpdateLiveCliCommandAndValidation();
    }

    [RelayCommand]
    private void CopyCli()
    {
        if (string.IsNullOrWhiteSpace(LiveCliCommand)) return;
        try
        {
            _clipboard.SetText(LiveCliCommand);
            StatusMessage = "Copied kconv command to clipboard.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not copy command: {ex.Message}";
        }
    }

    [RelayCommand(CanExecute = nameof(CanRunBatch))]
    private async Task RunBatchAsync()
    {
        if (SelectedTool is null) return;

        UpdateLiveCliCommandAndValidation();
        if (HasValidationErrors)
        {
            StatusMessage = ValidationSummary;
            return;
        }

        if (!IsTextInputTool && WorkspaceFiles.Count == 0)
        {
            StatusMessage = "Add at least one file or folder before running.";
            return;
        }

        IsRunning = true;
        ProgressFraction = 0d;
        ProgressText = "Starting...";
        SavingsSummary = string.Empty;
        RunBatchCommand.NotifyCanExecuteChanged();
        CancelBatchCommand.NotifyCanExecuteChanged();

        foreach (var f in WorkspaceFiles)
        {
            f.LastStatus = BatchItemStatus.Running;
            f.LastMessage = null;
        }

        _activeRunCts = new CancellationTokenSource();
        var progress = new Progress<BatchProgress>(p =>
        {
            ProgressFraction = p.OverallFraction;
            ProgressText = $"{p.CompletedItems}/{p.TotalItems} — {p.CurrentItemLabel}";
        });

        try
        {
            var request = new BatchRequest(
                ToolId: SelectedTool.Id,
                RawInputs: IsTextInputTool ? [] : WorkspaceFiles.Select(f => f.FullPath).ToArray(),
                OutputPath: string.IsNullOrWhiteSpace(OutputPath) ? null : OutputPath,
                Options: CollectOptionValues(),
                Recursive: RecursiveFolders,
                Overwrite: OverwriteExisting,
                DryRun: DryRunMode,
                TextInput: IsTextInputTool ? TextInput : null);

            var result = await _batchRunner.RunAsync(request, progress, _activeRunCts.Token);
            ApplyBatchResultToWorkspace(SelectedTool, result);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Batch cancelled.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Run failed: {ex.Message}";
        }
        finally
        {
            _activeRunCts?.Dispose();
            _activeRunCts = null;
            IsRunning = false;
            RunBatchCommand.NotifyCanExecuteChanged();
            CancelBatchCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanRunBatch() => !IsRunning && SelectedTool is not null && !IsShowingOverview;

    [RelayCommand(CanExecute = nameof(CanCancelBatch))]
    private void CancelBatch()
    {
        _activeRunCts?.Cancel();
        ProgressText = "Cancelling...";
        StatusMessage = "Cancelling active run...";
    }

    private bool CanCancelBatch() => IsRunning;

    [RelayCommand]
    private void ToggleQueueDrawer()
    {
        if (IsDrawerOpen && SelectedDrawerTabIndex == 0)
        {
            IsDrawerOpen = false;
            return;
        }
        SelectedDrawerTabIndex = 0;
        IsDrawerOpen = true;
    }

    [RelayCommand]
    private void ToggleDependenciesDrawer()
    {
        if (IsDrawerOpen && SelectedDrawerTabIndex == 1)
        {
            IsDrawerOpen = false;
            return;
        }
        SelectedDrawerTabIndex = 1;
        IsDrawerOpen = true;
    }

    [RelayCommand]
    private void ClearHistory()
    {
        QueueHistory.Clear();
        OnPropertyChanged(nameof(HasQueueHistory));
        StatusMessage = "Queue history cleared.";
    }

    [RelayCommand]
    private async Task RefreshDependenciesAsync()
    {
        try
        {
            var report = await _dependencyDetector.DetectAsync();
            Dependencies.Clear();
            foreach (var item in report.Items)
            {
                Dependencies.Add(new DependencyItemViewModel(item));
            }

            OcrLanguagesSummary = report.OcrLanguages.Count > 0
                ? $"Windows OCR languages ({report.OcrLanguages.Count}): {string.Join(", ", report.OcrLanguages.Select(l => l.LanguageTag))}"
                : "No Windows OCR language packs detected. Install via Settings → Time & Language → Language & region.";

            var cliDep = report.Items.FirstOrDefault(i => i.Kind == DependencyKind.KconvCli);
            if (cliDep is not null)
            {
                UpdateCliStatusFromDependency(cliDep);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Dependency check failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task InstallOrUpdateCliAsync()
    {
        if (IsCliBusy) return;
        IsCliBusy = true;
        CliDownloadProgress = 0d;
        CliInstallStatusText = "Checking latest GitHub Release for kconv.exe...";

        try
        {
            var progress = new Progress<double>(p => CliDownloadProgress = p);
            var result = await _cliInstaller.InstallOrUpdateAsync(release: null, progress: progress);

            if (result.Succeeded)
            {
                await RefreshDependenciesAsync();
                var verifiedText = result.ChecksumVerified ? " (SHA-256 verified)" : string.Empty;
                CliInstallStatusText = $"Installed kconv v{result.InstalledVersion}{verifiedText} → {result.InstallPath}";
                CliInstallButtonText = "Reinstall kconv CLI";
                StatusMessage = CliInstallStatusText;
            }
            else
            {
                CliInstallStatusText = $"CLI install failed: {result.ErrorMessage}";
                StatusMessage = CliInstallStatusText;
            }
        }
        catch (Exception ex)
        {
            CliInstallStatusText = $"CLI install unavailable: {ex.Message}";
            StatusMessage = CliInstallStatusText;
        }
        finally
        {
            IsCliBusy = false;
        }
    }

    private void UpdateCliStatusFromDependency(DependencyStatus cliDep)
    {
        switch (cliDep.Availability)
        {
            case DependencyAvailability.Available:
                CliInstallButtonText = "Reinstall kconv CLI";
                CliInstallStatusText = $"Installed ({cliDep.Version ?? "present"}) at {cliDep.ResolvedPath}";
                break;
            case DependencyAvailability.Outdated:
                CliInstallButtonText = "Update kconv CLI";
                CliInstallStatusText = cliDep.Details ?? $"Update available for {cliDep.ResolvedPath}";
                break;
            default:
                CliInstallButtonText = "Install kconv CLI";
                CliInstallStatusText = $"Not installed. Target: {CliInstallPath}";
                break;
        }
    }

    private void ApplyBatchResultToWorkspace(ToolCardViewModel tool, BatchResult result)
    {
        ProgressFraction = 1d;
        ProgressText = result.WasCancelled
            ? "Cancelled"
            : $"{result.SucceededCount}/{result.Items.Count} succeeded";

        var byInput = new Dictionary<string, BatchItemResult>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in result.Items)
        {
            foreach (var inp in item.InputPaths)
            {
                byInput[inp] = item;
            }
        }

        if (tool.Cardinality == ToolCardinality.ManyToOne && result.Items.Count > 0)
        {
            var single = result.Items[^1];
            foreach (var f in WorkspaceFiles)
            {
                f.LastStatus = single.Status;
                f.LastOutputPath = single.OutputPaths.FirstOrDefault();
                f.LastMessage = single.ErrorMessage ?? single.Summary;
            }
        }
        else
        {
            foreach (var f in WorkspaceFiles)
            {
                if (byInput.TryGetValue(f.FullPath, out var match))
                {
                    f.LastStatus = match.Status;
                    f.LastOutputPath = match.OutputPaths.FirstOrDefault();
                    f.LastMessage = match.ErrorMessage ?? match.Summary;
                }
            }
        }

        if (tool.Cardinality == ToolCardinality.NoFileInput && result.Items.Count > 0)
        {
            var single = result.Items[0];
            TextOutputPreview = single.Status == BatchItemStatus.Succeeded
                ? single.Summary ?? string.Join(Environment.NewLine, single.OutputPaths)
                : single.ErrorMessage ?? "Failed";
        }

        if (result.TotalInputBytes > 0 && result.TotalOutputBytes > 0)
        {
            SavingsSummary = result.BytesSaved >= 0
                ? $"Input {FileMetadataInspector.FormatBytes(result.TotalInputBytes)} → Output {FileMetadataInspector.FormatBytes(result.TotalOutputBytes)} (saved {FileMetadataInspector.FormatBytes(result.BytesSaved)}, {result.SavingsPercent:0.0}%)"
                : $"Input {FileMetadataInspector.FormatBytes(result.TotalInputBytes)} → Output {FileMetadataInspector.FormatBytes(result.TotalOutputBytes)} (+{FileMetadataInspector.FormatBytes(-result.BytesSaved)})";
        }
        else if (result.DryRun)
        {
            SavingsSummary = "Dry run completed — no files were written.";
        }
        else
        {
            SavingsSummary = string.Empty;
        }

        QueueHistory.Insert(0, new QueueHistoryEntryViewModel(DateTimeOffset.Now, tool.Title, result));
        OnPropertyChanged(nameof(HasQueueHistory));

        StatusMessage = result.WasCancelled
            ? "Batch cancelled."
            : result.FailedCount > 0
                ? $"{tool.Title}: {result.SucceededCount} succeeded, {result.FailedCount} failed."
                : $"{tool.Title}: completed ({result.SucceededCount} item(s)) in {result.TotalDuration.TotalMilliseconds:0} ms.";
    }

    private void RebuildActiveOptions(ToolCardViewModel? tool)
    {
        ActiveOptions.Clear();
        if (tool is null) return;

        foreach (var def in tool.Metadata.Options)
        {
            ActiveOptions.Add(new OptionFieldViewModel(def, UpdateLiveCliCommandAndValidation));
        }
    }

    private ToolOptionValues CollectOptionValues()
    {
        var dict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var opt in ActiveOptions)
        {
            dict[opt.Key] = opt.ToOptionValue();
        }
        return new ToolOptionValues(dict);
    }

    private void UpdateLiveCliCommandAndValidation()
    {
        if (SelectedTool is null)
        {
            LiveCliCommand = AppIdentity.CliName;
            ValidationSummary = string.Empty;
            return;
        }

        var options = CollectOptionValues();
        var errors = ToolOptionValidator.Validate(SelectedTool.Metadata.Options, options);
        ValidationSummary = errors.Count > 0 ? string.Join(" ", errors) : string.Empty;

        var inputs = IsTextInputTool
            ? Array.Empty<string>()
            : WorkspaceFiles.Select(f => f.FullPath).ToArray();

        LiveCliCommand = CliCommandFormatter.FormatCommand(
            SelectedTool.Tool,
            inputs,
            string.IsNullOrWhiteSpace(OutputPath) ? null : OutputPath,
            options,
            recursive: RecursiveFolders,
            overwrite: OverwriteExisting,
            dryRun: DryRunMode);
    }

    private void ReindexFiles()
    {
        for (var i = 0; i < WorkspaceFiles.Count; i++)
        {
            WorkspaceFiles[i].OrderIndex = i + 1;
        }
    }

    private void NotifyWorkspaceStateChanged()
    {
        OnPropertyChanged(nameof(IsFileToolWorkspace));
        OnPropertyChanged(nameof(IsTextInputTool));
        OnPropertyChanged(nameof(ActiveHeaderTitle));
        OnPropertyChanged(nameof(ActiveHeaderDescription));
        RunBatchCommand.NotifyCanExecuteChanged();
        CancelBatchCommand.NotifyCanExecuteChanged();
    }

    private static IReadOnlyList<CategoryNavViewModel> BuildCategories(IToolRegistry registry)
    {
        static CategoryNavViewModel Create(
            IToolRegistry reg,
            ToolCategory category,
            string title,
            string glyph,
            string description)
        {
            var cards = reg.GetByCategory(category).Select(t => new ToolCardViewModel(t));
            return new CategoryNavViewModel(category, title, glyph, description, cards);
        }

        return
        [
            Create(registry, ToolCategory.Images, "Images", "\uE8B9",
                "Convert, compress, resize, sanitize metadata, stitch, and create ICO/favicon packs."),
            Create(registry, ToolCategory.PdfAndDocuments, "PDF & Docs", "\uE8A5",
                "Image to PDF, merge/split/rotate, compress, protect/unlock, themed Markdown to PDF, and Office to PDF."),
            Create(registry, ToolCategory.OcrAndAi, "OCR & AI", "\uE8C1",
                "Local Windows OCR for searchable PDFs/screenshots and Whisper speech-to-text transcription."),
            Create(registry, ToolCategory.VideoAndAudio, "Video & Audio", "\uE714",
                "Target-MB compression, remux, trim, GIF/WebP, audio extraction, subtitles, and loudness normalize."),
            Create(registry, ToolCategory.Utilities, "Utilities", "\uE90F",
                "Local data converters, archives, hashes, Base64 encoding, and offline QR code tools.")
        ];
    }
}
