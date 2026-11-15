using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Infrastructure.Persistence;

internal sealed class MonitoredApplicationConfiguration : IEntityTypeConfiguration<MonitoredApplication>
{
    public void Configure(EntityTypeBuilder<MonitoredApplication> entity)
    {
        entity.ToTable("Applications");
        entity.HasKey(application => application.ApplicationId);
        entity.Property(application => application.Slug)
            .HasMaxLength(MonitoredApplication.SlugMaxLength)
            .IsUnicode(false)
            .UseCollation("Latin1_General_100_CI_AS")
            .IsRequired();
        entity.HasIndex(application => application.Slug).IsUnique();
        entity.Property(application => application.DisplayName)
            .HasMaxLength(MonitoredApplication.DisplayNameMaxLength)
            .IsRequired();
        entity.Property(application => application.ArchivedUtc)
            .HasColumnType("datetime2")
            .HasConversion(
                value => value,
                value => value.HasValue ? DateTime.SpecifyKind(value.Value, DateTimeKind.Utc) : null);
    }
}

internal sealed class DeploymentEnvironmentConfiguration : IEntityTypeConfiguration<DeploymentEnvironment>
{
    public void Configure(EntityTypeBuilder<DeploymentEnvironment> entity)
    {
        entity.ToTable("Environments");
        entity.HasKey(environment => environment.EnvironmentId);
        entity.Property(environment => environment.Code)
            .HasMaxLength(DeploymentEnvironment.CodeMaxLength)
            .IsUnicode(false)
            .UseCollation("Latin1_General_100_CI_AS")
            .IsRequired();
        entity.HasIndex(environment => environment.Code).IsUnique();
        entity.Property(environment => environment.DisplayName)
            .HasMaxLength(DeploymentEnvironment.DisplayNameMaxLength)
            .IsRequired();
    }
}

internal sealed class ApplicationEnvironmentConfiguration : IEntityTypeConfiguration<ApplicationEnvironment>
{
    public void Configure(EntityTypeBuilder<ApplicationEnvironment> entity)
    {
        entity.ToTable("ApplicationEnvironments");
        entity.HasKey(scope => scope.ApplicationEnvironmentId);
        entity.HasOne(scope => scope.Application)
            .WithMany()
            .HasForeignKey(scope => scope.ApplicationId)
            .OnDelete(DeleteBehavior.NoAction);
        entity.HasOne(scope => scope.Environment)
            .WithMany()
            .HasForeignKey(scope => scope.EnvironmentId)
            .OnDelete(DeleteBehavior.NoAction);
        entity.HasIndex(scope => new { scope.ApplicationId, scope.EnvironmentId }).IsUnique();
        entity.HasIndex(scope => scope.EnvironmentId);
    }
}
