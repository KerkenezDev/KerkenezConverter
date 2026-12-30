using System.Text;
using System.Text.RegularExpressions;
using Kerkenez.Converter.Core.Abstractions;

namespace Kerkenez.Converter.Core.Install;

public sealed record AliasInstallResult(
    bool Succeeded,
    string ProfilePath,
    string Action,
    IReadOnlyList<string> Aliases,
    bool DryRun,
    string? PreviewBlock = null,
    string? ErrorMessage = null);

public static partial class PowerShellAliasInstaller
{
    public const string StartMarker = "# >>> kconv aliases >>>";
    public const string EndMarker = "# <<< kconv aliases <<<";

    [GeneratedRegex(@"^[a-zA-Z][a-zA-Z0-9_-]*$")]
    private static partial Regex SafeAliasRegex();

    public static string GetDefaultProfilePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            "PowerShell",
            "Microsoft.PowerShell_profile.ps1");

    public static IReadOnlyList<string> GetDefaultProfilePaths()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        if (string.IsNullOrWhiteSpace(docs)) return [];

        return
        [
            Path.Combine(docs, "PowerShell", "Microsoft.PowerShell_profile.ps1"),
            Path.Combine(docs, "WindowsPowerShell", "Microsoft.PowerShell_profile.ps1")
        ];
    }

    public static (IReadOnlyList<string> Aliases, string Block) BuildAliasBlock(IToolRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var aliases = registry.All
            .SelectMany(t => t.Metadata.CliAliases)
            .Where(a => !string.IsNullOrWhiteSpace(a) && SafeAliasRegex().IsMatch(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var sb = new StringBuilder();
        sb.AppendLine(StartMarker);
        foreach (var alias in aliases)
        {
            sb.Append("function ").Append(alias).Append(" { & kconv ").Append(alias).AppendLine(" @args }");
        }
        sb.Append(EndMarker);

        return (aliases, sb.ToString());
    }

    public static AliasInstallResult Apply(
        IToolRegistry registry,
        string? profilePath = null,
        bool remove = false,
        bool dryRun = false)
    {
        var targetPath = string.IsNullOrWhiteSpace(profilePath)
            ? GetDefaultProfilePath()
            : Path.GetFullPath(profilePath);

        try
        {
            var existing = File.Exists(targetPath)
                ? File.ReadAllText(targetPath, Encoding.UTF8)
                : string.Empty;

            if (remove)
            {
                var updated = RemoveMarkedBlock(existing);
                if (!dryRun && File.Exists(targetPath))
                {
                    File.WriteAllText(targetPath, updated, new UTF8Encoding(false));
                }

                return new AliasInstallResult(
                    Succeeded: true,
                    ProfilePath: targetPath,
                    Action: "removed",
                    Aliases: [],
                    DryRun: dryRun);
            }

            var (aliases, block) = BuildAliasBlock(registry);
            var replaced = UpsertMarkedBlock(existing, block);

            if (!dryRun)
            {
                var dir = Path.GetDirectoryName(targetPath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(targetPath, replaced, new UTF8Encoding(false));
            }

            return new AliasInstallResult(
                Succeeded: true,
                ProfilePath: targetPath,
                Action: existing.Contains(StartMarker, StringComparison.Ordinal) ? "updated" : "installed",
                Aliases: aliases,
                DryRun: dryRun,
                PreviewBlock: block);
        }
        catch (Exception ex)
        {
            return new AliasInstallResult(
                Succeeded: false,
                ProfilePath: targetPath,
                Action: remove ? "remove" : "install",
                Aliases: [],
                DryRun: dryRun,
                ErrorMessage: ex.Message);
        }
    }

    public static IReadOnlyList<string> RemoveFromProfilesIfPresent(
        IEnumerable<string>? profilePaths = null,
        bool dryRun = false)
    {
        var cleaned = new List<string>();
        foreach (var path in profilePaths ?? GetDefaultProfilePaths())
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) continue;
                var existing = File.ReadAllText(path, Encoding.UTF8);
                if (!existing.Contains(StartMarker, StringComparison.Ordinal)) continue;

                if (!dryRun)
                {
                    var updated = RemoveMarkedBlock(existing);
                    File.WriteAllText(path, updated, new UTF8Encoding(false));
                }

                cleaned.Add(path);
            }
            catch
            {
                // Best-effort profile cleanup.
            }
        }

        return cleaned;
    }

    private static string UpsertMarkedBlock(string existing, string block)
    {
        var startIdx = existing.IndexOf(StartMarker, StringComparison.Ordinal);
        var endIdx = existing.IndexOf(EndMarker, StringComparison.Ordinal);

        if (startIdx >= 0 && endIdx > startIdx)
        {
            var afterEnd = endIdx + EndMarker.Length;
            var prefix = existing[..startIdx];
            var suffix = existing[afterEnd..];
            return prefix + block + suffix;
        }

        if (string.IsNullOrWhiteSpace(existing))
        {
            return block + Environment.NewLine;
        }

        var trimmed = existing.TrimEnd('\r', '\n');
        return trimmed + Environment.NewLine + Environment.NewLine + block + Environment.NewLine;
    }

    private static string RemoveMarkedBlock(string existing)
    {
        var startIdx = existing.IndexOf(StartMarker, StringComparison.Ordinal);
        var endIdx = existing.IndexOf(EndMarker, StringComparison.Ordinal);
        if (startIdx < 0 || endIdx <= startIdx)
        {
            return existing;
        }

        var prefix = existing[..startIdx].TrimEnd('\r', '\n');
        var suffix = existing[(endIdx + EndMarker.Length)..].TrimStart('\r', '\n');

        if (prefix.Length == 0 && suffix.Length == 0) return string.Empty;
        if (prefix.Length == 0) return suffix;
        if (suffix.Length == 0) return prefix + Environment.NewLine;

        return prefix + Environment.NewLine + Environment.NewLine + suffix;
    }
}
