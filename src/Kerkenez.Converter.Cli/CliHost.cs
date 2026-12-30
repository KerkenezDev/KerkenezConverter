using System.CommandLine;
using System.Runtime.InteropServices;
using System.Text.Json;
using Kerkenez.Converter.Core;
using Kerkenez.Converter.Core.Abstractions;
using Kerkenez.Converter.Core.Batch;
using Kerkenez.Converter.Core.Dependencies;
using Kerkenez.Converter.Core.Install;
using Kerkenez.Converter.Core.Tools;

namespace Kerkenez.Converter.Cli;

internal static class CliHost
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    public static RootCommand BuildRootCommand(
        TextWriter stdout,
        TextWriter stderr,
        TextReader? stdin = null,
        IToolRegistry? registry = null,
        IBatchRunner? batchRunner = null,
        IDependencyDetector? dependencyDetector = null)
    {
        var activeRegistry = registry ?? CoreToolRegistration.CreateDefaultRegistry();
        var activeRunner = batchRunner ?? new BatchRunner(activeRegistry);
        var activeDeps = dependencyDetector ?? new DependencyDetector();
        var activeStdin = stdin ?? TextReader.Null;

        var root = new RootCommand("kconv — Kerkenez Converter CLI");

        root.Add(BuildInfoCommand(stdout));
        root.Add(BuildListCommand(activeRegistry, stdout, stderr));
        root.Add(BuildDepsCommand(activeDeps, stdout, stderr));
        root.Add(BuildInstallAliasesCommand(activeRegistry, stdout, stderr));
        root.Add(BuildUninstallCommand(stdout, stderr));

        var groups = new Dictionary<string, Command>(StringComparer.OrdinalIgnoreCase);

        foreach (var tool in activeRegistry.All)
        {
            var parts = tool.Metadata.CliCommand
                .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

            if (parts.Length == 0) continue;

            Command parent = root;
            for (var i = 0; i < parts.Length - 1; i++)
            {
                var segment = parts[i];
                var groupKey = string.Join(' ', parts.Take(i + 1));
                if (!groups.TryGetValue(groupKey, out var groupCmd))
                {
                    groupCmd = new Command(segment, $"{segment} commands");
                    groups[groupKey] = groupCmd;
                    parent.Add(groupCmd);
                }
                parent = groupCmd;
            }

            var leafName = parts[^1];
            parent.Add(BuildToolCommand(leafName, tool, activeRunner, activeStdin, stdout, stderr));

            foreach (var alias in tool.Metadata.CliAliases)
            {
                root.Add(BuildToolCommand(alias, tool, activeRunner, activeStdin, stdout, stderr, isAlias: true));
            }
        }

        return root;
    }

    public static Task<int> InvokeAsync(string[] args, TextWriter stdout, TextWriter stderr) =>
        InvokeAsync(args, stdout, stderr, stdin: null, registry: null, batchRunner: null, dependencyDetector: null, CancellationToken.None);

    public static Task<int> InvokeAsync(
        string[] args,
        TextWriter stdout,
        TextWriter stderr,
        TextReader? stdin = null,
        IToolRegistry? registry = null,
        IBatchRunner? batchRunner = null,
        IDependencyDetector? dependencyDetector = null,
        CancellationToken cancellationToken = default)
    {
        var normalizedArgs = NormalizeUninstallArgs(args);
        var root = BuildRootCommand(stdout, stderr, stdin, registry, batchRunner, dependencyDetector);
        var parseResult = root.Parse(normalizedArgs);
        var config = new InvocationConfiguration
        {
            Output = stdout,
            Error = stderr
        };
        return parseResult.InvokeAsync(config, cancellationToken);
    }

    private static Command BuildInfoCommand(TextWriter stdout)
    {
        var jsonOption = new Option<bool>("--json") { Description = "Emit structured JSON output." };
        var cmd = new Command("info", "Show Kerkenez Converter version, license, and install metadata.");
        cmd.Add(jsonOption);
        cmd.SetAction(parseResult =>
        {
            var asJson = parseResult.GetValue(jsonOption);
            var payload = new CliInfoPayload(
                App: AppIdentity.AppName,
                Cli: AppIdentity.CliName,
                Version: AppIdentity.Version,
                License: AppIdentity.License,
                Repository: AppIdentity.RepositoryUrl,
                CliInstallPath: AppIdentity.GetDefaultCliInstallPath(),
                Runtime: RuntimeInformation.FrameworkDescription);

            if (asJson)
            {
                stdout.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            }
            else
            {
                stdout.WriteLine($"{payload.App} ({payload.Cli}) v{payload.Version}");
                stdout.WriteLine($"License:      {payload.License}");
                stdout.WriteLine($"Repository:   {payload.Repository}");
                stdout.WriteLine($"Install path: {payload.CliInstallPath}");
                stdout.WriteLine($"Runtime:      {payload.Runtime}");
            }

            return 0;
        });

        return cmd;
    }

    private static Command BuildListCommand(IToolRegistry registry, TextWriter stdout, TextWriter stderr)
    {
        var categoryOpt = new Option<string?>("--category") { Description = "Filter tools by category name." };
        var jsonOpt = new Option<bool>("--json") { Description = "Emit structured JSON output." };

        var cmd = new Command("list", "List registered conversion tools and their aliases.");
        cmd.Add(categoryOpt);
        cmd.Add(jsonOpt);

        cmd.SetAction(parseResult =>
        {
            var categoryRaw = parseResult.GetValue(categoryOpt);
            var asJson = parseResult.GetValue(jsonOpt);

            IEnumerable<IConversionTool> tools = registry.All;
            if (!string.IsNullOrWhiteSpace(categoryRaw))
            {
                if (!Enum.TryParse<ToolCategory>(categoryRaw.Trim(), ignoreCase: true, out var parsedCategory))
                {
                    var valid = string.Join(", ", Enum.GetNames<ToolCategory>());
                    if (asJson)
                    {
                        stdout.WriteLine(JsonSerializer.Serialize(new { ok = false, error = $"Unknown category '{categoryRaw}'. Valid: {valid}" }, JsonOptions));
                    }
                    else
                    {
                        stderr.WriteLine($"Unknown category '{categoryRaw}'. Valid: {valid}");
                    }
                    return 2;
                }

                tools = registry.GetByCategory(parsedCategory);
            }

            var list = tools.ToArray();
            if (asJson)
            {
                var payload = new
                {
                    ok = true,
                    count = list.Length,
                    tools = list.Select(t => new
                    {
                        id = t.Metadata.Id,
                        category = t.Metadata.Category.ToString(),
                        cardinality = t.Metadata.Cardinality.ToString(),
                        title = t.Metadata.Title,
                        description = t.Metadata.Description,
                        cliCommand = t.Metadata.CliCommand,
                        aliases = t.Metadata.CliAliases,
                        supportedExtensions = t.Metadata.SupportedExtensions,
                        options = t.Metadata.Options.Select(o => new
                        {
                            key = o.Key,
                            kind = o.Kind.ToString(),
                            defaultValue = o.DefaultValue,
                            allowedValues = o.AllowedValues,
                            required = o.Required
                        })
                    })
                };
                stdout.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            }
            else
            {
                foreach (var tool in list)
                {
                    var aliasText = tool.Metadata.CliAliases.Count > 0
                        ? $" (aliases: {string.Join(", ", tool.Metadata.CliAliases)})"
                        : string.Empty;
                    stdout.WriteLine($"kconv {tool.Metadata.CliCommand,-18} [{tool.Metadata.Category}] {tool.Metadata.Title}{aliasText}");
                }
            }

            return 0;
        });

        return cmd;
    }

    private static Command BuildDepsCommand(IDependencyDetector detector, TextWriter stdout, TextWriter stderr)
    {
        var jsonOpt = new Option<bool>("--json") { Description = "Emit structured JSON output." };
        var cmd = new Command("deps", "Check external dependencies (FFmpeg, Edge, Office COM, OCR, kconv).");
        cmd.Add(jsonOpt);

        cmd.SetAction(async (parseResult, ct) =>
        {
            var asJson = parseResult.GetValue(jsonOpt);
            try
            {
                var report = await detector.DetectAsync(ct).ConfigureAwait(false);
                if (asJson)
                {
                    var payload = new
                    {
                        ok = true,
                        checkedAtUtc = report.CheckedAtUtc,
                        dependencies = report.Items.Select(i => new
                        {
                            kind = i.Kind.ToString(),
                            name = i.Name,
                            availability = i.Availability.ToString(),
                            resolvedPath = i.ResolvedPath,
                            version = i.Version,
                            details = i.Details,
                            installHint = i.InstallHint
                        }),
                        ocrLanguages = report.OcrLanguages.Select(l => new
                        {
                            languageTag = l.LanguageTag,
                            displayName = l.DisplayName
                        })
                    };
                    stdout.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
                }
                else
                {
                    foreach (var item in report.Items)
                    {
                        var ver = string.IsNullOrWhiteSpace(item.Version) ? string.Empty : $" ({item.Version})";
                        stdout.WriteLine($"[{item.Availability,-9}] {item.Name}{ver}");
                        if (!string.IsNullOrWhiteSpace(item.ResolvedPath))
                        {
                            stdout.WriteLine($"            Path: {item.ResolvedPath}");
                        }
                        else if (!string.IsNullOrWhiteSpace(item.InstallHint))
                        {
                            stdout.WriteLine($"            Hint: {item.InstallHint}");
                        }
                    }
                }
                return 0;
            }
            catch (Exception ex)
            {
                if (asJson)
                {
                    stdout.WriteLine(JsonSerializer.Serialize(new { ok = false, error = ex.Message }, JsonOptions));
                }
                else
                {
                    stderr.WriteLine($"Dependency check failed: {ex.Message}");
                }
                return 1;
            }
        });

        return cmd;
    }

    private static Command BuildInstallAliasesCommand(IToolRegistry registry, TextWriter stdout, TextWriter stderr)
    {
        var profileOpt = new Option<string?>("--profile") { Description = "Custom PowerShell profile path." };
        var removeOpt = new Option<bool>("--remove") { Description = "Remove the kconv alias block from the profile." };
        var dryRunOpt = new Option<bool>("--dry-run") { Description = "Preview changes without modifying the profile file." };
        var jsonOpt = new Option<bool>("--json") { Description = "Emit structured JSON output." };

        var cmd = new Command("install-aliases", "Install or remove thin PowerShell profile wrappers for kconv aliases.");
        cmd.Add(profileOpt);
        cmd.Add(removeOpt);
        cmd.Add(dryRunOpt);
        cmd.Add(jsonOpt);

        cmd.SetAction(parseResult =>
        {
            var profile = parseResult.GetValue(profileOpt);
            var remove = parseResult.GetValue(removeOpt);
            var dryRun = parseResult.GetValue(dryRunOpt);
            var asJson = parseResult.GetValue(jsonOpt);

            var result = PowerShellAliasInstaller.Apply(registry, profile, remove, dryRun);
            if (asJson)
            {
                stdout.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = result.Succeeded,
                    action = result.Action,
                    profilePath = result.ProfilePath,
                    aliases = result.Aliases,
                    dryRun = result.DryRun,
                    error = result.ErrorMessage
                }, JsonOptions));
            }
            else if (result.Succeeded)
            {
                var verb = result.DryRun ? $"[dry-run] Would {result.Action}" : char.ToUpperInvariant(result.Action[0]) + result.Action[1..];
                stdout.WriteLine($"{verb} kconv aliases in {result.ProfilePath}");
                if (result.Aliases.Count > 0)
                {
                    stdout.WriteLine($"Aliases: {string.Join(", ", result.Aliases)}");
                }
            }
            else
            {
                stderr.WriteLine($"Failed to update PowerShell profile: {result.ErrorMessage}");
            }

            return result.Succeeded ? 0 : 1;
        });

        return cmd;
    }

    private static Command BuildToolCommand(
        string name,
        IConversionTool tool,
        IBatchRunner batchRunner,
        TextReader stdin,
        TextWriter stdout,
        TextWriter stderr,
        bool isAlias = false)
    {
        var desc = isAlias
            ? $"Alias for 'kconv {tool.Metadata.CliCommand}' — {tool.Metadata.Description}"
            : tool.Metadata.Description;

        var cmd = new Command(name, desc);

        var inputsArg = new Argument<string[]>("inputs")
        {
            Description = "Input files, wildcards, or folders.",
            Arity = ArgumentArity.ZeroOrMore
        };
        cmd.Add(inputsArg);

        var outputOpt = new Option<string?>("--output", "-o") { Description = "Output file or directory." };
        var recursiveOpt = new Option<bool>("--recursive", "-r") { Description = "Scan input folders recursively." };
        var overwriteOpt = new Option<bool>("--overwrite") { Description = "Overwrite existing output files." };
        var dryRunOpt = new Option<bool>("--dry-run") { Description = "Preview planned actions without writing files." };
        var jsonOpt = new Option<bool>("--json") { Description = "Emit structured JSON output." };
        var parallelOpt = new Option<int>("--parallel") { Description = "Max concurrent jobs (0 = auto)." };

        cmd.Add(outputOpt);
        cmd.Add(recursiveOpt);
        cmd.Add(overwriteOpt);
        cmd.Add(dryRunOpt);
        cmd.Add(jsonOpt);
        cmd.Add(parallelOpt);

        Option<string?>? textOpt = null;
        Option<bool>? stdinOpt = null;
        if (tool.Metadata.Cardinality == ToolCardinality.NoFileInput)
        {
            textOpt = new Option<string?>("--text") { Description = "Inline text input." };
            stdinOpt = new Option<bool>("--stdin") { Description = "Read text input from standard input." };
            cmd.Add(textOpt);
            cmd.Add(stdinOpt);
        }

        var dynamicOptions = new List<(ToolOptionDefinition Def, Option Option)>(tool.Metadata.Options.Count);
        foreach (var optDef in tool.Metadata.Options)
        {
            var flagName = $"--{optDef.Key}";
            Option cliOpt = optDef.Kind switch
            {
                ToolOptionKind.Boolean => new Option<bool?>(flagName) { Description = optDef.Description },
                ToolOptionKind.Integer => new Option<int?>(flagName) { Description = optDef.Description },
                ToolOptionKind.Double => new Option<double?>(flagName) { Description = optDef.Description },
                _ => new Option<string?>(flagName) { Description = optDef.Description }
            };
            cmd.Add(cliOpt);
            dynamicOptions.Add((optDef, cliOpt));
        }

        cmd.SetAction(async (parseResult, ct) =>
        {
            var inputs = parseResult.GetValue(inputsArg) ?? [];
            var output = parseResult.GetValue(outputOpt);
            var recursive = parseResult.GetValue(recursiveOpt);
            var overwrite = parseResult.GetValue(overwriteOpt);
            var dryRun = parseResult.GetValue(dryRunOpt);
            var asJson = parseResult.GetValue(jsonOpt);
            var parallel = parseResult.GetValue(parallelOpt);

            string? textInput = null;
            if (textOpt is not null)
            {
                textInput = parseResult.GetValue(textOpt);
            }
            if (stdinOpt is not null && parseResult.GetValue(stdinOpt))
            {
                textInput = await stdin.ReadToEndAsync(ct).ConfigureAwait(false);
            }

            var optDict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var (def, cliOpt) in dynamicOptions)
            {
                object? val = cliOpt switch
                {
                    Option<bool?> bOpt => parseResult.GetValue(bOpt),
                    Option<int?> iOpt => parseResult.GetValue(iOpt),
                    Option<double?> dOpt => parseResult.GetValue(dOpt),
                    Option<string?> sOpt => parseResult.GetValue(sOpt),
                    _ => null
                };

                if (val is not null)
                {
                    optDict[def.Key] = val;
                }
            }

            var request = new BatchRequest(
                ToolId: tool.Metadata.Id,
                RawInputs: inputs,
                OutputPath: output,
                Options: new ToolOptionValues(optDict),
                Recursive: recursive,
                Overwrite: overwrite,
                DryRun: dryRun,
                MaxDegreeOfParallelism: parallel,
                TextInput: textInput);

            var result = await batchRunner.RunAsync(request, progress: null, ct).ConfigureAwait(false);
            var exitCode = result.WasCancelled ? 130 : result.FailedCount > 0 ? 1 : 0;

            if (asJson)
            {
                var payload = new
                {
                    ok = exitCode == 0,
                    exitCode,
                    toolId = result.ToolId,
                    wasCancelled = result.WasCancelled,
                    dryRun = result.DryRun,
                    cliCommand = result.CliCommand,
                    succeeded = result.SucceededCount,
                    failed = result.FailedCount,
                    cancelled = result.CancelledCount,
                    totalInputBytes = result.TotalInputBytes,
                    totalOutputBytes = result.TotalOutputBytes,
                    bytesSaved = result.BytesSaved,
                    savingsPercent = Math.Round(result.SavingsPercent, 2),
                    durationMs = Math.Round(result.TotalDuration.TotalMilliseconds, 2),
                    items = result.Items.Select(i => new
                    {
                        status = i.Status.ToString(),
                        inputPaths = i.InputPaths,
                        outputPaths = i.OutputPaths,
                        inputBytes = i.InputBytes,
                        outputBytes = i.OutputBytes,
                        durationMs = Math.Round(i.Duration.TotalMilliseconds, 2),
                        summary = i.Summary,
                        error = i.ErrorMessage,
                        metadata = i.Metadata
                    })
                };
                stdout.WriteLine(JsonSerializer.Serialize(payload, JsonOptions));
            }
            else
            {
                foreach (var item in result.Items)
                {
                    if (item.Status == BatchItemStatus.Succeeded)
                    {
                        stdout.WriteLine($"[OK] {item.Summary ?? string.Join(", ", item.OutputPaths)}");
                    }
                    else if (item.Status == BatchItemStatus.Cancelled)
                    {
                        stderr.WriteLine($"[CANCELLED] {item.Summary}");
                    }
                    else
                    {
                        stderr.WriteLine($"[FAIL] {item.ErrorMessage}");
                    }
                }

                if (result.TotalInputBytes > 0 && result.TotalOutputBytes > 0)
                {
                    stdout.WriteLine(
                        $"Total: {FileMetadataInspector.FormatBytes(result.TotalInputBytes)} -> {FileMetadataInspector.FormatBytes(result.TotalOutputBytes)} " +
                        $"({result.SavingsPercent:0.0}% saved)");
                }
            }

            return exitCode;
        });

        return cmd;
    }

    private static string[] NormalizeUninstallArgs(string[] args)
    {
        if (args.Length == 0) return args;

        var hasUninstallFlag = args.Any(a =>
            a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase) ||
            a.Equals("-uninstall", StringComparison.OrdinalIgnoreCase));

        if (!hasUninstallFlag && !args[0].Equals("uninstall", StringComparison.OrdinalIgnoreCase))
        {
            return args;
        }

        var normalized = new List<string>(args.Length + 1) { "uninstall" };
        foreach (var arg in args)
        {
            var lower = arg.ToLowerInvariant();
            if (lower is "--uninstall" or "/uninstall" or "-uninstall" or "uninstall") continue;

            if (lower is "--quiet" or "/quiet" or "-quiet" or "--silent" or "/silent" or "-silent" or "-q" or "-s" or "--yes" or "-y")
            {
                if (!normalized.Contains("--quiet")) normalized.Add("--quiet");
            }
            else if (lower is "/keep-data")
            {
                normalized.Add("--keep-data");
            }
            else if (lower is "/keep-cli")
            {
                normalized.Add("--keep-cli");
            }
            else if (lower is "/dry-run")
            {
                normalized.Add("--dry-run");
            }
            else
            {
                normalized.Add(arg);
            }
        }

        return [.. normalized];
    }

    private static Command BuildUninstallCommand(TextWriter stdout, TextWriter stderr)
    {
        var quietOpt = new Option<bool>("--quiet") { Description = "Uninstall silently without confirmation prompts." };
        var keepDataOpt = new Option<bool>("--keep-data") { Description = "Keep saved Markdown themes and downloaded Whisper models/runtimes." };
        var keepCliOpt = new Option<bool>("--keep-cli") { Description = "Keep kconv.exe and PowerShell aliases." };
        var dryRunOpt = new Option<bool>("--dry-run") { Description = "Preview uninstall actions without modifying the system." };
        var jsonOpt = new Option<bool>("--json") { Description = "Emit structured JSON output." };

        var cmd = new Command("uninstall", "Uninstall Kerkenez Converter registration, shortcuts, CLI, and app data (also accepts --uninstall).");
        cmd.Add(quietOpt);
        cmd.Add(keepDataOpt);
        cmd.Add(keepCliOpt);
        cmd.Add(dryRunOpt);
        cmd.Add(jsonOpt);

        cmd.SetAction(parseResult =>
        {
            var quiet = parseResult.GetValue(quietOpt);
            var keepData = parseResult.GetValue(keepDataOpt);
            var keepCli = parseResult.GetValue(keepCliOpt);
            var dryRun = parseResult.GetValue(dryRunOpt);
            var asJson = parseResult.GetValue(jsonOpt);

            var options = new UninstallOptions(
                Quiet: quiet,
                KeepData: keepData,
                KeepCli: keepCli,
                DryRun: dryRun,
                ScheduleSelfDelete: !keepCli && AppUninstallService.IsSafeInstalledCliPath(Environment.ProcessPath));

            var report = AppUninstallService.Uninstall(options);

            if (asJson)
            {
                stdout.WriteLine(JsonSerializer.Serialize(new
                {
                    ok = report.Succeeded,
                    dryRun = report.DryRun,
                    keepData,
                    keepCli,
                    actions = report.Actions,
                    warnings = report.Warnings
                }, JsonOptions));
            }
            else
            {
                foreach (var action in report.Actions)
                {
                    stdout.WriteLine($"[OK] {action}");
                }
                foreach (var warning in report.Warnings)
                {
                    stderr.WriteLine($"[WARN] {warning}");
                }
            }

            return report.Succeeded ? 0 : 1;
        });

        return cmd;
    }

    internal sealed record CliInfoPayload(
        string App,
        string Cli,
        string Version,
        string License,
        string Repository,
        string CliInstallPath,
        string Runtime);
}
