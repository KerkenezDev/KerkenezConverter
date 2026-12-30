using System.Diagnostics;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Batch;

public interface IBatchRunner
{
    Task<BatchResult> RunAsync(
        BatchRequest request,
        IProgress<BatchProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed class BatchRunner(IToolRegistry registry) : IBatchRunner
{
    private readonly IToolRegistry _registry = registry ?? throw new ArgumentNullException(nameof(registry));

    public async Task<BatchResult> RunAsync(
        BatchRequest request,
        IProgress<BatchProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var batchTimer = Stopwatch.StartNew();
        var tool = _registry.GetById(request.ToolId) ?? _registry.FindByCommandOrAlias(request.ToolId);
        if (tool is null)
        {
            batchTimer.Stop();
            return new BatchResult(
                ToolId: request.ToolId,
                Items:
                [
                    new BatchItemResult(
                        InputPaths: request.RawInputs,
                        OutputPaths: [],
                        Status: BatchItemStatus.Failed,
                        InputBytes: 0,
                        OutputBytes: 0,
                        Duration: batchTimer.Elapsed,
                        ErrorMessage: $"Unknown tool '{request.ToolId}'.")
                ],
                WasCancelled: false,
                DryRun: request.DryRun,
                CliCommand: string.Empty,
                TotalDuration: batchTimer.Elapsed);
        }

        var options = (request.Options ?? ToolOptionValues.Empty).WithDefaults(tool.Metadata.Options);
        var validationErrors = ToolOptionValidator.Validate(tool.Metadata.Options, options);
        var cliCommand = CliCommandFormatter.FormatCommand(
            tool,
            request.RawInputs,
            request.OutputPath,
            options,
            request.Recursive,
            request.Overwrite,
            request.DryRun);

        if (validationErrors.Count > 0)
        {
            batchTimer.Stop();
            return new BatchResult(
                ToolId: tool.Metadata.Id,
                Items:
                [
                    new BatchItemResult(
                        InputPaths: request.RawInputs,
                        OutputPaths: [],
                        Status: BatchItemStatus.Failed,
                        InputBytes: 0,
                        OutputBytes: 0,
                        Duration: batchTimer.Elapsed,
                        ErrorMessage: string.Join(" ", validationErrors))
                ],
                WasCancelled: false,
                DryRun: request.DryRun,
                CliCommand: cliCommand,
                TotalDuration: batchTimer.Elapsed);
        }

        var pathResolver = new OutputPathResolver();

        if (tool.Metadata.Cardinality == ToolCardinality.NoFileInput)
        {
            var outputPath = string.IsNullOrWhiteSpace(request.OutputPath)
                ? string.Empty
                : pathResolver.ReservePath(
                    tool.ResolveDefaultOutputPath([], request.OutputPath, options),
                    request.Overwrite,
                    request.DryRun);

            var single = await ExecuteJobAsync(
                tool,
                [],
                outputPath,
                options,
                request.Overwrite,
                request.DryRun,
                request.TextInput,
                cancellationToken).ConfigureAwait(false);

            batchTimer.Stop();
            progress?.Report(new BatchProgress(1, 1, tool.Metadata.Title, 1d));

            return new BatchResult(
                tool.Metadata.Id,
                [single],
                WasCancelled: single.Status == BatchItemStatus.Cancelled,
                DryRun: request.DryRun,
                CliCommand: cliCommand,
                TotalDuration: batchTimer.Elapsed);
        }

        var expansion = InputExpander.Expand(
            request.RawInputs,
            request.Recursive,
            tool.Metadata.SupportedExtensions);

        var items = new List<BatchItemResult>();
        foreach (var missing in expansion.MissingInputs)
        {
            items.Add(new BatchItemResult(
                InputPaths: [missing],
                OutputPaths: [],
                Status: BatchItemStatus.Failed,
                InputBytes: 0,
                OutputBytes: 0,
                Duration: TimeSpan.Zero,
                ErrorMessage: $"Input not found or matched no files: '{missing}'."));
        }

        if (expansion.Files.Count == 0)
        {
            if (items.Count == 0)
            {
                items.Add(new BatchItemResult(
                    InputPaths: request.RawInputs,
                    OutputPaths: [],
                    Status: BatchItemStatus.Failed,
                    InputBytes: 0,
                    OutputBytes: 0,
                    Duration: TimeSpan.Zero,
                    ErrorMessage: "No matching input files were found."));
            }

            batchTimer.Stop();
            return new BatchResult(tool.Metadata.Id, items, false, request.DryRun, cliCommand, batchTimer.Elapsed);
        }

        if (tool.Metadata.Cardinality == ToolCardinality.ManyToOne)
        {
            var desired = tool.ResolveDefaultOutputPath(expansion.Files, request.OutputPath, options);
            var reserved = pathResolver.ReservePath(desired, request.Overwrite, request.DryRun);
            var single = await ExecuteJobAsync(
                tool,
                expansion.Files,
                reserved,
                options,
                request.Overwrite,
                request.DryRun,
                request.TextInput,
                cancellationToken).ConfigureAwait(false);

            items.Add(single);
            progress?.Report(new BatchProgress(1, 1, Path.GetFileName(reserved), 1d));
            batchTimer.Stop();

            return new BatchResult(
                tool.Metadata.Id,
                items,
                WasCancelled: single.Status == BatchItemStatus.Cancelled,
                DryRun: request.DryRun,
                CliCommand: cliCommand,
                TotalDuration: batchTimer.Elapsed);
        }

        // OneToOne or OneToMany: fan out per input file with bounded concurrency.
        var requestedParallel = request.MaxDegreeOfParallelism > 0
            ? request.MaxDegreeOfParallelism
            : Math.Clamp(Environment.ProcessorCount, 1, 4);
        var maxParallel = tool.Metadata.MaxDegreeOfParallelism is > 0
            ? Math.Min(requestedParallel, tool.Metadata.MaxDegreeOfParallelism.Value)
            : requestedParallel;

        var fileResults = new BatchItemResult[expansion.Files.Count];
        var completed = 0;
        var anyCancelled = 0;

        using var gate = new SemaphoreSlim(maxParallel, maxParallel);
        var tasks = new Task[expansion.Files.Count];

        for (var i = 0; i < expansion.Files.Count; i++)
        {
            var index = i;
            var inputFile = expansion.Files[i];
            var desired = tool.ResolveDefaultOutputPath([inputFile], request.OutputPath, options);
            var reserved = tool.Metadata.Cardinality == ToolCardinality.OneToMany
                ? pathResolver.ReserveDirectory(desired, request.Overwrite)
                : pathResolver.ReservePath(desired, request.Overwrite, request.DryRun);

            tasks[i] = Task.Run(async () =>
            {
                var acquired = false;
                try
                {
                    await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                    acquired = true;

                    if (cancellationToken.IsCancellationRequested)
                    {
                        Interlocked.Exchange(ref anyCancelled, 1);
                        fileResults[index] = CreateCancelledItem([inputFile], reserved);
                        return;
                    }

                    var res = await ExecuteJobAsync(
                        tool,
                        [inputFile],
                        reserved,
                        options,
                        request.Overwrite,
                        request.DryRun,
                        request.TextInput,
                        cancellationToken).ConfigureAwait(false);

                    if (res.Status == BatchItemStatus.Cancelled)
                    {
                        Interlocked.Exchange(ref anyCancelled, 1);
                    }

                    fileResults[index] = res;
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Exchange(ref anyCancelled, 1);
                    fileResults[index] = CreateCancelledItem([inputFile], reserved);
                }
                finally
                {
                    if (acquired) gate.Release();
                    var doneCount = Interlocked.Increment(ref completed);
                    progress?.Report(new BatchProgress(
                        doneCount,
                        expansion.Files.Count,
                        Path.GetFileName(inputFile),
                        doneCount / (double)expansion.Files.Count));
                }
            }, CancellationToken.None);
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
        items.AddRange(fileResults);
        batchTimer.Stop();

        return new BatchResult(
            tool.Metadata.Id,
            items,
            WasCancelled: anyCancelled == 1,
            DryRun: request.DryRun,
            CliCommand: cliCommand,
            TotalDuration: batchTimer.Elapsed);
    }

    private static async Task<BatchItemResult> ExecuteJobAsync(
        IConversionTool tool,
        IReadOnlyList<string> inputs,
        string outputPath,
        ToolOptionValues options,
        bool overwrite,
        bool dryRun,
        string? textInput,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return CreateCancelledItem(inputs, outputPath);
        }

        var jobTimer = Stopwatch.StartNew();
        var preExistingFile = !string.IsNullOrWhiteSpace(outputPath) && File.Exists(outputPath);

        try
        {
            var req = new ConversionRequest(inputs, outputPath, options, overwrite, dryRun, textInput);
            var res = await tool.ExecuteAsync(req, progress: null, cancellationToken).ConfigureAwait(false);
            jobTimer.Stop();

            if (!res.Succeeded && !dryRun && !overwrite && !preExistingFile)
            {
                CleanupPartialFile(outputPath);
            }

            return new BatchItemResult(
                InputPaths: inputs,
                OutputPaths: res.OutputPaths,
                Status: res.Succeeded ? BatchItemStatus.Succeeded : BatchItemStatus.Failed,
                InputBytes: res.InputBytes,
                OutputBytes: res.OutputBytes,
                Duration: jobTimer.Elapsed,
                Summary: res.Summary,
                ErrorMessage: res.ErrorMessage,
                Metadata: res.Metadata);
        }
        catch (OperationCanceledException)
        {
            jobTimer.Stop();
            if (!dryRun && !overwrite && !preExistingFile)
            {
                CleanupPartialFile(outputPath);
            }

            return CreateCancelledItem(inputs, outputPath, jobTimer.Elapsed);
        }
        catch (Exception ex)
        {
            jobTimer.Stop();
            if (!dryRun && !overwrite && !preExistingFile)
            {
                CleanupPartialFile(outputPath);
            }

            return new BatchItemResult(
                InputPaths: inputs,
                OutputPaths: [],
                Status: BatchItemStatus.Failed,
                InputBytes: SumFileSizes(inputs),
                OutputBytes: 0,
                Duration: jobTimer.Elapsed,
                ErrorMessage: ex.Message);
        }
    }

    private static BatchItemResult CreateCancelledItem(
        IReadOnlyList<string> inputs,
        string outputPath,
        TimeSpan? duration = null) =>
        new(
            InputPaths: inputs,
            OutputPaths: string.IsNullOrEmpty(outputPath) ? [] : [outputPath],
            Status: BatchItemStatus.Cancelled,
            InputBytes: SumFileSizes(inputs),
            OutputBytes: 0,
            Duration: duration ?? TimeSpan.Zero,
            Summary: "Cancelled");

    private static long SumFileSizes(IReadOnlyList<string> paths)
    {
        long total = 0;
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                try { total += new FileInfo(path).Length; } catch { /* best-effort */ }
            }
        }
        return total;
    }

    private static void CleanupPartialFile(string outputPath)
    {
        if (string.IsNullOrWhiteSpace(outputPath)) return;
        try
        {
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }
        }
        catch
        {
            // Best-effort cleanup; ignore locked/in-use errors.
        }
    }
}
