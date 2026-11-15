namespace IncidentPrism.Application.Access;

public static class RegistryRoles
{
    public const int Admin = 1;
    public const int Viewer = 2;
    public const int Responder = 3;

    public static bool IsScoped(int roleId) => roleId is Viewer or Responder;
}

public sealed record ExternalIdentity(string Issuer, string Subject)
{
    public const int MaxLength = 256;

    public static bool IsValid(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= MaxLength && value == value.Trim();
}

public sealed record RegistryActor(long UserId, string DisplayName, bool IsAdmin);
public sealed record RegistryUser(long UserId, string DisplayName);
public sealed record ScopeGrant(long UserId, string DisplayName, int RoleId);

public interface IRegistryIdentityStore
{
    Task<RegistryActor?> FindActorAsync(ExternalIdentity identity, CancellationToken cancellationToken);
    Task RegisterSignInAsync(ExternalIdentity identity, string? displayName, CancellationToken cancellationToken);
}

public interface ICurrentRegistryActor
{
    Task<RegistryActor?> GetAsync(CancellationToken cancellationToken);
}
