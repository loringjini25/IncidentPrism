namespace OpsPilot.Application.Registry;

public interface IApplicationRegistry
{
    Task<long?> FindActiveScopeIdAsync(
        string normalizedSlug, string normalizedEnvironmentCode, CancellationToken cancellationToken);
}
