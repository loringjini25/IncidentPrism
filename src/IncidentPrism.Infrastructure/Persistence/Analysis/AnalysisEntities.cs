using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using IncidentPrism.Application.Analysis;
using IncidentPrism.Application.Registry;
using IncidentPrism.Infrastructure.Persistence.Incidents;
using IncidentPrism.Infrastructure.Persistence.Knowledge;

namespace IncidentPrism.Infrastructure.Persistence.Analysis;

internal sealed class InvestigationRun
{
    public bool Investigation { get; init; }
    public string? Question { get; init; }
    public int ProviderRequests { get; set; }
    public long Id { get; set; }
    public long IncidentId { get; init; }
    public Incident Incident { get; init; } = null!;
    public long RequesterId { get; init; }
    public Guid IdempotencyKey { get; init; }
    public AnalysisStatus Status { get; set; }
    public required string Provider { get; init; }
    public required string Model { get; init; }
    public int PromptVersion { get; init; }
    public int SchemaVersion { get; init; }
    public DateTimeOffset RequestedUtc { get; init; }
    public DateTimeOffset? StartedUtc { get; set; }
    public DateTimeOffset? FinishedUtc { get; set; }
    public Guid? Owner { get; set; }
    public DateTimeOffset? LeaseUntilUtc { get; set; }
    public int Attempts { get; set; }
    public DateTimeOffset? ReservedUtc { get; set; }
    public int ChargedTokens { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public long? ProviderMs { get; set; }
    public string? PricingVersion { get; set; }
    public decimal? EstimatedUsd { get; set; }
    public string? Failure { get; set; }
    public string? ReportJson { get; set; }
}

internal sealed class InvestigationCitation
{
    public long RunId { get; init; }
    public long SourceScopeId { get; init; }
    public long? EvidenceReferenceId { get; init; }
    public long? TimelineId { get; init; }
    public long? KnowledgeChunkId { get; init; }
    public long? HistoricalIncidentId { get; init; }
    public int? ToolSequence { get; init; }
    public DocumentChunk? KnowledgeChunk { get; init; }
    public required string CitationId { get; init; }
    public required string Kind { get; init; }
    public required string Text { get; init; }
    public DateTimeOffset ObservedUtc { get; init; }
    public string? EventId { get; init; }
    public string? TraceId { get; init; }
}

internal sealed class InvestigationConfiguration : IEntityTypeConfiguration<InvestigationRun>,
    IEntityTypeConfiguration<InvestigationCitation>
{
    public void Configure(EntityTypeBuilder<InvestigationRun> entity)
    {
        entity.ToTable("AiInvestigationRuns", table =>
        {
            table.HasCheckConstraint("CK_AiInvestigationRuns_State",
                "[Status] BETWEEN 0 AND 4 AND ([Status] = 1 AND [Owner] IS NOT NULL AND [LeaseUntilUtc] IS NOT NULL OR [Status] <> 1 AND [Owner] IS NULL AND [LeaseUntilUtc] IS NULL)");
            table.HasCheckConstraint("CK_AiInvestigationRuns_Report",
                "([Status] = 2 AND [ReportJson] IS NOT NULL) OR ([Status] <> 2 AND [ReportJson] IS NULL)");
            table.HasCheckConstraint("CK_AiInvestigationRuns_Usage", "[Attempts] BETWEEN 0 AND 2 AND [ChargedTokens] >= 0");
        });
        entity.HasOne(item => item.Incident).WithMany().HasForeignKey(item => item.IncidentId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<RegistryIdentity>().WithMany().HasForeignKey(item => item.RequesterId).OnDelete(DeleteBehavior.NoAction);
        entity.Property(item => item.Provider).HasMaxLength(16).IsUnicode(false);
        entity.Property(item => item.Question).HasMaxLength(400);
        entity.Property(item => item.Model).HasMaxLength(100).IsUnicode(false);
        entity.Property(item => item.Failure).HasMaxLength(40).IsUnicode(false);
        entity.Property(item => item.PricingVersion).HasMaxLength(40);
        entity.Property(item => item.EstimatedUsd).HasPrecision(14, 8);
        entity.HasIndex(item => new { item.RequesterId, item.IncidentId, item.IdempotencyKey }).IsUnique();
        entity.HasIndex(item => new { item.IncidentId, item.Id });
        entity.HasIndex(item => new { item.RequesterId, item.RequestedUtc });
        entity.HasIndex(item => new { item.Status, item.LeaseUntilUtc, item.Id });
        entity.HasIndex(item => item.ReservedUtc);
    }

    public void Configure(EntityTypeBuilder<InvestigationCitation> entity)
    {
        entity.ToTable("AiRunEvidence");
        entity.HasKey(item => new { item.RunId, item.CitationId });
        entity.HasOne<InvestigationRun>().WithMany().HasForeignKey(item => item.RunId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<ApplicationEnvironment>().WithMany().HasForeignKey(item => item.SourceScopeId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<IncidentEvidence>().WithMany().HasForeignKey(item => item.EvidenceReferenceId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<IncidentEvent>().WithMany().HasForeignKey(item => item.TimelineId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne(item => item.KnowledgeChunk).WithMany().HasForeignKey(item => item.KnowledgeChunkId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<IncidentPrism.Infrastructure.Persistence.Incidents.Incident>().WithMany()
            .HasForeignKey(item => item.HistoricalIncidentId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<InvestigationToolCall>().WithMany().HasForeignKey(item => new { item.RunId, item.ToolSequence })
            .OnDelete(DeleteBehavior.NoAction);
        entity.Property(item => item.CitationId).HasMaxLength(4).IsUnicode(false);
        entity.Property(item => item.Kind).HasMaxLength(16).IsUnicode(false);
        entity.Property(item => item.Text).HasMaxLength(300);
        entity.Property(item => item.EventId).HasMaxLength(100).IsUnicode(false);
        entity.Property(item => item.TraceId).HasMaxLength(32).IsUnicode(false);
    }
}
