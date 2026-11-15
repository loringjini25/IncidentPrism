using IncidentPrism.Application.Access;

namespace IncidentPrism.Application.Registry;

public sealed record ApplicationSummary(long ApplicationId, string Slug, string DisplayName, DateTime? ArchivedUtc);
public sealed record EnvironmentSummary(long EnvironmentId, string Code, string DisplayName);
public sealed record ScopeSummary(long ApplicationEnvironmentId, long EnvironmentId, string Code, string DisplayName);
public sealed record ApplicationDetails(ApplicationSummary Application, IReadOnlyList<ScopeSummary> Scopes);

public enum RegistryFailure { Forbidden, NotFound, Conflict }

public sealed class RegistryException(RegistryFailure failure, string message) : Exception(message)
{
    public RegistryFailure Failure { get; } = failure;
}

public interface IRegistryManagementStore
{
    Task<IReadOnlyList<ApplicationSummary>> ListApplicationsAsync(RegistryActor actor, CancellationToken token);
    Task<ApplicationDetails?> FindApplicationAsync(RegistryActor actor, long id, CancellationToken token);
    Task<IReadOnlyList<EnvironmentSummary>> ListEnvironmentsAsync(RegistryActor actor, CancellationToken token);
    Task<IReadOnlyList<RegistryUser>> ListUsersAsync(CancellationToken token);
    Task<IReadOnlyList<ScopeGrant>> ListGrantsAsync(long scopeId, CancellationToken token);
    Task<ApplicationSummary> CreateApplicationAsync(long actorId, MonitoredApplication application, CancellationToken token);
    Task UpdateApplicationAsync(long actorId, long id, string displayName, CancellationToken token);
    Task ArchiveApplicationAsync(long actorId, long id, CancellationToken token);
    Task<EnvironmentSummary> CreateEnvironmentAsync(long actorId, DeploymentEnvironment environment, CancellationToken token);
    Task UpdateEnvironmentAsync(long actorId, long id, string displayName, CancellationToken token);
    Task<long> AssociateAsync(long actorId, long id, long environmentId, CancellationToken token);
    Task GrantAsync(long actorId, long scopeId, long userId, int roleId, CancellationToken token);
    Task RevokeAsync(long actorId, long scopeId, long userId, int roleId, CancellationToken token);
}

public sealed class RegistryManagement(ICurrentRegistryActor currentActor, IRegistryManagementStore store)
{
    public async Task<IReadOnlyList<ApplicationSummary>> ListApplicationsAsync(CancellationToken token) =>
        await store.ListApplicationsAsync(await RequireActorAsync(token), token);

    public async Task<ApplicationDetails> GetApplicationAsync(long id, CancellationToken token) =>
        await store.FindApplicationAsync(await RequireActorAsync(token), id, token)
            ?? throw new RegistryException(RegistryFailure.NotFound, "Application not found.");

    public async Task<IReadOnlyList<EnvironmentSummary>> ListEnvironmentsAsync(CancellationToken token) =>
        await store.ListEnvironmentsAsync(await RequireActorAsync(token), token);

    public async Task<IReadOnlyList<RegistryUser>> ListUsersAsync(CancellationToken token)
    {
        await RequireAdminAsync(token);
        return await store.ListUsersAsync(token);
    }

    public async Task<IReadOnlyList<ScopeGrant>> ListGrantsAsync(long scopeId, CancellationToken token)
    {
        await RequireAdminAsync(token);
        return await store.ListGrantsAsync(scopeId, token);
    }

    public async Task<ApplicationSummary> CreateApplicationAsync(string slug, string displayName, CancellationToken token) =>
        await store.CreateApplicationAsync(await RequireAdminAsync(token), new MonitoredApplication(slug, displayName), token);

    public async Task UpdateApplicationAsync(long id, string displayName, CancellationToken token) =>
        await store.UpdateApplicationAsync(await RequireAdminAsync(token), id, displayName, token);

    public async Task ArchiveApplicationAsync(long id, CancellationToken token) =>
        await store.ArchiveApplicationAsync(await RequireAdminAsync(token), id, token);

    public async Task<EnvironmentSummary> CreateEnvironmentAsync(string code, string displayName, CancellationToken token) =>
        await store.CreateEnvironmentAsync(await RequireAdminAsync(token), new DeploymentEnvironment(code, displayName), token);

    public async Task UpdateEnvironmentAsync(long id, string displayName, CancellationToken token) =>
        await store.UpdateEnvironmentAsync(await RequireAdminAsync(token), id, displayName, token);

    public async Task<long> AssociateAsync(long id, long environmentId, CancellationToken token) =>
        await store.AssociateAsync(await RequireAdminAsync(token), id, environmentId, token);

    public async Task GrantAsync(long scopeId, long userId, int roleId, CancellationToken token)
    {
        var actorId = await RequireAdminAsync(token);
        ValidateScopedRole(roleId);
        await store.GrantAsync(actorId, scopeId, userId, roleId, token);
    }

    public async Task RevokeAsync(long scopeId, long userId, int roleId, CancellationToken token)
    {
        var actorId = await RequireAdminAsync(token);
        ValidateScopedRole(roleId);
        await store.RevokeAsync(actorId, scopeId, userId, roleId, token);
    }

    private async Task<RegistryActor> RequireActorAsync(CancellationToken token) =>
        await currentActor.GetAsync(token)
            ?? throw new RegistryException(RegistryFailure.Forbidden, "Registry access is unavailable for this identity.");

    private async Task<long> RequireAdminAsync(CancellationToken token)
    {
        var actor = await RequireActorAsync(token);
        if (!actor.IsAdmin)
        {
            throw new RegistryException(RegistryFailure.Forbidden, "Platform administrator access is required.");
        }

        return actor.UserId;
    }

    private static void ValidateScopedRole(int roleId)
    {
        if (!RegistryRoles.IsScoped(roleId))
        {
            throw new ArgumentException("Select Viewer or Responder.", nameof(roleId));
        }
    }
}
