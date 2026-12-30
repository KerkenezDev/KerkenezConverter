using System.IO;
using Kerkenez.Converter.App.Services;
using Kerkenez.Converter.App.ViewModels;
using Kerkenez.Converter.Core;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Install;
using Kerkenez.Converter.Core.Tools;
using Xunit;

namespace Kerkenez.Converter.Tests;

public sealed class MainWindowViewModelTests : IDisposable
{
    private readonly string _root;

    public MainWindowViewModelTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "kconv-vm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public void Properties_MatchAppIdentity()
    {
        var vm = new MainWindowViewModel();

        Assert.Equal(AppIdentity.AppName, vm.AppTitle);
        Assert.Equal($"v{AppIdentity.Version}", vm.VersionDisplay);
        Assert.Equal(AppIdentity.GetDefaultCliInstallPath(), vm.CliInstallPath);
        Assert.False(string.IsNullOrWhiteSpace(vm.StatusMessage));
    }

    [Fact]
    public void NavigationAndRailToggle_WorkAcrossCategoriesAndTools()
    {
        var vm = CreateVm(out _, out _, out _);

        Assert.Equal(5, vm.Categories.Count);
        Assert.True(vm.IsRailExpanded);
        vm.ToggleRailCommand.Execute(null);
        Assert.False(vm.IsRailExpanded);

        var utilities = vm.Categories.Single(c => c.Category == ToolCategory.Utilities);
        vm.SelectCategoryCommand.Execute(utilities);
        Assert.True(vm.IsShowingOverview);

        var zipPack = utilities.Tools.Single(t => t.Id == ZipPackTool.ToolId);
        vm.SelectToolCommand.Execute(zipPack);
        Assert.False(vm.IsShowingOverview);
        Assert.True(vm.IsThumbnailGridView); // Auto-enabled for ManyToOne
        Assert.True(vm.IsFileToolWorkspace);
        Assert.False(vm.IsTextInputTool);
        Assert.Single(vm.ActiveOptions);

        var textHash = utilities.Tools.Single(t => t.Id == TextHashTool.ToolId);
        vm.SelectToolCommand.Execute(textHash);
        Assert.True(vm.IsTextInputTool);
        Assert.False(vm.IsFileToolWorkspace);
    }

    [Fact]
    public void AddPathsReorderAndCopyCli_UpdateStateAndClipboard()
    {
        var vm = CreateVm(out var clipboard, out _, out _);
        var utilities = vm.Categories.Single(c => c.Category == ToolCategory.Utilities);
        var base64 = utilities.Tools.Single(t => t.Id == Base64FileTool.ToolId);
        vm.SelectToolCommand.Execute(base64);

        var f1 = Path.Combine(_root, "page10.txt");
        var f2 = Path.Combine(_root, "page2.txt");
        File.WriteAllText(f1, "ten");
        File.WriteAllText(f2, "two");

        var added = vm.AddPaths([f1, f2, f1]); // duplicate ignored
        Assert.Equal(2, added);
        Assert.Equal("page2.txt", vm.WorkspaceFiles[0].FileName);
        Assert.Equal("page10.txt", vm.WorkspaceFiles[1].FileName);

        vm.MoveFileDownCommand.Execute(vm.WorkspaceFiles[0]);
        Assert.Equal("page10.txt", vm.WorkspaceFiles[0].FileName);
        Assert.Equal(1, vm.WorkspaceFiles[0].OrderIndex);
        Assert.Equal(2, vm.WorkspaceFiles[1].OrderIndex);

        vm.SortNaturallyCommand.Execute(null);
        Assert.Equal("page2.txt", vm.WorkspaceFiles[0].FileName);

        vm.ActiveOptions.Single(o => o.Key == "line-wrap").BoolValue = true;
        vm.OutputPath = _root;
        vm.DryRunMode = true;

        Assert.Contains("kconv util base64", vm.LiveCliCommand);
        Assert.Contains("--line-wrap", vm.LiveCliCommand);
        Assert.Contains("--dry-run", vm.LiveCliCommand);

        vm.CopyCliCommand.Execute(null);
        Assert.Equal(vm.LiveCliCommand, clipboard.LastText);

        vm.RemoveFileCommand.Execute(vm.WorkspaceFiles[0]);
        Assert.Single(vm.WorkspaceFiles);

        vm.ClearFilesCommand.Execute(null);
        Assert.Empty(vm.WorkspaceFiles);
    }

    [Fact]
    public async Task RunBatchCommand_ExecutesFileAndTextTools_AndRecordsHistory()
    {
        var vm = CreateVm(out _, out _, out _);
        var utilities = vm.Categories.Single(c => c.Category == ToolCategory.Utilities);

        // OneToOne file run
        var base64 = utilities.Tools.Single(t => t.Id == Base64FileTool.ToolId);
        vm.SelectToolCommand.Execute(base64);
        var input = Path.Combine(_root, "data.txt");
        await File.WriteAllTextAsync(input, "hello world");
        vm.AddPaths([input]);
        vm.OutputPath = Path.Combine(_root, "out");

        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.Single(vm.QueueHistory);
        Assert.True(vm.QueueHistory[0].Succeeded);
        Assert.Equal("Done", vm.WorkspaceFiles[0].StatusText);
        Assert.True(vm.HasSavingsSummary);

        // NoFileInput text run
        var textHash = utilities.Tools.Single(t => t.Id == TextHashTool.ToolId);
        vm.SelectToolCommand.Execute(textHash);
        vm.OutputPath = string.Empty;
        vm.TextInput = "hello";

        await vm.RunBatchCommand.ExecuteAsync(null);
        Assert.Equal(2, vm.QueueHistory.Count);
        Assert.Contains("2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824", vm.TextOutputPreview);

        vm.ClearHistoryCommand.Execute(null);
        Assert.Empty(vm.QueueHistory);
    }

