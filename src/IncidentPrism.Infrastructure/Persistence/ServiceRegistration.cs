using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Infrastructure.Persistence;

internal sealed class ServiceRegistration
{
    public long ServiceRegistrationId { get; set; }
    public long ApplicationEnvironmentId { get; init; }
    public ApplicationEnvironment Scope { get; private set; } = null!;
    public required string Namespace { get; init; }
    public required string Name { get; init; }
    public required string CredentialHash { get; init; }
    public bool Enabled { get; set; } = true;
}

internal sealed class ServiceRegistrationConfiguration : IEntityTypeConfiguration<ServiceRegistration>
{
    public void Configure(EntityTypeBuilder<ServiceRegistration> entity)
    {
        entity.ToTable("ServiceRegistrations");
        entity.HasKey(service => service.ServiceRegistrationId);
        entity.Property(service => service.Namespace).HasMaxLength(64).IsUnicode(false);
        entity.Property(service => service.Name).HasMaxLength(64).IsUnicode(false);
        entity.Property(service => service.CredentialHash).HasMaxLength(64).IsFixedLength().IsUnicode(false);
        entity.HasIndex(service => service.CredentialHash).IsUnique();
        entity.HasIndex(service => new { service.ApplicationEnvironmentId, service.Namespace, service.Name }).IsUnique();
        entity.HasOne(service => service.Scope).WithMany().HasForeignKey(service => service.ApplicationEnvironmentId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
