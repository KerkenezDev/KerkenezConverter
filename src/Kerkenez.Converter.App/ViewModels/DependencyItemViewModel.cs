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
    public string VersionDisplay => string.IsNullOrWhiteSpace(Status.Version) ? "—" : Status.Version;
    public string ResolvedPath => string.IsNullOrWhiteSpace(Status.ResolvedPath) ? "Not found" : Status.ResolvedPath;
    public string Details => Status.Details ?? string.Empty;
    public string InstallHint => Status.InstallHint ?? string.Empty;
}
