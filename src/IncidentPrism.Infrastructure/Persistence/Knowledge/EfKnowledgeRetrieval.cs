using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Infrastructure.Knowledge;
using IncidentPrism.Infrastructure.Persistence.Incidents;

namespace IncidentPrism.Infrastructure.Persistence.Knowledge;

internal sealed partial class EfKnowledgeStore
{
    private IQueryable<DocumentChunk> CurrentChunks(long scope) => Chunks.Where(item =>
        item.Version.Document.ScopeId == scope && item.Version.Document.State == Publication.Published &&
        item.Version.State == Publication.Published && item.Version.Number == item.Version.Document.CurrentVersion);

    private async Task<EmbeddingModel> ActiveAsync(long scope, CancellationToken token) =>
        embedding.Model(await Indexes.Where(item => item.ScopeId == scope).Select(item => item.ActiveModel)
            .SingleOrDefaultAsync(token) ?? LocalKnowledgeEmbedding.Default);

    public async Task<IReadOnlyList<KnowledgeHit>> SearchAsync(long user, long scope, string query, KnowledgeType? type,
        int count, long? excludeIncident, bool fixtureOnly, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(query) || query.Length > 600 || count is < 1 or > 20 ||
            type is { } category && !Enum.IsDefined(category))
            throw new KnowledgeException(400, "Enter up to 600 search characters and request 1 to 20 results.");
        await RequireAsync(user, scope, false, token);
        var terms = KnowledgeText.Terms(query).Take(16).ToArray();
        if (terms.Length == 0) return [];
        var model = await ActiveAsync(scope, token);
        var queryVector = (await EmbedAsync(model, [query], token)).Vectors.Single();
        _ = KnowledgeText.Encode(queryVector, model.Dimensions);
        var eligible = CurrentChunks(scope);
        if (type is not null) eligible = eligible.Where(item => item.Version.Document.Type == type);
        if (excludeIncident is not null) eligible = eligible.Where(item => item.Version.Document.IncidentId != excludeIncident);
        if (fixtureOnly) eligible = eligible.Where(item => item.Version.Document.AllowFixtureAnalysis);

        var limit = Math.Clamp(options.CandidateLimit, 32, 512);
        // SQL uses a bounded lexical shortlist plus recent candidates with no lexical overlap.
        var lexical = eligible.Select(LexicalCandidate(terms)).Where(item => item.Score > 0)
            .OrderByDescending(item => item.Score).ThenBy(item => item.Id).Take(limit * 3 / 4);
        var ids = await lexical.Select(item => item.Id).ToListAsync(token);
        var recent = await eligible.Where(item => !ids.Contains(item.Id)).OrderByDescending(item => item.Version.PublishedUtc)
            .ThenBy(item => item.Id).Select(item => item.Id).Take(limit - ids.Count).ToListAsync(token);
        ids.AddRange(recent);
        var candidates = await eligible.Where(item => ids.Contains(item.Id)).Join(
            Embeddings.Where(item => item.Model == model.Id && item.Provider == model.Provider && item.Dimensions == model.Dimensions),
            chunk => chunk.Id, vector => vector.ChunkId, (chunk, vector) => new
            {
                chunk.Id, chunk.Terms, vector.Vector, chunk.Hash, vector.ContentHash,
                Document = chunk.Version.DocumentId
            }).ToListAsync(token);
        var threshold = double.IsFinite(options.MinimumScore) ? Math.Clamp(options.MinimumScore, 0.01, 1) : 0.18;
        var ranked = candidates.Where(item => item.Hash == item.ContentHash)
            .Select(item => (item.Id, item.Document, Score: 0.60 * Math.Max(0, KnowledgeText.Cosine(queryVector, item.Vector)) +
                0.40 * KnowledgeText.Lexical(terms, item.Terms)))
            .Where(item => item.Score >= threshold).OrderByDescending(item => item.Score).ThenBy(item => item.Id)
            .DistinctBy(item => item.Document).Take(count).ToArray();

