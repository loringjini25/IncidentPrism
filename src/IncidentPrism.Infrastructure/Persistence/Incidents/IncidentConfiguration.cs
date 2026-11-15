using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Infrastructure.Persistence.Incidents;

internal sealed class IncidentConfiguration :
    IEntityTypeConfiguration<Incident>, IEntityTypeConfiguration<IncidentEvent>,
    IEntityTypeConfiguration<IncidentStatusHistory>, IEntityTypeConfiguration<IncidentEvidence>,
    IEntityTypeConfiguration<DetectionProgress>, IEntityTypeConfiguration<DetectionRuleOverride>
{
    private static readonly ValueConverter<DateTimeOffset, DateTime> Utc = new(
        value => value.UtcDateTime, value => new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc)));

    public void Configure(EntityTypeBuilder<Incident> entity)
    {
        entity.ToTable("Incidents", table =>
        {
            table.HasCheckConstraint("CK_Incidents_StatusSeverity", "[Status] BETWEEN 0 AND 3 AND [Severity] BETWEEN 0 AND 3");
            table.HasCheckConstraint("CK_Incidents_Resolution", "([Status] = 3 AND [ResolvedUtc] IS NOT NULL) OR ([Status] <> 3 AND [ResolvedUtc] IS NULL)");
            table.HasCheckConstraint("CK_Incidents_Origin", "([Origin] = 0 AND [Rule] IS NULL AND [Fingerprint] IS NULL) OR ([Origin] = 1 AND [Rule] BETWEEN 1 AND 4 AND [Rule] IS NOT NULL AND [Fingerprint] IS NOT NULL)");
        });
        entity.Property(item => item.Title).HasMaxLength(160);
        entity.Property(item => item.Description).HasMaxLength(2000);
        entity.Property(item => item.Fingerprint).HasMaxLength(64).IsUnicode(false);
        entity.Property(item => item.OpenedUtc).HasConversion(Utc).HasColumnType("datetime2");
        entity.Property(item => item.UpdatedUtc).HasConversion(Utc).HasColumnType("datetime2");
        entity.Property(item => item.ResolvedUtc).HasConversion(Utc).HasColumnType("datetime2");
        entity.Property(item => item.Version).IsRowVersion();
        entity.HasOne(item => item.Scope).WithMany().HasForeignKey(item => item.ScopeId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne(item => item.Service).WithMany().HasForeignKey(item => item.ServiceId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne(item => item.Assignee).WithMany().HasForeignKey(item => item.AssignedUserId).OnDelete(DeleteBehavior.NoAction);
        entity.HasIndex(item => new { item.ScopeId, item.Status, item.UpdatedUtc });
        entity.HasIndex(item => new { item.ScopeId, item.UpdatedUtc });
        entity.HasIndex(item => new { item.AssignedUserId, item.Status, item.UpdatedUtc });
        entity.HasIndex(item => new { item.ScopeId, item.Rule, item.Fingerprint }).IsUnique()
            .HasFilter("[Status] <> 3 AND [Origin] = 1");
    }

    public void Configure(EntityTypeBuilder<IncidentEvent> entity)
    {
        entity.ToTable("IncidentEvents");
        entity.Property(item => item.Kind).HasMaxLength(32).IsUnicode(false);
        entity.Property(item => item.Note).HasMaxLength(1000);
        entity.Property(item => item.OccurrenceKey).HasMaxLength(64).IsUnicode(false);
        entity.Property(item => item.OccurredUtc).HasConversion(Utc).HasColumnType("datetime2");
        entity.HasOne(item => item.Incident).WithMany().HasForeignKey(item => item.IncidentId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne(item => item.Actor).WithMany().HasForeignKey(item => item.ActorId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne(item => item.Assignee).WithMany().HasForeignKey(item => item.AssignedUserId).OnDelete(DeleteBehavior.NoAction);
        entity.HasIndex(item => new { item.IncidentId, item.Id });
        entity.HasIndex(item => item.OccurrenceKey).IsUnique().HasFilter("[OccurrenceKey] IS NOT NULL");
    }

    public void Configure(EntityTypeBuilder<IncidentStatusHistory> entity)
    {
        entity.ToTable("IncidentStatusHistory", table => table.HasCheckConstraint("CK_IncidentStatusHistory_Status",
            "([From] IS NULL OR [From] BETWEEN 0 AND 3) AND [To] BETWEEN 0 AND 3"));
        entity.HasKey(item => item.IncidentEventId);
        entity.HasOne<IncidentEvent>().WithOne(item => item.Transition).HasForeignKey<IncidentStatusHistory>(item => item.IncidentEventId)
            .OnDelete(DeleteBehavior.NoAction);
    }

    public void Configure(EntityTypeBuilder<IncidentEvidence> entity)
    {
        entity.ToTable("IncidentEvidenceReferences");
        entity.Property(item => item.Provider).HasMaxLength(16).IsUnicode(false);
        entity.Property(item => item.Signal).HasMaxLength(16).IsUnicode(false);
        entity.Property(item => item.SourceId).HasMaxLength(100).IsUnicode(false);
        entity.Property(item => item.TraceId).HasMaxLength(32).IsUnicode(false);
        entity.Property(item => item.SpanId).HasMaxLength(16).IsUnicode(false);
        entity.Property(item => item.Excerpt).HasMaxLength(160);
        entity.Property(item => item.ObservedUtc).HasConversion(Utc).HasColumnType("datetime2");
        entity.HasOne(item => item.Incident).WithMany().HasForeignKey(item => item.IncidentId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<ApplicationEnvironment>().WithMany().HasForeignKey(item => item.SourceScopeId).OnDelete(DeleteBehavior.NoAction);
        entity.HasIndex(item => new { item.IncidentId, item.SourceScopeId, item.Provider, item.Signal, item.SourceId }).IsUnique();
        entity.HasIndex(item => new { item.IncidentId, item.Id });
    }

    public void Configure(EntityTypeBuilder<DetectionProgress> entity)
    {
        entity.ToTable("DetectionProgress");
        entity.HasKey(item => new { item.ScopeId, item.Rule });
        entity.Property(item => item.Owner).HasMaxLength(32).IsUnicode(false);
        entity.Property(item => item.WatermarkUtc).HasConversion(Utc).HasColumnType("datetime2");
        entity.Property(item => item.LastWindowStartUtc).HasConversion(Utc).HasColumnType("datetime2");
        entity.Property(item => item.LastSuccessUtc).HasConversion(Utc).HasColumnType("datetime2");
        entity.Property(item => item.LeaseUntilUtc).HasConversion(Utc).HasColumnType("datetime2");
        entity.HasOne<ApplicationEnvironment>().WithMany().HasForeignKey(item => item.ScopeId).OnDelete(DeleteBehavior.NoAction);
    }

    public void Configure(EntityTypeBuilder<DetectionRuleOverride> entity)
    {
        entity.ToTable("DetectionRuleOverrides", table => table.HasCheckConstraint("CK_DetectionRuleOverrides_Rule", "[Rule] BETWEEN 1 AND 3"));
        entity.HasKey(item => item.Rule);
        entity.Property(item => item.Rule).ValueGeneratedNever();
    }
}
