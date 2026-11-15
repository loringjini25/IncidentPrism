using System.Data;
using System.Security.Cryptography;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Infrastructure.Persistence;

internal sealed class EfServiceRegistry(OpsPilotDbContext db, TimeProvider clock) : IServiceRegistry
{
    private IQueryable<ServiceRegistration> Services => db.Set<ServiceRegistration>();

    public Task<bool> CanReadScopeAsync(RegistryActor actor, long scopeId, CancellationToken token) =>
        db.ApplicationEnvironments.AnyAsync(scope => scope.ApplicationEnvironmentId == scopeId
            && (actor.IsAdmin || (scope.Application.ArchivedUtc == null &&
                db.Set<RegistryAccessGrant>().Any(grant => grant.UserId == actor.UserId
                    && grant.ApplicationEnvironmentId == scopeId))), token);

    public async Task<IReadOnlyList<MonitoredService>> ListAsync(long scopeId, CancellationToken token) =>
        await Services.Where(service => service.ApplicationEnvironmentId == scopeId)
            .OrderBy(service => service.Namespace).ThenBy(service => service.Name)
            .Select(service => new MonitoredService(service.ServiceRegistrationId, service.ApplicationEnvironmentId,
                service.Namespace, service.Name, service.Enabled)).ToListAsync(token);

    public Task<ProducerBinding?> ResolveProducerAsync(string credentialHash, CancellationToken token) =>
        Services.Where(service => service.CredentialHash == credentialHash && service.Enabled
            && service.Scope.Application.ArchivedUtc == null)
            .Select(service => new ProducerBinding(new MonitoredService(service.ServiceRegistrationId,
                service.ApplicationEnvironmentId, service.Namespace, service.Name, service.Enabled),
                service.Scope.Environment.Code)).SingleOrDefaultAsync(token);

    public async Task<ProducerRegistration> CreateAsync(long actorId, long scopeId, string serviceNamespace, string name, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await RequireAdminAndScopeAsync(actorId, scopeId, true, token);
        var secret = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
        var service = new ServiceRegistration { ApplicationEnvironmentId = scopeId, Namespace = serviceNamespace,
            Name = name, CredentialHash = ProducerCredential.Hash(secret) };
        db.Add(service);
        await SaveAsync(token);
        Audit(actorId, service, "ServiceRegistered");
        await SaveAsync(token);
        await transaction.CommitAsync(token);
        return new ProducerRegistration(new(service.ServiceRegistrationId, scopeId, serviceNamespace, name, true), secret);
    }

    public async Task SetEnabledAsync(long actorId, long scopeId, long serviceId, bool enabled, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await RequireAdminAndScopeAsync(actorId, scopeId, enabled, token);
        var service = await Services.SingleOrDefaultAsync(item =>
            item.ApplicationEnvironmentId == scopeId && item.ServiceRegistrationId == serviceId, token)
            ?? throw new RegistryException(RegistryFailure.NotFound, "Service not found.");
        if (service.Enabled != enabled)
        {
            service.Enabled = enabled;
            Audit(actorId, service, enabled ? "ServiceEnabled" : "ServiceDisabled");
            await SaveAsync(token);
        }
        await transaction.CommitAsync(token);
    }

    private async Task RequireAdminAndScopeAsync(long actorId, long scopeId, bool active, CancellationToken token)
    {
        if (!await db.Set<RegistryUserRole>().AnyAsync(role => role.UserId == actorId && role.RoleId == RegistryRoles.Admin
            && db.Set<RegistryIdentity>().Any(user => user.UserId == actorId && user.DisabledUtc == null), token))
            throw new RegistryException(RegistryFailure.Forbidden, "Platform administrator access is required.");
        if (!await db.ApplicationEnvironments.AnyAsync(scope => scope.ApplicationEnvironmentId == scopeId
            && (!active || scope.Application.ArchivedUtc == null), token))
            throw new RegistryException(RegistryFailure.NotFound, "Scope not found or archived.");
    }

    private async Task SaveAsync(CancellationToken token)
    {
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is SqlException { Number: 2601 or 2627 or 1205 })
        {
            throw new RegistryException(RegistryFailure.Conflict, "The service already exists or a concurrent change occurred.");
        }
    }

    private void Audit(long actorId, ServiceRegistration service, string action) => db.Add(new RegistryAuditRecord
    {
        ActorUserId = actorId, ApplicationEnvironmentId = service.ApplicationEnvironmentId,
        Action = action, ResourceType = "ServiceRegistration", ResourceId = service.ServiceRegistrationId,
        Outcome = "Succeeded", OccurredUtc = clock.GetUtcNow().UtcDateTime
    });
}

public static class ProducerCredential
{
    public static string Hash(string secret) =>
        Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(secret)));
}
