namespace IncidentPrism.Application.Registry;

public sealed class DeploymentEnvironment
{
    public const int CodeMaxLength = RegistryIdentifier.MaxLength;
    public const int DisplayNameMaxLength = 200;

    public long EnvironmentId { get; private set; }
    public string Code { get; private set; }
    public string DisplayName { get; private set; } = null!;

    public DeploymentEnvironment(string code, string displayName)
    {
        Code = RegistryIdentifier.Normalize(code, nameof(code));
        Rename(displayName);
    }

    public void Rename(string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        var trimmed = displayName.Trim();
        if (trimmed.Length > DisplayNameMaxLength)
        {
            throw new ArgumentException("Use a display name of at most 200 characters.", nameof(displayName));
        }
        DisplayName = trimmed;
    }
}
