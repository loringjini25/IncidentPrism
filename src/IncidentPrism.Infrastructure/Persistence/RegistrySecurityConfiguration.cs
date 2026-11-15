using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Infrastructure.Persistence;

internal sealed class RegistrySecurityConfiguration :
    IEntityTypeConfiguration<RegistryIdentity>,
    IEntityTypeConfiguration<RegistryRole>,
    IEntityTypeConfiguration<RegistryUserRole>,
    IEntityTypeConfiguration<RegistryAccessGrant>,
    IEntityTypeConfiguration<RegistryAuditRecord>
{
    public void Configure(EntityTypeBuilder<RegistryIdentity> entity)
    {
        entity.ToTable("Users");
        entity.HasKey(user => user.UserId);
        entity.Property(user => user.Issuer).HasMaxLength(ExternalIdentity.MaxLength).UseCollation("Latin1_General_100_BIN2");
        entity.Property(user => user.Subject).HasMaxLength(ExternalIdentity.MaxLength).UseCollation("Latin1_General_100_BIN2");
        entity.HasIndex(user => new { user.Issuer, user.Subject }).IsUnique();
        entity.Property(user => user.DisplayName).HasMaxLength(200);
        entity.Property(user => user.DisabledUtc).HasColumnType("datetime2");
    }

    public void Configure(EntityTypeBuilder<RegistryRole> entity)
    {
        entity.ToTable("Roles");
        entity.HasKey(role => role.RoleId);
        entity.Property(role => role.RoleId).ValueGeneratedNever();
        entity.Property(role => role.Code).HasMaxLength(32).IsUnicode(false);
        entity.HasIndex(role => role.Code).IsUnique();
        entity.HasData(
            new RegistryRole { RoleId = RegistryRoles.Admin, Code = "Admin" },
            new RegistryRole { RoleId = RegistryRoles.Viewer, Code = "Viewer" },
            new RegistryRole { RoleId = RegistryRoles.Responder, Code = "Responder" });
    }

    public void Configure(EntityTypeBuilder<RegistryUserRole> entity)
    {
        entity.ToTable("UserRoles", table => table.HasCheckConstraint("CK_UserRoles_Admin", "[RoleId] = 1"));
        entity.HasKey(role => new { role.UserId, role.RoleId });
        entity.HasOne<RegistryIdentity>().WithMany().HasForeignKey(role => role.UserId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<RegistryRole>().WithMany().HasForeignKey(role => role.RoleId).OnDelete(DeleteBehavior.NoAction);
    }

    public void Configure(EntityTypeBuilder<RegistryAccessGrant> entity)
    {
        entity.ToTable("ApplicationAccessGrants", table =>
            table.HasCheckConstraint("CK_ApplicationAccessGrants_ScopedRole", "[RoleId] IN (2, 3)"));
        entity.HasKey(grant => new { grant.UserId, grant.ApplicationEnvironmentId, grant.RoleId });
        entity.HasIndex(grant => new { grant.ApplicationEnvironmentId, grant.UserId });
        entity.HasOne<RegistryIdentity>().WithMany().HasForeignKey(grant => grant.UserId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<ApplicationEnvironment>().WithMany().HasForeignKey(grant => grant.ApplicationEnvironmentId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<RegistryRole>().WithMany().HasForeignKey(grant => grant.RoleId).OnDelete(DeleteBehavior.NoAction);
    }

    public void Configure(EntityTypeBuilder<RegistryAuditRecord> entity)
    {
        entity.ToTable("AuditRecords");
        entity.HasKey(record => record.AuditId);
        entity.Property(record => record.Action).HasMaxLength(64).IsUnicode(false);
        entity.Property(record => record.ResourceType).HasMaxLength(40).IsUnicode(false);
        entity.Property(record => record.Outcome).HasMaxLength(20).IsUnicode(false);
        entity.Property(record => record.OccurredUtc).HasColumnType("datetime2");
        entity.HasIndex(record => new { record.ActorUserId, record.OccurredUtc });
        entity.HasIndex(record => new { record.ApplicationEnvironmentId, record.OccurredUtc });
        entity.HasOne<RegistryIdentity>().WithMany().HasForeignKey(record => record.ActorUserId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<ApplicationEnvironment>().WithMany().HasForeignKey(record => record.ApplicationEnvironmentId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<RegistryRole>().WithMany().HasForeignKey(record => record.RoleId).OnDelete(DeleteBehavior.NoAction);
    }
}