        // Reapply publication eligibility before reading text; verify scope immediately before returning.
        await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
        await RequireAsync(user, scope, false, token);
        if (model != await ActiveAsync(scope, token)) return [];
        var selected = ranked.Select(item => item.Id).ToArray();
        var hits = await eligible.Where(item => selected.Contains(item.Id)).Select(item => new KnowledgeHit(
            item.Version.DocumentId, item.VersionId, item.Version.Number, item.Id, item.Version.Document.Title, item.Version.Document.Type,
            item.Heading, item.Content, 0, item.Version.PublishedUtc!.Value, item.Version.Document.AllowFixtureAnalysis)).ToListAsync(token);
        await transaction.CommitAsync(token);
        var byId = hits.ToDictionary(item => item.ChunkId);
        return ranked.Where(item => byId.ContainsKey(item.Id)).Select(item =>
            byId[item.Id] with { Score = Math.Round(item.Score, 4), Excerpt = Excerpt(byId[item.Id].Excerpt, 280) }).ToArray();
    }

    public async Task<bool> ReindexAsync(long user, long scope, string modelId, bool activate, CancellationToken token)
    {
        await RequireAsync(user, scope, true, token);
        var model = embedding.Model(modelId);
        var missing = await CurrentChunks(scope).Where(chunk => !Embeddings.Any(item => item.ChunkId == chunk.Id && item.Model == model.Id))
            .OrderBy(item => item.Id).Take(80).Select(item => new { item.Id, item.Hash, item.Heading, item.Content }).ToListAsync(token);
        var vectors = await GenerateAsync(model, missing.Select(item => item.Heading + " " + item.Content).ToArray(), token);
        await using var transaction = await LockAsync(scope, token);
        await RequireAsync(user, scope, true, token);
        var ids = missing.Select(item => item.Id).ToArray();
        var eligible = (await CurrentChunks(scope).Where(item => ids.Contains(item.Id)).Select(item => item.Id).ToListAsync(token)).ToHashSet();
        var already = (await Embeddings.Where(item => item.Model == model.Id && ids.Contains(item.ChunkId))
            .Select(item => item.ChunkId).ToListAsync(token)).ToHashSet();
        var now = clock.GetUtcNow();
        for (var index = 0; index < missing.Count; index++)
        {
            var chunk = missing[index];
            if (!eligible.Contains(chunk.Id) || already.Contains(chunk.Id)) continue;
            Embeddings.Add(new ChunkEmbedding { ChunkId = chunk.Id, Model = model.Id, Provider = model.Provider,
                Dimensions = model.Dimensions, ContentHash = chunk.Hash, Vector = vectors[index], GeneratedUtc = now });
        }
        await db.SaveChangesAsync(token);
        var ready = !await CurrentChunks(scope).AnyAsync(chunk => !Embeddings.Any(item => item.ChunkId == chunk.Id &&
            item.Model == model.Id && item.Provider == model.Provider && item.Dimensions == model.Dimensions && item.ContentHash == chunk.Hash), token);
        if (activate && ready)
        {
            var row = await Indexes.SingleOrDefaultAsync(item => item.ScopeId == scope, token);
            if (row is null) Indexes.Add(new KnowledgeIndex { ScopeId = scope, ActiveModel = model.Id });
            else row.ActiveModel = model.Id;
            EfIncidents.Audit(db, user, scope, scope, "KnowledgeIndexActivated", now, "KnowledgeIndex");
            await db.SaveChangesAsync(token);
        }
        await transaction.CommitAsync(token);
        return ready;
    }

    private async Task<EmbeddingBatch> EmbedAsync(EmbeddingModel model, IReadOnlyList<string> text, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var batch = await embedding.EmbedAsync(model, text, deadline.Token);
            if (batch.Vectors.Count != text.Count) throw new KnowledgeException(503, "Incomplete embedding batch.");
            return batch;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new KnowledgeException(503, "Embedding generation timed out.");
        }
    }

    private async Task<byte[][]> GenerateAsync(EmbeddingModel model, IReadOnlyList<string> text, CancellationToken token) =>
        (await EmbedAsync(model, text, token)).Vectors.Select(vector => KnowledgeText.Encode(vector, model.Dimensions)).ToArray();

    private sealed record LexicalRow(long Id, int Score);

    private static Expression<Func<DocumentChunk, LexicalRow>> LexicalCandidate(string[] terms)
    {
        var chunk = Expression.Parameter(typeof(DocumentChunk), "chunk");
        var text = Expression.Property(chunk, nameof(DocumentChunk.Terms));
        Expression score = Expression.Constant(0);
        foreach (var term in terms)
        {
            var match = " " + term + " ";
            Expression<Func<string, bool>> template = value => value.Contains(match);
            var contains = Expression.Call(text, ((MethodCallExpression)template.Body).Method,
                ((MethodCallExpression)template.Body).Arguments);
            score = Expression.Add(score, Expression.Condition(contains,
                Expression.Constant(KnowledgeText.Weight(term)), Expression.Constant(0)));
        }
        return Expression.Lambda<Func<DocumentChunk, LexicalRow>>(Expression.New(typeof(LexicalRow)
            .GetConstructor([typeof(long), typeof(int)])!, [Expression.Property(chunk, nameof(DocumentChunk.Id)), score],
            [typeof(LexicalRow).GetProperty(nameof(LexicalRow.Id))!, typeof(LexicalRow).GetProperty(nameof(LexicalRow.Score))!]), chunk);
    }

    private static string Excerpt(string content, int limit) => content.Length <= limit ? content :
        content[..(char.IsLowSurrogate(content[limit]) ? limit - 1 : limit)];
}
