using IncidentPrism.Application.Access;
using IncidentPrism.Application.Registry;

namespace IncidentPrism.Application.Knowledge;

public enum KnowledgeType { Runbook, HistoricalIncident }
public enum Publication { Draft, Published, Retired }

public sealed record KnowledgeInput(string Title, KnowledgeType Type, string Source, string Markdown,
    long? IncidentId = null, bool AllowFixtureAnalysis = false);
public sealed record DraftEdit(string Markdown, string Version);
public sealed record PublicationInput(string Version);
public sealed record KnowledgeSection(long Id, int Ordinal, string Heading, string Content, string Hash);
public sealed record KnowledgeVersion(long Id, int Number, Publication State, string Hash, DateTimeOffset? PublishedUtc,
    DateTimeOffset? RetiredUtc, long? ApprovedBy);
public sealed record KnowledgeItem(long Id, string Title, KnowledgeType Type, Publication State, int? CurrentVersion,
    DateTimeOffset UpdatedUtc, string Version);
public sealed record KnowledgeDetail(KnowledgeItem Document, long ScopeId, string Source, long? IncidentId,
    bool AllowFixtureAnalysis, KnowledgeVersion Selected, IReadOnlyList<KnowledgeVersion> Versions, string Markdown,
    IReadOnlyList<KnowledgeSection> Sections);
public sealed record KnowledgeFilter(KnowledgeType? Type, Publication? State, string Sort = "updated", int Page = 1);
public sealed record KnowledgeList(IReadOnlyList<KnowledgeItem> Items, bool HasMore);
public sealed record KnowledgeHit(long DocumentId, long VersionId, int Version, long ChunkId, string Title, KnowledgeType Type,
    string Heading, string Excerpt, double Score, DateTimeOffset PublishedUtc, bool AllowFixtureAnalysis);
public sealed record KnowledgeChunk(string Heading, string Content, string Hash);
public sealed record KnowledgeLink(long DocumentId, long VersionId, long ChunkId);
public sealed record EmbeddingModel(string Provider, string Id, int Dimensions);
public sealed record EmbeddingBatch(IReadOnlyList<float[]> Vectors, int? InputTokens = null);

public interface IKnowledgeEmbedding
{
    EmbeddingModel Model(string id);
    Task<EmbeddingBatch> EmbedAsync(EmbeddingModel model, IReadOnlyList<string> text, CancellationToken token);
}

public interface IKnowledgeStore
{
    Task<bool> AccessAsync(long user, long scope, bool write, CancellationToken token);
    Task<KnowledgeList> ListAsync(long user, long scope, KnowledgeFilter filter, CancellationToken token);
    Task<KnowledgeDetail?> ReadAsync(long user, long scope, long document, long? version, CancellationToken token);
    Task<long> CreateAsync(long user, long scope, KnowledgeInput input, CancellationToken token);
    Task<long> DraftAsync(long user, long scope, long document, DraftEdit input, CancellationToken token);
    Task PublishAsync(long user, long scope, long document, long version, string expected, CancellationToken token);
    Task RetireAsync(long user, long scope, long document, long version, string expected, CancellationToken token);
    Task<IReadOnlyList<KnowledgeHit>> SearchAsync(long user, long scope, string query, KnowledgeType? type,
        int count, long? excludeIncident, bool fixtureOnly, CancellationToken token);
    Task<bool> ReindexAsync(long user, long scope, string model, bool activate, CancellationToken token);
}

public sealed class KnowledgeException(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public sealed class KnowledgeSettings
{
    public int ChunkSize { get; init; } = 900;
    public int Overlap { get; init; } = 120;
    public int CandidateLimit { get; init; } = 256;
    public double MinimumScore { get; init; } = 0.18;
}

public sealed class KnowledgeManagement(ICurrentRegistryActor current, IKnowledgeStore store)
{
    public async Task<long> UserAsync(long scope, bool write, CancellationToken token)
    {
        var actor = await current.GetAsync(token) ?? throw Missing();
        if (!await store.AccessAsync(actor.UserId, scope, false, token)) throw Missing();
        if (write && !await store.AccessAsync(actor.UserId, scope, true, token))
            throw new KnowledgeException(403, "Administrator access is required.");
        return actor.UserId;
    }

    public static RegistryException Missing() => new(RegistryFailure.NotFound, "Knowledge source or scope not found.");
}
