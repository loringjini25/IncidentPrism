namespace IncidentPrism.Infrastructure.Persistence;

internal sealed class RegistryIdentity
{
    public long UserId { get; set; }
    public required string Issuer { get; init; }
    public required string Subject { get; init; }
    public required string DisplayName { get; init; }
    public DateTime? DisabledUtc { get; set; }
}

internal sealed class RegistryRole
{
    public int RoleId { get; init; }
    public required string Code { get; init; }
}

internal sealed class RegistryUserRole
{
    public long UserId { get; init; }
    public int RoleId { get; init; }
}

internal sealed class RegistryAccessGrant
{
    public long UserId { get; init; }
    public long ApplicationEnvironmentId { get; init; }
    public int RoleId { get; init; }
}

internal sealed class RegistryAuditRecord
{
    public long AuditId { get; set; }
    public long? ActorUserId { get; init; }
    public long? ApplicationEnvironmentId { get; init; }
    public int? RoleId { get; init; }
    public required string Action { get; init; }
    public required string ResourceType { get; init; }
    public long ResourceId { get; init; }
    public required string Outcome { get; init; }
    public DateTime OccurredUtc { get; init; }
}
