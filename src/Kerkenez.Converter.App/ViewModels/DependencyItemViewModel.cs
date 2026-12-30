using Kerkenez.Converter.Core.Dependencies;

namespace Kerkenez.Converter.App.ViewModels;

public sealed class DependencyItemViewModel
{
    public DependencyItemViewModel(DependencyStatus status)
    {
        Status = status ?? throw new ArgumentNullException(nameof(status));
    }

    public DependencyStatus Status { get; }
    public DependencyKind Kind => Status.Kind;
    public string Name => Status.Name;
    public DependencyAvailability Availability => Status.Availability;
    public string AvailabilityText => Availability.ToString();
    public string VersionTooltip => Status.Version ?? string.Empty;

    public string VersionDisplay
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Status.Version))
            {
                return "—";
            }

            var cleaned = Status.Version.Trim();
            foreach (var prefix in new[] { "ffmpeg version ", "ffprobe version " })
            {
                if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    cleaned = cleaned[prefix.Length..].TrimStart();
                    break;
                }
            }

            var copyIdx = cleaned.IndexOf(" Copyright", StringComparison.OrdinalIgnoreCase);
            if (copyIdx > 0)
            {
                cleaned = cleaned[..copyIdx].TrimEnd();
            }

            return string.IsNullOrWhiteSpace(cleaned) ? "—" : cleaned;
        }
    }

    public string ResolvedPath => string.IsNullOrWhiteSpace(Status.ResolvedPath) ? "Not found" : Status.ResolvedPath;
    public string Details => Status.Details ?? string.Empty;
    public string InstallHint => Status.InstallHint ?? string.Empty;

    public string NotesDisplay => (string.IsNullOrWhiteSpace(Status.Details), string.IsNullOrWhiteSpace(Status.InstallHint)) switch
    {
        (false, false) => $"{Status.Details} · {Status.InstallHint}",
        (false, true) => Status.Details!,
        (true, false) => Status.InstallHint!,
        _ => "—"
    };
}
