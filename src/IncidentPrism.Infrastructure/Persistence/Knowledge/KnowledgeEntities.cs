using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Application.Registry;
using IncidentPrism.Infrastructure.Persistence.Incidents;

namespace IncidentPrism.Infrastructure.Persistence.Knowledge;

internal sealed class KnowledgeDocument
{
    public long Id { get; set; }
    public long ScopeId { get; init; }
    public ApplicationEnvironment Scope { get; init; } = null!;
    public required string Title { get; init; }
    public required string Source { get; init; }
    public KnowledgeType Type { get; init; }
    public long? IncidentId { get; init; }
    public bool AllowFixtureAnalysis { get; init; }
    public long CreatedBy { get; init; }
    public DateTimeOffset CreatedUtc { get; init; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public int? CurrentVersion { get; set; }
    public Publication State { get; set; }
    public byte[] Version { get; set; } = [];
}

internal sealed class DocumentVersion
{
    public long Id { get; set; }
    public long DocumentId { get; init; }
    public KnowledgeDocument Document { get; init; } = null!;
    public int Number { get; init; }
    public required string Markdown { get; set; }
    public required string Hash { get; set; }
    public Publication State { get; set; }
    public DateTimeOffset? PublishedUtc { get; set; }
    public DateTimeOffset? RetiredUtc { get; set; }
    public long? ApprovedBy { get; set; }
}

internal sealed class DocumentChunk
{
    public long Id { get; set; }
    public long VersionId { get; init; }
    public DocumentVersion Version { get; init; } = null!;
    public int Ordinal { get; init; }
    public required string Heading { get; init; }
    public required string Content { get; init; }
    public required string Hash { get; init; }
    public required string Terms { get; init; }
}

internal sealed class ChunkEmbedding
{
    public long ChunkId { get; init; }
    public DocumentChunk Chunk { get; init; } = null!;
    public required string Model { get; init; }
    public required string Provider { get; init; }
    public int Dimensions { get; init; }
    public required byte[] Vector { get; init; }
    public required string ContentHash { get; init; }
    public DateTimeOffset GeneratedUtc { get; init; }
}

internal sealed class KnowledgeIndex
{
    public long ScopeId { get; init; }
    public required string ActiveModel { get; set; }
}

internal sealed class KnowledgeConfiguration :
    IEntityTypeConfiguration<KnowledgeDocument>, IEntityTypeConfiguration<DocumentVersion>,
    IEntityTypeConfiguration<DocumentChunk>, IEntityTypeConfiguration<ChunkEmbedding>, IEntityTypeConfiguration<KnowledgeIndex>
{
    public void Configure(EntityTypeBuilder<KnowledgeDocument> entity)
    {
        entity.ToTable("KnowledgeDocuments", table => table.HasCheckConstraint("CK_KnowledgeDocuments_State",
            "[State] BETWEEN 0 AND 2 AND (([Type] = 0 AND [IncidentId] IS NULL) OR ([Type] = 1 AND [IncidentId] IS NOT NULL)) AND ([State] <> 1 OR [CurrentVersion] IS NOT NULL)"));
        entity.Property(item => item.Title).HasMaxLength(160);
        entity.Property(item => item.Source).HasMaxLength(180);
        entity.Property(item => item.Version).IsRowVersion();
        entity.HasOne(item => item.Scope).WithMany().HasForeignKey(item => item.ScopeId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<Incident>().WithMany().HasForeignKey(item => item.IncidentId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<RegistryIdentity>().WithMany().HasForeignKey(item => item.CreatedBy).OnDelete(DeleteBehavior.NoAction);
        entity.HasIndex(item => new { item.ScopeId, item.Type, item.Source }).IsUnique();
        entity.HasIndex(item => new { item.ScopeId, item.IncidentId }).IsUnique().HasFilter("[IncidentId] IS NOT NULL");
        entity.HasIndex(item => new { item.ScopeId, item.State, item.UpdatedUtc });
    }

    public void Configure(EntityTypeBuilder<DocumentVersion> entity)
    {
        entity.ToTable("DocumentVersions", table => table.HasCheckConstraint("CK_DocumentVersions_State",
            "([State] = 0 AND [PublishedUtc] IS NULL AND [ApprovedBy] IS NULL AND [RetiredUtc] IS NULL) OR ([State] = 1 AND [PublishedUtc] IS NOT NULL AND [ApprovedBy] IS NOT NULL AND [RetiredUtc] IS NULL) OR ([State] = 2 AND [PublishedUtc] IS NOT NULL AND [ApprovedBy] IS NOT NULL AND [RetiredUtc] IS NOT NULL)"));
        entity.Property(item => item.Hash).HasMaxLength(64).IsUnicode(false);
        entity.HasOne(item => item.Document).WithMany().HasForeignKey(item => item.DocumentId).OnDelete(DeleteBehavior.NoAction);
        entity.HasOne<RegistryIdentity>().WithMany().HasForeignKey(item => item.ApprovedBy).OnDelete(DeleteBehavior.NoAction);
        entity.HasIndex(item => new { item.DocumentId, item.Number }).IsUnique();
        entity.HasIndex(item => new { item.DocumentId, item.Hash }).IsUnique();
        entity.HasIndex(item => item.DocumentId).IsUnique().HasFilter("[State] = 0");
    }

    public void Configure(EntityTypeBuilder<DocumentChunk> entity)
    {
        entity.ToTable("DocumentChunks");
        entity.Property(item => item.Heading).HasMaxLength(160);
        entity.Property(item => item.Content).HasMaxLength(1600);
        entity.Property(item => item.Hash).HasMaxLength(64).IsUnicode(false);
        entity.Property(item => item.Terms).HasMaxLength(1600).IsUnicode(false);
        entity.HasOne(item => item.Version).WithMany().HasForeignKey(item => item.VersionId).OnDelete(DeleteBehavior.NoAction);
        entity.HasIndex(item => new { item.VersionId, item.Ordinal }).IsUnique();
        entity.HasIndex(item => new { item.VersionId, item.Hash }).IsUnique();
    }

    public void Configure(EntityTypeBuilder<ChunkEmbedding> entity)
    {
        entity.ToTable("KnowledgeEmbeddings", table => table.HasCheckConstraint("CK_KnowledgeEmbeddings_Vector",
            "[Dimensions] BETWEEN 1 AND 2048 AND DATALENGTH([Vector]) = 4 * [Dimensions]"));
        entity.HasKey(item => new { item.ChunkId, item.Model });
        entity.Property(item => item.Model).HasMaxLength(40).IsUnicode(false);
        entity.Property(item => item.Provider).HasMaxLength(40).IsUnicode(false);
        entity.Property(item => item.ContentHash).HasMaxLength(64).IsUnicode(false);
        entity.HasOne(item => item.Chunk).WithMany().HasForeignKey(item => item.ChunkId).OnDelete(DeleteBehavior.NoAction);
    }

    public void Configure(EntityTypeBuilder<KnowledgeIndex> entity)
    {
        entity.ToTable("KnowledgeIndexes");
        entity.HasKey(item => item.ScopeId);
        entity.Property(item => item.ScopeId).ValueGeneratedNever();
        entity.Property(item => item.ActiveModel).HasMaxLength(40).IsUnicode(false);
        entity.HasOne<ApplicationEnvironment>().WithMany().HasForeignKey(item => item.ScopeId).OnDelete(DeleteBehavior.NoAction);
    }
}
