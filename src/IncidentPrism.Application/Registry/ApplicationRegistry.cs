namespace IncidentPrism.Application.Registry;

public sealed class ApplicationRegistry(IApplicationRegistry registry)
{
    public Task<long?> FindActiveScopeIdAsync(
        string applicationSlug, string environmentCode, CancellationToken cancellationToken = default) =>
        registry.FindActiveScopeIdAsync(
            RegistryIdentifier.Normalize(applicationSlug, nameof(applicationSlug)),
            RegistryIdentifier.Normalize(environmentCode, nameof(environmentCode)),
            cancellationToken);
}
