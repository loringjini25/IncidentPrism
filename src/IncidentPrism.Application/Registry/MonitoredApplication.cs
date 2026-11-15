namespace IncidentPrism.Application.Registry;

public sealed class MonitoredApplication
{
    public const int SlugMaxLength = RegistryIdentifier.MaxLength;
    public const int DisplayNameMaxLength = 200;

    public long ApplicationId { get; private set; }
    public string Slug { get; private set; }
    public string DisplayName { get; private set; } = null!;
    public DateTime? ArchivedUtc { get; private set; }

    public MonitoredApplication(string slug, string displayName)
    {
        Slug = RegistryIdentifier.Normalize(slug, nameof(slug));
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

    public void Archive(DateTimeOffset archivedAt) => ArchivedUtc ??= archivedAt.UtcDateTime;
}
