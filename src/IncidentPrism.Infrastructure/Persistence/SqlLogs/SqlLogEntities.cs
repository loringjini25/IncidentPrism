using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using IncidentPrism.Application.Registry;
using IncidentPrism.Application.Telemetry;

namespace IncidentPrism.Infrastructure.Persistence.SqlLogs;

internal sealed class SqlLogSource
{
    public long Id { get; set; }
    public long ScopeId { get; init; }
    public long ServiceId { get; init; }
    public ApplicationEnvironment Scope { get; private set; } = null!;
    public ServiceRegistration Service { get; private set; } = null!;
    public string Adapter { get; init; } = "sl-new";
    public string? BindingKey { get; init; }
    public string Name { get; init; } = SqlLogIdentity.SourceName;
    public string? MappingJson { get; init; }
    public int? InitialLogId { get; init; }
    public SqlLogConfiguration Settings { get; set; } = new();
    public int? Baseline { get; set; }
    public int? Checkpoint { get; set; }
    public DateTimeOffset? LastAttemptUtc { get; set; }
    public DateTimeOffset? LastSuccessUtc { get; set; }
    public string? LastError { get; set; }
    public string? Owner { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public long Fence { get; set; }
}

internal sealed class ProcessedSqlLog
{
    public long SourceId { get; init; }
    public int LogId { get; init; }
    public DateTime? LoggedOnDate { get; init; }
    public DateTime? SourceTimestamp { get; init; }
    public DateTimeOffset? ObservedUtc { get; init; }
    public SqlLogLevel Level { get; init; }
    public required string EventName { get; init; }
    public bool Historical { get; set; }
    public DateTimeOffset? CollectorAcceptedUtc { get; set; }
}

internal sealed class SqlLogEntityConfiguration : IEntityTypeConfiguration<SqlLogSource>, IEntityTypeConfiguration<ProcessedSqlLog>
{
    public void Configure(EntityTypeBuilder<SqlLogSource> entity)
    {
        entity.ToTable("SqlLogSources");
        entity.Property(item => item.Adapter).HasMaxLength(30).IsUnicode(false);
        entity.HasIndex(item => item.Adapter).IsUnique();
        entity.Property(item => item.BindingKey).HasMaxLength(64).IsUnicode(false);
        entity.HasIndex(item => item.BindingKey).IsUnique();
        entity.HasIndex(item => item.ServiceId);
        entity.Property(item => item.Name).HasMaxLength(128).HasDefaultValue(SqlLogIdentity.SourceName);
        entity.Property(item => item.Owner).HasMaxLength(32).IsUnicode(false);
        entity.Property(item => item.LastError).HasMaxLength(100);
        entity.ComplexProperty(item => item.Settings, settings =>
        {
            settings.Property(item => item.TimeZone).HasMaxLength(128);
        });
        entity.HasOne(item => item.Scope).WithMany().HasForeignKey(item => item.ScopeId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne(item => item.Service).WithMany().HasForeignKey(item => item.ServiceId).OnDelete(DeleteBehavior.NoAction);
    }

    public void Configure(EntityTypeBuilder<ProcessedSqlLog> entity)
    {
        entity.ToTable("ProcessedSqlLogs");
        entity.HasKey(item => new { item.SourceId, item.LogId });
        entity.Property(item => item.LoggedOnDate).HasColumnType("datetime");
        entity.Property(item => item.EventName).HasMaxLength(80);
        entity.HasIndex(item => new { item.SourceId, item.Level, item.ObservedUtc });
        entity.HasIndex(item => new { item.SourceId, item.CollectorAcceptedUtc, item.LogId });
        entity.HasOne<SqlLogSource>().WithMany().HasForeignKey(item => item.SourceId).OnDelete(DeleteBehavior.NoAction);
    }
}
