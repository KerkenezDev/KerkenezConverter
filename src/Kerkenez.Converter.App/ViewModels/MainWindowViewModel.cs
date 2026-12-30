using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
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
using Kerkenez.Converter.Core.Tools.Ocr;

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
    private CancellationTokenSource? _copyCliResetCts;
    private CancellationTokenSource? _copyResultResetCts;
    private int _lastPrunedFileCount;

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
    private bool _isDragOver;

    [ObservableProperty]
    private string _copyCliButtonText = "Copy";

    [ObservableProperty]
    private string _copyResultButtonText = "Copy";

    [ObservableProperty]
    private string? _lastOutputDirectory;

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
    public string WorkspaceFilesSummary => WorkspaceFiles.Count == 0
        ? string.Empty
        : $"{WorkspaceFiles.Count} {(WorkspaceFiles.Count == 1 ? "file" : "files")} · {FileMetadataInspector.FormatBytes(WorkspaceFiles.Sum(f => f.Metadata.SizeBytes))}";
    public bool HasLastOutputDirectory => !string.IsNullOrWhiteSpace(LastOutputDirectory);
    public bool HasValidationErrors => !string.IsNullOrEmpty(ValidationSummary);
    public bool HasQueueHistory => QueueHistory.Count > 0;
    public string QueueHistoryBadge => QueueHistory.Count > 0 ? QueueHistory.Count.ToString() : string.Empty;
    public bool IsQueueDrawerActive => IsDrawerOpen && SelectedDrawerTabIndex == 0;
    public bool IsDepsDrawerActive => IsDrawerOpen && SelectedDrawerTabIndex == 1;
    public bool HasSavingsSummary => !string.IsNullOrEmpty(SavingsSummary);
    public string BackToCategoryLabel => SelectedCategory is null ? "Back" : $"← {SelectedCategory.Title}";
    public string InspectorSubtitle => IsShowingOverview || SelectedTool is null
        ? "Select a tool to configure"
        : SelectedTool.Title;
    public string ActiveHeaderTitle => IsShowingOverview
        ? SelectedCategory?.Title ?? AppTitle
        : SelectedTool?.Title ?? AppTitle;
    public string ActiveHeaderDescription => IsShowingOverview
        ? SelectedCategory?.Description ?? "Select a conversion category from the left rail."
        : SelectedTool?.Description ?? string.Empty;
    public string ViewModeToggleLabel => IsThumbnailGridView ? "List View" : "Grid View";
    public string OutputPlaceholderText => IsTextInputTool
        ? "Optional — leave blank for preview"
        : "Same folder as input (default)";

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
        PruneIncompatibleWorkspaceFiles(value);
        RebuildActiveOptions(value);
        IsThumbnailGridView = value?.Cardinality == ToolCardinality.ManyToOne;
        SavingsSummary = string.Empty;
        LastOutputDirectory = null;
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
    partial void OnLastOutputDirectoryChanged(string? value) => OnPropertyChanged(nameof(HasLastOutputDirectory));
    partial void OnIsDrawerOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsQueueDrawerActive));
        OnPropertyChanged(nameof(IsDepsDrawerActive));
    }
    partial void OnSelectedDrawerTabIndexChanged(int value)
    {
        OnPropertyChanged(nameof(IsQueueDrawerActive));
        OnPropertyChanged(nameof(IsDepsDrawerActive));
    }

    [RelayCommand]
    private void ToggleRail()
    {
        IsRailExpanded = !IsRailExpanded;
        if (!IsRailExpanded)
        {
            foreach (var cat in Categories)
            {
                cat.IsExpanded = false;
            }
        }
        else if (SelectedCategory is not null)
        {
            SelectedCategory.IsExpanded = true;
        }
    }

    [RelayCommand]
    private void ToggleCategoryExpand(CategoryNavViewModel? category)
    {
        if (category is null) return;
        var willExpand = !category.IsExpanded;
        if (willExpand)
        {
            foreach (var cat in Categories)
            {
                if (cat != category) cat.IsExpanded = false;
            }
        }
        category.IsExpanded = willExpand;
    }

    [RelayCommand]
    private void BackToOverview()
    {
        ClearToolSelection();
        IsShowingOverview = true;
        if (SelectedCategory is not null)
        {
            StatusMessage = $"Viewing {SelectedCategory.Title} ({SelectedCategory.Tools.Count} tool(s)).";
        }
    }

    [RelayCommand]
    private void SelectCategory(CategoryNavViewModel? category)
    {
        if (category is null) return;

        var isSameCategoryOnOverview = IsShowingOverview && SelectedCategory == category;

        foreach (var cat in Categories)
        {
            cat.IsSelected = cat == category;
            if (cat != category)
            {
                cat.IsExpanded = false;
            }
        }

        ClearToolSelection();
        category.IsExpanded = isSameCategoryOnOverview ? !category.IsExpanded : IsRailExpanded;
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
                if (cat != owningCategory) cat.IsExpanded = false;
            }
            owningCategory.IsExpanded = IsRailExpanded;
            SelectedCategory = owningCategory;
        }

        ClearToolSelection();
        tool.IsSelected = true;
        SelectedTool = tool;
        IsShowingOverview = false;
        StatusMessage = _lastPrunedFileCount > 0
            ? $"Selected {tool.Title} ({tool.CardinalityBadge}) — removed {_lastPrunedFileCount} incompatible file(s)."
            : $"Selected {tool.Title} ({tool.CardinalityBadge}).";
    }

    private void ClearToolSelection()
    {
        foreach (var cat in Categories)
        {
            foreach (var t in cat.Tools)
            {
                if (t.IsSelected) t.IsSelected = false;
            }
        }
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
    private void BrowseOptionFile(OptionFieldViewModel? option)
    {
        if (option is null) return;
        var picked = _dialogs.PickFiles([]);
        if (picked.Count > 0)
        {
            option.TextValue = picked[0];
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
        OnPropertyChanged(nameof(WorkspaceFilesSummary));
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
        LastOutputDirectory = null;
        OnPropertyChanged(nameof(HasWorkspaceFiles));
        OnPropertyChanged(nameof(HasNoWorkspaceFiles));
        OnPropertyChanged(nameof(WorkspaceFilesSummary));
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
        OnPropertyChanged(nameof(WorkspaceFilesSummary));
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
            FlashCopyButton(ref _copyCliResetCts, text => CopyCliButtonText = text);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not copy command: {ex.Message}";
        }
    }

    [RelayCommand]
    private void CopyResult()
    {
        if (string.IsNullOrWhiteSpace(TextOutputPreview)) return;
        try
        {
            _clipboard.SetText(TextOutputPreview);
            StatusMessage = "Copied result preview to clipboard.";
            FlashCopyButton(ref _copyResultResetCts, text => CopyResultButtonText = text);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not copy result: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenLastOutputFolder()
    {
        if (string.IsNullOrWhiteSpace(LastOutputDirectory) || !Directory.Exists(LastOutputDirectory))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{LastOutputDirectory}\"")
            {
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open folder: {ex.Message}";
        }
    }

    [RelayCommand]
    private void ToggleOptionGroup(OptionFieldViewModel? headerOption)
    {
        if (headerOption is null || string.IsNullOrWhiteSpace(headerOption.GroupName))
        {
            return;
        }

        var expand = !headerOption.IsGroupExpanded;
        headerOption.IsGroupExpanded = expand;
        foreach (var opt in ActiveOptions)
        {
            if (string.Equals(opt.GroupName, headerOption.GroupName, StringComparison.OrdinalIgnoreCase))
            {
                opt.IsGroupCollapsed = !expand;
            }
        }
    }

    private static void FlashCopyButton(ref CancellationTokenSource? ctsField, Action<string> setter)
    {
        ctsField?.Cancel();
        ctsField?.Dispose();
        var cts = new CancellationTokenSource();
        ctsField = cts;
        setter("Copied ✓");
        _ = ResetCopyButtonAfterDelayAsync(cts.Token, setter);
    }

    private static async Task ResetCopyButtonAfterDelayAsync(CancellationToken token, Action<string> setter)
    {
        try
        {
            await Task.Delay(1500, token);
            setter("Copy");
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer copy action.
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

            if (!result.DryRun &&
                result.SucceededCount > 0 &&
                string.Equals(SelectedTool.Id, TranscribeMediaTool.ToolId, StringComparison.OrdinalIgnoreCase))
            {
                RefreshWhisperOptionStatuses();
                await RefreshDependenciesAsync();
            }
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
        OnPropertyChanged(nameof(QueueHistoryBadge));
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

            RefreshWhisperOptionStatuses();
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

        LastOutputDirectory = null;
        string? firstOut = null;
        if (!result.DryRun && result.SucceededCount > 0)
        {
            firstOut = result.Items
                .SelectMany(i => i.OutputPaths)
                .FirstOrDefault(p => !string.IsNullOrWhiteSpace(p));

            if (!string.IsNullOrWhiteSpace(firstOut))
            {
                var candidateDir = Directory.Exists(firstOut) ? firstOut : Path.GetDirectoryName(firstOut);
                if (!string.IsNullOrWhiteSpace(candidateDir) && Directory.Exists(candidateDir))
                {
                    LastOutputDirectory = candidateDir;
                }
            }
            else if (!string.IsNullOrWhiteSpace(OutputPath) && Directory.Exists(OutputPath))
            {
                LastOutputDirectory = OutputPath;
            }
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
        else if (!string.IsNullOrWhiteSpace(LastOutputDirectory))
        {
            SavingsSummary = !string.IsNullOrWhiteSpace(firstOut) && File.Exists(firstOut)
                ? $"Saved: {Path.GetFileName(firstOut)}"
                : $"Saved to {LastOutputDirectory}";
        }
        else
        {
            SavingsSummary = string.Empty;
        }

        QueueHistory.Insert(0, new QueueHistoryEntryViewModel(DateTimeOffset.Now, tool.Title, result));
        OnPropertyChanged(nameof(HasQueueHistory));
        OnPropertyChanged(nameof(QueueHistoryBadge));

        StatusMessage = result.WasCancelled
            ? "Batch cancelled."
            : result.FailedCount > 0
                ? $"{tool.Title}: {result.SucceededCount} succeeded, {result.FailedCount} failed."
                : $"{tool.Title}: completed ({result.SucceededCount} item(s)) in {result.TotalDuration.TotalMilliseconds:0} ms.";
    }

    private void PruneIncompatibleWorkspaceFiles(ToolCardViewModel? tool)
    {
        _lastPrunedFileCount = 0;
        if (tool is null || tool.Cardinality == ToolCardinality.NoFileInput || WorkspaceFiles.Count == 0)
        {
            return;
        }

        var supported = tool.Metadata.SupportedExtensions;
        if (supported.Count == 0)
        {
            return;
        }

        var allowed = new HashSet<string>(supported, StringComparer.OrdinalIgnoreCase);
        var toRemove = WorkspaceFiles.Where(f => !allowed.Contains(f.Metadata.Extension)).ToList();
        if (toRemove.Count == 0)
        {
            return;
        }

        foreach (var item in toRemove)
        {
            WorkspaceFiles.Remove(item);
        }

        _lastPrunedFileCount = toRemove.Count;
        ReindexFiles();
        OnPropertyChanged(nameof(HasWorkspaceFiles));
        OnPropertyChanged(nameof(HasNoWorkspaceFiles));
        OnPropertyChanged(nameof(WorkspaceFilesSummary));
        StatusMessage = $"Removed {toRemove.Count} incompatible file(s) for {tool.Title}.";
    }

    private void RebuildActiveOptions(ToolCardViewModel? tool)
    {
        ActiveOptions.Clear();
        if (tool is null) return;

        var fields = tool.Metadata.Options
            .Select(def => new OptionFieldViewModel(def, UpdateLiveCliCommandAndValidation))
            .ToList();

        // Mark contiguous named groups (e.g. Markdown to PDF "Colors") so they render as clean collapsible sections.
        for (var i = 0; i < fields.Count; )
        {
            var groupName = fields[i].GroupName;
            if (string.IsNullOrWhiteSpace(groupName))
            {
                i++;
                continue;
            }

            var end = i + 1;
            while (end < fields.Count && string.Equals(fields[end].GroupName, groupName, StringComparison.OrdinalIgnoreCase))
            {
                end++;
            }

            var count = end - i;
            var startCollapsed = string.Equals(groupName, "Colors", StringComparison.OrdinalIgnoreCase);
            fields[i].IsGroupHeaderStart = true;
            fields[i].GroupHeaderTitle = string.Equals(groupName, "Colors", StringComparison.OrdinalIgnoreCase)
                ? $"Custom Colors ({count})"
                : $"{groupName} ({count})";
            fields[i].IsGroupExpanded = !startCollapsed;

            for (var j = i; j < end; j++)
            {
                fields[j].IsGroupCollapsed = startCollapsed;
            }

            i = end;
        }

        foreach (var field in fields)
        {
            ActiveOptions.Add(field);
        }

        RefreshWhisperOptionStatuses();
        UpdateOptionVisibility();
    }

    private void RefreshWhisperOptionStatuses()
    {
        if (SelectedTool is null ||
            !string.Equals(SelectedTool.Id, TranscribeMediaTool.ToolId, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var modelOption = ActiveOptions.FirstOrDefault(o => string.Equals(o.Key, "model", StringComparison.OrdinalIgnoreCase));
        var runtimeOption = ActiveOptions.FirstOrDefault(o => string.Equals(o.Key, "runtime", StringComparison.OrdinalIgnoreCase));
        if (modelOption is null && runtimeOption is null)
        {
            return;
        }

        var manager = new WhisperRuntimeManager();
        modelOption?.UpdateChoices(manager.BuildModelChoices());
        runtimeOption?.UpdateChoices(manager.BuildRuntimeChoices());
    }

    private void UpdateOptionVisibility()
    {
        if (ActiveOptions.Count == 0) return;

        var lookup = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var opt in ActiveOptions)
        {
            lookup[opt.Key] = opt.TextValue ?? string.Empty;
        }

        foreach (var opt in ActiveOptions)
        {
            if (string.IsNullOrWhiteSpace(opt.VisibleWhenOptionKey))
            {
                opt.IsConditionMet = true;
                continue;
            }

            if (!lookup.TryGetValue(opt.VisibleWhenOptionKey, out var actual))
            {
                opt.IsConditionMet = true;
                continue;
            }

            var expectedTokens = (opt.VisibleWhenOptionValue ?? string.Empty)
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            opt.IsConditionMet = expectedTokens.Length == 0 ||
                expectedTokens.Contains(actual.Trim(), StringComparer.OrdinalIgnoreCase);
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

        UpdateOptionVisibility();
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
        OnPropertyChanged(nameof(BackToCategoryLabel));
        OnPropertyChanged(nameof(InspectorSubtitle));
        OnPropertyChanged(nameof(OutputPlaceholderText));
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
