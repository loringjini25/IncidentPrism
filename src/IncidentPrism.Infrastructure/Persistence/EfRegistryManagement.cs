using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Infrastructure.Persistence;

internal sealed class EfRegistryManagement(OpsPilotDbContext database, TimeProvider clock) :
    IRegistryManagementStore, IRegistryIdentityStore
{
    private IQueryable<RegistryIdentity> Identity(ExternalIdentity identity) =>
        database.Set<RegistryIdentity>().Where(user => user.Issuer == identity.Issuer && user.Subject == identity.Subject);

    public Task<RegistryActor?> FindActorAsync(ExternalIdentity identity, CancellationToken cancellationToken) =>
        Identity(identity).Where(user => user.DisabledUtc == null)
            .Select(user => new RegistryActor(user.UserId, user.DisplayName,
                database.Set<RegistryUserRole>().Any(role => role.UserId == user.UserId && role.RoleId == RegistryRoles.Admin)))
            .SingleOrDefaultAsync(cancellationToken);

    public async Task RegisterSignInAsync(ExternalIdentity identity, string? displayName, CancellationToken cancellationToken)
    {
        if (await Identity(identity).AnyAsync(cancellationToken))
        {
            return;
        }

        var name = string.IsNullOrWhiteSpace(displayName) ? "IncidentPrism user" : displayName.Trim();
        var user = new RegistryIdentity
        {
            Issuer = identity.Issuer,
            Subject = identity.Subject,
            DisplayName = name.Length > 200 ? name[..200] : name
        };
        database.Add(user);
        try
        {
            await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
            await database.SaveChangesAsync(cancellationToken);
            AddAudit(user.UserId, "IdentityRegistered", "User", user.UserId);
            await database.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (IsDuplicate(error) && user.UserId == 0)
        {
            database.Entry(user).State = EntityState.Detached;
        }
    }

    private IQueryable<ApplicationEnvironment> VisibleScopes(RegistryActor actor)
    {
        var scopes = database.ApplicationEnvironments.AsNoTracking();
        return actor.IsAdmin ? scopes : scopes.Where(scope => scope.Application.ArchivedUtc == null
            && database.Set<RegistryAccessGrant>().Any(grant => grant.UserId == actor.UserId
                && grant.ApplicationEnvironmentId == scope.ApplicationEnvironmentId));
    }

    private IQueryable<MonitoredApplication> VisibleApplications(RegistryActor actor) =>
        database.Applications.AsNoTracking().Where(application => actor.IsAdmin ||
            VisibleScopes(actor).Any(scope => scope.ApplicationId == application.ApplicationId));

    public async Task<IReadOnlyList<ApplicationSummary>> ListApplicationsAsync(RegistryActor actor, CancellationToken token) =>
        await VisibleApplications(actor).OrderBy(application => application.Slug)
            .Select(application => new ApplicationSummary(application.ApplicationId, application.Slug,
                application.DisplayName, application.ArchivedUtc)).ToListAsync(token);

    public async Task<ApplicationDetails?> FindApplicationAsync(RegistryActor actor, long id, CancellationToken token)
    {
        var application = await VisibleApplications(actor).Where(application => application.ApplicationId == id)
            .Select(application => new ApplicationSummary(application.ApplicationId, application.Slug,
                application.DisplayName, application.ArchivedUtc)).SingleOrDefaultAsync(token);
        if (application is null)
        {
            return null;
        }

        var scopes = await VisibleScopes(actor).Where(scope => scope.ApplicationId == id)
            .OrderBy(scope => scope.Environment.Code)
            .Select(scope => new ScopeSummary(scope.ApplicationEnvironmentId, scope.EnvironmentId,
                scope.Environment.Code, scope.Environment.DisplayName)).ToListAsync(token);

        return !actor.IsAdmin && scopes.Count == 0 ? null : new ApplicationDetails(application, scopes);
    }

    public async Task<IReadOnlyList<EnvironmentSummary>> ListEnvironmentsAsync(RegistryActor actor, CancellationToken token) =>
        await database.Environments.Where(environment => actor.IsAdmin ||
                VisibleScopes(actor).Any(scope => scope.EnvironmentId == environment.EnvironmentId))
            .OrderBy(environment => environment.Code)
            .Select(environment => new EnvironmentSummary(environment.EnvironmentId, environment.Code, environment.DisplayName))
            .ToListAsync(token);

    public async Task<IReadOnlyList<RegistryUser>> ListUsersAsync(CancellationToken token) =>
        await database.Set<RegistryIdentity>().Where(user => user.DisabledUtc == null)
            .OrderBy(user => user.DisplayName).ThenBy(user => user.UserId)
            .Select(user => new RegistryUser(user.UserId, user.DisplayName)).ToListAsync(token);

    public async Task<IReadOnlyList<ScopeGrant>> ListGrantsAsync(long scopeId, CancellationToken token)
    {
        await RequireScopeAsync(scopeId, token);
        return await (
            from grant in database.Set<RegistryAccessGrant>()
            join user in database.Set<RegistryIdentity>() on grant.UserId equals user.UserId
            where grant.ApplicationEnvironmentId == scopeId
            orderby user.DisplayName, grant.UserId, grant.RoleId
            select new ScopeGrant(user.UserId, user.DisplayName, grant.RoleId)).ToListAsync(token);
    }

    public async Task<ApplicationSummary> CreateApplicationAsync(long actorId, MonitoredApplication application, CancellationToken token)
    {
        await MutateAsync(actorId, async () =>
        {
            database.Add(application);
            await database.SaveChangesAsync(token);
            AddAudit(actorId, "ApplicationRegistered", "Application", application.ApplicationId);
        }, token);

        return new ApplicationSummary(application.ApplicationId, application.Slug, application.DisplayName, application.ArchivedUtc);
    }

    public Task UpdateApplicationAsync(long actorId, long id, string displayName, CancellationToken token) =>
        MutateAsync(actorId, async () =>
        {
            var application = await RequireApplicationAsync(id, token);
            RequireActive(application.ArchivedUtc);
            application.Rename(displayName);
            AddAudit(actorId, "ApplicationUpdated", "Application", id);
        }, token);

    public Task ArchiveApplicationAsync(long actorId, long id, CancellationToken token) =>
        MutateAsync(actorId, async () =>
        {
            var application = await RequireApplicationAsync(id, token);
            if (application.ArchivedUtc is null)
            {
                application.Archive(clock.GetUtcNow());
                AddAudit(actorId, "ApplicationArchived", "Application", id);
            }
        }, token);

    public async Task<EnvironmentSummary> CreateEnvironmentAsync(long actorId, DeploymentEnvironment environment, CancellationToken token)
    {
        await MutateAsync(actorId, async () =>
        {
            database.Add(environment);
            await database.SaveChangesAsync(token);
            AddAudit(actorId, "EnvironmentCreated", "Environment", environment.EnvironmentId);
        }, token);

        return new EnvironmentSummary(environment.EnvironmentId, environment.Code, environment.DisplayName);
    }

    public Task UpdateEnvironmentAsync(long actorId, long id, string displayName, CancellationToken token) =>
        MutateAsync(actorId, async () =>
        {
            var environment = await RequireEnvironmentAsync(id, token);
            environment.Rename(displayName);
            AddAudit(actorId, "EnvironmentUpdated", "Environment", id);
        }, token);

    public async Task<long> AssociateAsync(long actorId, long id, long environmentId, CancellationToken token)
    {
        var scope = new ApplicationEnvironment(id, environmentId);
        await MutateAsync(actorId, async () =>
        {
            var application = await RequireApplicationAsync(id, token);
            RequireActive(application.ArchivedUtc);
            await RequireEnvironmentAsync(environmentId, token);
            database.Add(scope);
            await database.SaveChangesAsync(token);
            AddAudit(actorId, "EnvironmentAssociated", "Application", id, scope.ApplicationEnvironmentId);
        }, token);
        return scope.ApplicationEnvironmentId;
    }

    public Task GrantAsync(long actorId, long scopeId, long userId, int roleId, CancellationToken token) =>
        MutateAsync(actorId, async () =>
        {
            var scope = await database.ApplicationEnvironments.Where(scope => scope.ApplicationEnvironmentId == scopeId)
                .Select(scope => new { scope.Application.ArchivedUtc }).SingleOrDefaultAsync(token)
                ?? throw Missing("Scope");
            RequireActive(scope.ArchivedUtc);
            if (!await database.Set<RegistryIdentity>().AnyAsync(user => user.UserId == userId && user.DisabledUtc == null, token))
            {
                throw Missing("User");
            }

            database.Add(new RegistryAccessGrant { UserId = userId, ApplicationEnvironmentId = scopeId, RoleId = roleId });
            AddAudit(actorId, "AccessGranted", "User", userId, scopeId, roleId);
        }, token);

    public Task RevokeAsync(long actorId, long scopeId, long userId, int roleId, CancellationToken token) =>
        MutateAsync(actorId, async () =>
        {
            var grant = await database.Set<RegistryAccessGrant>().FindAsync([userId, scopeId, roleId], token)
                ?? throw Missing("Grant");
            database.Remove(grant);
            AddAudit(actorId, "AccessRevoked", "User", userId, scopeId, roleId);
        }, token);

    private async Task MutateAsync(long actorId, Func<Task> operation, CancellationToken token)
    {
        try
        {
            await using var transaction = await database.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            var isAdmin = await database.Set<RegistryUserRole>().AnyAsync(role =>
                role.UserId == actorId && role.RoleId == RegistryRoles.Admin &&
                database.Set<RegistryIdentity>().Any(user => user.UserId == actorId && user.DisabledUtc == null), token);
            if (!isAdmin)
            {
                throw new RegistryException(RegistryFailure.Forbidden, "Platform administrator access is required.");
            }

            await operation();
            await database.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
        }
        catch (DbUpdateException error) when (IsDuplicate(error))
        {
            throw new RegistryException(RegistryFailure.Conflict, "A record with these identifiers already exists.");
        }
        catch (Exception error) when (error is SqlException { Number: 1205 }
            || error.InnerException is SqlException { Number: 1205 })
        {
            throw new RegistryException(RegistryFailure.Conflict, "A concurrent change interrupted this operation. Retry.");
        }
    }

    private void AddAudit(long actorId, string action, string resourceType, long resourceId, long? scopeId = null, int? roleId = null) =>
        database.Add(new RegistryAuditRecord
        {
            ActorUserId = actorId,
            ApplicationEnvironmentId = scopeId,
            RoleId = roleId,
            Action = action,
            ResourceType = resourceType,
            ResourceId = resourceId,
            Outcome = "Succeeded",
            OccurredUtc = clock.GetUtcNow().UtcDateTime
        });

    private async Task<MonitoredApplication> RequireApplicationAsync(long id, CancellationToken token) =>
        await database.Applications.FindAsync([id], token) ?? throw Missing("Application");

    private async Task<DeploymentEnvironment> RequireEnvironmentAsync(long id, CancellationToken token) =>
        await database.Environments.FindAsync([id], token) ?? throw Missing("Environment");

    private async Task RequireScopeAsync(long id, CancellationToken token)
    {
        if (!await database.ApplicationEnvironments.AnyAsync(scope => scope.ApplicationEnvironmentId == id, token))
        {
            throw Missing("Scope");
        }
    }

    private static RegistryException Missing(string resource) =>
        new(RegistryFailure.NotFound, $"{resource} not found.");

    private static bool IsDuplicate(DbUpdateException error) =>
        error.InnerException is SqlException { Number: 2601 or 2627 };

    private static void RequireActive(DateTime? archivedUtc)
    {
        if (archivedUtc is not null)
        {
            throw new RegistryException(RegistryFailure.Conflict, "The application is archived.");
        }
    }
}
