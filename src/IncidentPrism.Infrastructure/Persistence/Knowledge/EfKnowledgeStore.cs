using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Infrastructure.Knowledge;
using IncidentPrism.Infrastructure.Persistence.Incidents;

namespace IncidentPrism.Infrastructure.Persistence.Knowledge;

internal sealed partial class EfKnowledgeStore(OpsPilotDbContext db, IKnowledgeEmbedding embedding,
    KnowledgeSettings options, TimeProvider clock) : IKnowledgeStore
{
    private DbSet<KnowledgeDocument> Documents => db.Set<KnowledgeDocument>();
    private DbSet<DocumentVersion> Versions => db.Set<DocumentVersion>();
    private DbSet<DocumentChunk> Chunks => db.Set<DocumentChunk>();
    private DbSet<ChunkEmbedding> Embeddings => db.Set<ChunkEmbedding>();
    private DbSet<KnowledgeIndex> Indexes => db.Set<KnowledgeIndex>();

    public Task<bool> AccessAsync(long user, long scope, bool write, CancellationToken token) =>
        db.ApplicationEnvironments.AnyAsync(item => item.ApplicationEnvironmentId == scope &&
            db.Set<RegistryIdentity>().Any(identity => identity.UserId == user && identity.DisabledUtc == null) &&
            (db.Set<RegistryUserRole>().Any(role => role.UserId == user && role.RoleId == RegistryRoles.Admin) ||
             !write && item.Application.ArchivedUtc == null && db.Set<RegistryAccessGrant>().Any(grant =>
                grant.UserId == user && grant.ApplicationEnvironmentId == scope &&
                (grant.RoleId == RegistryRoles.Responder || grant.RoleId == RegistryRoles.Viewer))), token);

    private async Task RequireAsync(long user, long scope, bool write, CancellationToken token)
    {
        if (!await AccessAsync(user, scope, write, token)) throw KnowledgeManagement.Missing();
    }

    public async Task<KnowledgeList> ListAsync(long user, long scope, KnowledgeFilter filter, CancellationToken token)
    {
        if (filter.Page is < 1 or > 200 || filter.Sort is not ("updated" or "title") ||
            filter.Type is { } type && !Enum.IsDefined(type) || filter.State is { } state && !Enum.IsDefined(state))
            throw new KnowledgeException(400, "Invalid knowledge filter.");
        await RequireAsync(user, scope, false, token);
        var admin = await AccessAsync(user, scope, true, token);
        var query = Documents.AsNoTracking().Where(item => item.ScopeId == scope);
        if (!admin) query = query.Where(item => item.State == Publication.Published);
        if (filter.Type is { } category) query = query.Where(item => item.Type == category);
        if (filter.State is { } publication) query = query.Where(item => item.State == publication);
        var sorted = filter.Sort == "title" ? query.OrderBy(item => item.Title) : query.OrderByDescending(item => item.UpdatedUtc);
        var rows = await sorted.ThenByDescending(item => item.Id).Skip((filter.Page - 1) * 20).Take(21).ToListAsync(token);
        await RequireAsync(user, scope, false, token);
        if (admin) await RequireAsync(user, scope, true, token);
        return new(rows.Take(20).Select(Item).ToArray(), rows.Count > 20);
    }

    public async Task<KnowledgeDetail?> ReadAsync(long user, long scope, long document, long? version, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        await RequireAsync(user, scope, false, token);
        var admin = await AccessAsync(user, scope, true, token);
        var row = await Documents.AsNoTracking().SingleOrDefaultAsync(item => item.ScopeId == scope && item.Id == document, token);
        if (row is null || !admin && row.State != Publication.Published) return null;
        var versions = Versions.AsNoTracking().Where(item => item.DocumentId == document);
        if (!admin) versions = versions.Where(item => item.State == Publication.Published);
        var selected = version is not null ? await versions.SingleOrDefaultAsync(item => item.Id == version, token)
            : await versions.OrderByDescending(item => admin && item.State == Publication.Draft)
                .ThenByDescending(item => item.Number == row.CurrentVersion).ThenByDescending(item => item.Number).FirstOrDefaultAsync(token);
        if (selected is null) return null;
        var history = await versions.OrderByDescending(item => item.Number).Take(100).Select(item => new KnowledgeVersion(
            item.Id, item.Number, item.State, item.Hash, item.PublishedUtc, item.RetiredUtc, item.ApprovedBy)).ToListAsync(token);
        var sections = await Chunks.Where(item => item.VersionId == selected.Id).OrderBy(item => item.Ordinal)
            .Select(item => new KnowledgeSection(item.Id, item.Ordinal, item.Heading, item.Content, item.Hash)).ToListAsync(token);
        await transaction.CommitAsync(token);
        return new(Item(row), scope, row.Source, row.IncidentId, row.AllowFixtureAnalysis, Version(selected), history, selected.Markdown, sections);
    }

    public async Task<long> CreateAsync(long user, long scope, KnowledgeInput input, CancellationToken token)
    {
        var title = Label(input.Title, 160);
        var source = Label(input.Source, 180);
        var markdown = KnowledgeText.Validate(input.Markdown);
        if (!Enum.IsDefined(input.Type) || (input.Type == KnowledgeType.HistoricalIncident) != (input.IncidentId is > 0) ||
            input.Type == KnowledgeType.Runbook && input.IncidentId is not null)
            throw new KnowledgeException(400, "Historical summaries require a resolved incident in this scope.");
        _ = KnowledgeText.Chunk(markdown, options.ChunkSize, options.Overlap);
        await using var transaction = await LockAsync(scope, token);
        await RequireAsync(user, scope, true, token);
        await VerifyHistoricalAsync(scope, input.IncidentId, token);
        if (await Documents.AnyAsync(item => item.ScopeId == scope &&
            (item.Type == input.Type && item.Source == source || input.IncidentId != null && item.IncidentId == input.IncidentId), token))
            throw new KnowledgeException(409, "A document already owns this source in this scope.");
        var now = clock.GetUtcNow();
        var document = new KnowledgeDocument { ScopeId = scope, Title = title, Source = source, Type = input.Type, IncidentId = input.IncidentId,
            CreatedBy = user, CreatedUtc = now, UpdatedUtc = now, AllowFixtureAnalysis = input.AllowFixtureAnalysis };
        db.Add(new DocumentVersion { Document = document, Number = 1, Markdown = markdown, Hash = KnowledgeText.Hash(markdown) });
        await db.SaveChangesAsync(token);
        Audit(document, user, "KnowledgeCreated", now);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return document.Id;
    }

    public async Task<long> DraftAsync(long user, long scope, long document, DraftEdit input, CancellationToken token)
    {
        var markdown = KnowledgeText.Validate(input.Markdown);
        _ = KnowledgeText.Chunk(markdown, options.ChunkSize, options.Overlap);
        var hash = KnowledgeText.Hash(markdown);
        await using var transaction = await LockAsync(scope, token);
        var row = await RequireDocumentAsync(user, scope, document, input.Version, token);
        var draft = await Versions.SingleOrDefaultAsync(item => item.DocumentId == document && item.State == Publication.Draft, token);
        if (draft?.Hash == hash) return draft.Id;
        if (await Versions.AnyAsync(item => item.DocumentId == document && item.Hash == hash, token))
            throw new KnowledgeException(409, "This document already has a version with identical content.");
        if (draft is null)
        {
            var number = await Versions.Where(item => item.DocumentId == document).MaxAsync(item => item.Number, token);
            draft = new DocumentVersion { DocumentId = document, Number = number + 1, Markdown = markdown, Hash = hash };
            db.Add(draft);
        }
        else
        {
            draft.Markdown = markdown;
            draft.Hash = hash;
        }
        Update(row, user, "KnowledgeDraftSaved");
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return draft.Id;
    }

    public async Task PublishAsync(long user, long scope, long document, long version, string expected, CancellationToken token)
    {
        await RequireAsync(user, scope, true, token);
        var draft = await Versions.AsNoTracking().SingleOrDefaultAsync(item => item.DocumentId == document &&
            item.Document.ScopeId == scope && item.Id == version, token)
            ?? throw KnowledgeManagement.Missing();
        if (draft.State != Publication.Draft) throw new KnowledgeException(409, "Only a reviewed draft can be published.");
        var model = await ActiveAsync(scope, token);
        var chunks = KnowledgeText.Chunk(draft.Markdown, options.ChunkSize, options.Overlap);
        var vectors = await GenerateAsync(model, chunks.Select(item => item.Heading + " " + item.Content).ToArray(), token);

        await using var transaction = await LockAsync(scope, token);
        var row = await RequireDocumentAsync(user, scope, document, expected, token);
        var selected = await Versions.SingleAsync(item => item.Id == version && item.DocumentId == document, token);
        if (selected.State != Publication.Draft || selected.Hash != draft.Hash || model != await ActiveAsync(scope, token))
            throw new KnowledgeException(409, "The draft or active embedding index changed. Refresh and retry.");
        await VerifyHistoricalAsync(scope, row.IncidentId, token);
        var now = clock.GetUtcNow();
        for (var index = 0; index < chunks.Count; index++)
        {
            var chunk = chunks[index];
            var entity = new DocumentChunk { Version = selected, Ordinal = index + 1, Heading = chunk.Heading,
                Content = chunk.Content, Hash = chunk.Hash, Terms = Terms(row.Title, chunk.Heading, chunk.Content) };
            db.Add(new ChunkEmbedding { Chunk = entity, Model = model.Id, Provider = model.Provider, Dimensions = model.Dimensions,
                ContentHash = chunk.Hash, GeneratedUtc = now, Vector = vectors[index] });
        }
        selected.State = Publication.Published;
        selected.PublishedUtc = now;
        selected.ApprovedBy = user;
        row.CurrentVersion = selected.Number;
        row.State = Publication.Published;
        Update(row, user, "KnowledgePublished");
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public async Task RetireAsync(long user, long scope, long document, long version, string expected, CancellationToken token)
    {
        await using var transaction = await LockAsync(scope, token);
        var row = await RequireDocumentAsync(user, scope, document, expected, token);
        var selected = await Versions.SingleOrDefaultAsync(item => item.DocumentId == document && item.Id == version, token)
            ?? throw KnowledgeManagement.Missing();
        if (selected.State != Publication.Published) throw new KnowledgeException(409, "Only published versions can be retired.");
        selected.State = Publication.Retired;
        selected.RetiredUtc = clock.GetUtcNow();
        if (row.CurrentVersion == selected.Number) row.State = Publication.Retired;
        Update(row, user, "KnowledgeRetired");
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    private async Task<KnowledgeDocument> RequireDocumentAsync(long user, long scope, long id, string expected, CancellationToken token)
    {
        await RequireAsync(user, scope, true, token);
        var row = await Documents.SingleOrDefaultAsync(item => item.ScopeId == scope && item.Id == id, token)
            ?? throw KnowledgeManagement.Missing();
        if (Convert.ToBase64String(row.Version) != expected)
            throw new KnowledgeException(409, "The document changed. Refresh before saving.");
        return row;
    }

    private async Task VerifyHistoricalAsync(long scope, long? id, CancellationToken token)
    {
        if (id is not null && !await db.Set<Incident>().AnyAsync(item => item.ScopeId == scope && item.Id == id &&
            item.Status == IncidentStatus.Resolved, token))
            throw new KnowledgeException(400, "Historical summaries require a resolved incident in this scope.");
    }

    private async Task<IDbContextTransaction> LockAsync(long scope, CancellationToken token)
    {
        var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
        try
        {
            var resource = "OpsPilot.Knowledge." + scope.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DECLARE @result int;
                EXEC @result = sp_getapplock @Resource = {resource}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 5000;
                IF @result < 0 THROW 51000, 'Knowledge lock unavailable.', 1;
                """, token);
            return transaction;
        }
        catch
        {
            await transaction.DisposeAsync();
            throw;
        }
    }

    private void Update(KnowledgeDocument row, long user, string action)
    {
        row.UpdatedUtc = clock.GetUtcNow();
        db.Entry(row).Property(item => item.UpdatedUtc).IsModified = true;
        Audit(row, user, action, row.UpdatedUtc);
    }

    private void Audit(KnowledgeDocument row, long user, string action, DateTimeOffset now) =>
        EfIncidents.Audit(db, user, row.ScopeId, row.Id, action, now, "KnowledgeDocument");

    private static KnowledgeItem Item(KnowledgeDocument row) => new(row.Id, row.Title, row.Type, row.State,
        row.CurrentVersion, row.UpdatedUtc, Convert.ToBase64String(row.Version));
    private static KnowledgeVersion Version(DocumentVersion row) => new(row.Id, row.Number, row.State, row.Hash,
        row.PublishedUtc, row.RetiredUtc, row.ApprovedBy);
    private static string Label(string? value, int limit) => value?.Trim() is { Length: > 0 } text &&
        text.Length <= limit && !text.Any(char.IsControl) ? text : throw new KnowledgeException(400, "Enter a valid title and source identifier.");

    private static string Terms(string title, string heading, string content) =>
        " " + string.Join(' ', KnowledgeText.Terms(title + " " + heading + " " + content)) + " ";
}