    [Fact]
    public async Task RefreshDependenciesAndInstallCli_HandleSuccessAndFailure()
    {
        var vm = CreateVm(out _, out var detector, out var installer);

        await vm.RefreshDependenciesCommand.ExecuteAsync(null);
        Assert.Single(vm.Dependencies);
        Assert.Contains("tr-TR", vm.OcrLanguagesSummary);
        Assert.Equal("Update kconv CLI", vm.CliInstallButtonText);

        installer.NextResult = new CliInstallResult(true, vm.CliInstallPath, "0.2.0", true);
        detector.CliAvailability = DependencyAvailability.Available;
        detector.CliVersion = "0.2.0";

        await vm.InstallOrUpdateCliCommand.ExecuteAsync(null);
        Assert.Contains("SHA-256 verified", vm.CliInstallStatusText);
        Assert.Equal("Reinstall kconv CLI", vm.CliInstallButtonText);

        installer.NextResult = new CliInstallResult(false, vm.CliInstallPath, "0.3.0", false, "Release not found (404).");
        await vm.InstallOrUpdateCliCommand.ExecuteAsync(null);
        Assert.Contains("Release not found", vm.CliInstallStatusText);
    }

    [Fact]
    public void SwitchingTools_PrunesIncompatibleFiles_AndKeepsCompatibleOnes()
    {
        var vm = CreateVm(out _, out _, out _);
        var mp4 = Path.Combine(_root, "clip.mp4");
        var png = Path.Combine(_root, "photo.png");
        File.WriteAllBytes(mp4, [1, 2, 3]);
        File.WriteAllBytes(png, [1, 2, 3]);

        // Utilities / ZipPack accepts all extensions
        var zipPack = vm.Categories.SelectMany(c => c.Tools).Single(t => t.Id == ZipPackTool.ToolId);
        vm.SelectToolCommand.Execute(zipPack);
        Assert.Equal(2, vm.AddPaths([mp4, png]));
        Assert.Contains("2 files", vm.WorkspaceFilesSummary);

        // Switching to Image Format Converter prunes .mp4 and keeps .png
        var imgFormat = vm.Categories.SelectMany(c => c.Tools).Single(t => t.Id == "img-format");
        vm.SelectToolCommand.Execute(imgFormat);
        Assert.Single(vm.WorkspaceFiles);
        Assert.Equal("photo.png", vm.WorkspaceFiles[0].FileName);
        Assert.Contains("incompatible", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("1 file", vm.WorkspaceFilesSummary);
    }

    [Fact]
    public void DependencyItemViewModel_CleansVerboseFfmpegBanner_AndPreservesTooltip()
    {
        const string raw = "ffmpeg version N-128251-g6d49514d0c-20261201 Copyright (c) 2000-2026 the FFmpeg developers";
        var item = new DependencyItemViewModel(new DependencyStatus(
            DependencyKind.Ffmpeg,
            "FFmpeg",
            DependencyAvailability.Available,
            @"C:\ffmpeg\ffmpeg.exe",
            raw));

        Assert.Equal("N-128251-g6d49514d0c-20261201", item.VersionDisplay);
        Assert.Equal(raw, item.VersionTooltip);
        Assert.Equal("—", item.NotesDisplay);
    }

    private MainWindowViewModel CreateVm(
        out FakeClipboard clipboard,
        out FakeDetector detector,
        out FakeCliInstaller installer)
    {
        clipboard = new FakeClipboard();
        detector = new FakeDetector();
        installer = new FakeCliInstaller(Path.Combine(_root, "kconv.exe"));

        return new MainWindowViewModel(
            registry: null,
            batchRunner: null,
            dependencyDetector: detector,
            cliInstaller: installer,
            clipboard: clipboard,
            dialogs: new FakeDialogs());
    }

    private sealed class FakeClipboard : IClipboardService
    {
        public string? LastText { get; private set; }
        public void SetText(string text) => LastText = text;
    }

    private sealed class FakeDialogs : IDialogService
    {
        public IReadOnlyList<string> PickFiles(IReadOnlyList<string> extensions) => [];
        public string? PickFolder(string? initialDirectory = null) => null;
    }

    private sealed class FakeDetector : IDependencyDetector
    {
        public DependencyAvailability CliAvailability { get; set; } = DependencyAvailability.Outdated;
        public string CliVersion { get; set; } = "0.0.1";

        public Task<DependencyReport> DetectAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new DependencyReport(
                DateTimeOffset.UtcNow,
                [new DependencyStatus(DependencyKind.KconvCli, "kconv CLI", CliAvailability, @"C:\bin\kconv.exe", CliVersion)],
                [new OcrLanguageInfo("tr-TR", "Turkish")]));
    }

    private sealed class FakeCliInstaller(string installPath) : ICliInstaller
    {
        public string InstallPath { get; } = installPath;
        public CliInstallResult NextResult { get; set; } = new(true, installPath, "0.2.0", true);

        public Task<CliReleaseInfo> GetLatestReleaseAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CliCheckResult> CheckStatusAsync(string? installedVersionOverride = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<CliInstallResult> InstallOrUpdateAsync(
            CliReleaseInfo? release = null,
            IProgress<double>? progress = null,
            CancellationToken cancellationToken = default)
        {
            progress?.Report(1d);
            return Task.FromResult(NextResult);
        }
    }
}
