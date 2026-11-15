using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using IncidentPrism.Application.Access;
using IncidentPrism.Application.Incidents;
using IncidentPrism.Application.Knowledge;
using IncidentPrism.Infrastructure.Persistence;
using IncidentPrism.Infrastructure.Knowledge;
using Xunit;
using static IncidentPrism.IntegrationTests.RegistrySecurityTests;

namespace IncidentPrism.IntegrationTests;

public sealed class KnowledgePilotTests(ITestOutputHelper output)
{
    [Fact(Skip = "Set OPSPILOT_TEST_SQLSERVER for the isolated pilot corpus.",
        SkipType = typeof(SqlServerRegistryTests), SkipUnless = nameof(SqlServerRegistryTests.SqlServerConfigured))]
    public async Task MeasuresUncachedHybridRetrievalOverFiveThousandStoredChunks()
    {
        var token = TestContext.Current.CancellationToken;
        var data = JsonSerializer.Deserialize<Corpus>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "knowledge-v1.json")),
            new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        Assert.Equal(1, data.Version);
        await SqlServerRegistryTests.WithDisposableDatabaseAsync(async connection =>
        {
            using var factory = CreateFactory(connection);
            await using var setup = factory.Services.CreateAsyncScope();
            var db = setup.ServiceProvider.GetRequiredService<OpsPilotDbContext>();
            await db.Database.MigrateAsync(token);
            await db.Database.ExecuteSqlRawAsync("""
                INSERT dbo.Applications (Slug, DisplayName) VALUES ('pilot', 'Pilot');
                INSERT dbo.Environments (Code, DisplayName) VALUES ('dev', 'Development'), ('private', 'Private');
                INSERT dbo.ApplicationEnvironments (ApplicationId, EnvironmentId)
                SELECT ApplicationId, EnvironmentId FROM dbo.Applications CROSS JOIN dbo.Environments;
                """, token);
            var scopes = await db.ApplicationEnvironments.OrderBy(item => item.ApplicationEnvironmentId).ToListAsync(token);
            var scope = scopes[0].ApplicationEnvironmentId;
            var hidden = scopes[1].ApplicationEnvironmentId;
            var users = setup.ServiceProvider.GetRequiredService<IRegistryIdentityStore>();
            await users.RegisterSignInAsync(new(Issuer, "admin"), "Admin", token);
            await users.RegisterSignInAsync(new(Issuer, "viewer"), "Viewer", token);
            var admin = (await users.FindActorAsync(new(Issuer, "admin"), token))!.UserId;
            var reader = (await users.FindActorAsync(new(Issuer, "viewer"), token))!.UserId;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.UserRoles (UserId, RoleId) VALUES ({admin}, 1);
                INSERT dbo.ApplicationAccessGrants (UserId, ApplicationEnvironmentId, RoleId) VALUES ({reader}, {scope}, 2);
                """, token);
            var incidents = setup.ServiceProvider.GetRequiredService<IIncidentStore>();
            var incident = await incidents.CreateAsync(scope, admin, new("Historical", null, IncidentSeverity.High, null, null, null), [], token);
            var detail = await incidents.GetAsync(scope, incident, true, token);
            await incidents.ChangeAsync(scope, incident, admin, IncidentAction.Transition,
                new(detail.Version, IncidentStatus.Resolved, Note: "Confirmed recovery."), Convert.FromBase64String(detail.Version), token);
            var sources = new Dictionary<string, long>();
            var fixture = new LocalKnowledgeEmbedding();
            var model = fixture.Model(LocalKnowledgeEmbedding.Default);
            var sample = string.Join("\n", Enumerable.Range(0, 90).Select(index => $"## Section {index}\n" +
                $"SQL timeout article {index}. " + string.Join(" ", Enumerable.Repeat("Check the query plan and database state.", 7))));
            var chunkAt = Stopwatch.GetTimestamp();
            var chunks = KnowledgeText.Chunk(KnowledgeText.Validate(sample), 900, 120);
            var chunkMs = Stopwatch.GetElapsedTime(chunkAt).TotalMilliseconds;
            var embedAt = Stopwatch.GetTimestamp();
            var encoded = await fixture.EmbedAsync(model, chunks.Select(chunk => chunk.Heading + " " + chunk.Content).ToArray(), token);
            var embedMs = Stopwatch.GetElapsedTime(embedAt).TotalMilliseconds;
            var queryTerms = KnowledgeText.Terms("SQL timeout 1222");
            var queryVector = (await fixture.EmbedAsync(model, ["SQL timeout 1222"], token)).Vectors[0];
            var samples = chunks.Select((chunk, index) =>
                (Words: " " + string.Join(' ', KnowledgeText.Terms(chunk.Content)) + " ", Vector: KnowledgeText.Encode(encoded.Vectors[index], model.Dimensions))).ToArray();
            var lexicalAt = Stopwatch.GetTimestamp();
            var lexical = Enumerable.Range(0, 10).Sum(_ => samples.Sum(item => KnowledgeText.Lexical(queryTerms, item.Words)));
            var lexicalMs = Stopwatch.GetElapsedTime(lexicalAt).TotalMilliseconds;
            var cosineAt = Stopwatch.GetTimestamp();
            var cosine = Enumerable.Range(0, 10).Sum(_ => samples.Sum(item => KnowledgeText.Cosine(queryVector, item.Vector)));
            var cosineMs = Stopwatch.GetElapsedTime(cosineAt).TotalMilliseconds;
            Assert.True(lexical > 0 && cosine > 0);
            output.WriteLine($"Component sample: {chunks.Count} chunks in {chunkMs:F1} ms; fixture embedding {embedMs:F1} ms; " +
                $"900 in-memory lexical comparisons {lexicalMs:F1} ms; 900 cosine comparisons {cosineMs:F1} ms.");
            foreach (var row in data.Documents)
            {
                await using var batch = factory.Services.CreateAsyncScope();
                var store = batch.ServiceProvider.GetRequiredService<IKnowledgeStore>();
                var target = row.Private ? hidden : scope;
                var id = await store.CreateAsync(admin, target, new(row.Title, row.Historical ? KnowledgeType.HistoricalIncident : KnowledgeType.Runbook,
                    row.Key, "# Procedure\n" + row.Text, row.Historical ? incident : null), token);
                sources.Add(row.Key, id);
                var draft = (await store.ReadAsync(admin, target, id, null, token))!;
                await store.PublishAsync(admin, target, id, draft.Selected.Id, draft.Document.Version, token);
                if (row.Retired)
                {
                    var published = (await store.ReadAsync(admin, target, id, null, token))!;
                    await store.RetireAsync(admin, target, id, published.Selected.Id, published.Document.Version, token);
                }
            }

            // Bulk seed the same representation used by publication. A varied filler corpus avoids thousands of unrelated HTTP round trips.
            var vector = KnowledgeText.Encode((await fixture.EmbedAsync(model,
                ["Inventory Synthetic inventory article"], token)).Vectors[0], model.Dimensions);
            var fillers = 5000 - data.Documents.Length;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.KnowledgeDocuments (ScopeId,Title,Source,Type,AllowFixtureAnalysis,CreatedBy,CreatedUtc,UpdatedUtc,CurrentVersion,State)
                SELECT {scope},CONCAT('Synthetic inventory ',value),CONCAT('pilot-filler-',value),0,0,{admin},
                    SYSUTCDATETIME(),SYSUTCDATETIME(),1,1
                FROM GENERATE_SERIES(1,100);
                INSERT dbo.DocumentVersions (DocumentId,Number,Markdown,Hash,State,PublishedUtc,ApprovedBy)
                SELECT Id,1,N'Synthetic pilot fixture',REPLICATE('0',64),1,SYSUTCDATETIME(),{admin}
                FROM dbo.KnowledgeDocuments WHERE ScopeId={scope} AND Source LIKE 'pilot-filler-%';
                INSERT dbo.DocumentChunks (VersionId,Ordinal,Heading,Content,Hash,Terms)
                SELECT version.Id, (n.value - 1) / 100 + 1, N'Inventory', CONCAT(N'Synthetic inventory article ', n.value),
                    CONVERT(varchar(64),HASHBYTES('SHA2_256',CONCAT('inventory-',n.value)),2),' inventory synthetic article '
                FROM GENERATE_SERIES(1,{fillers}) AS n
                JOIN dbo.KnowledgeDocuments AS document ON document.ScopeId={scope}
                    AND document.Source=CONCAT('pilot-filler-',(n.value - 1) % 100 + 1)
                JOIN dbo.DocumentVersions AS version ON version.DocumentId=document.Id;
                INSERT dbo.KnowledgeEmbeddings (ChunkId,Model,Provider,Dimensions,Vector,ContentHash,GeneratedUtc)
                SELECT chunk.Id,'hash-v1','local-fixture',128,{vector},chunk.Hash,SYSUTCDATETIME()
                FROM dbo.DocumentChunks AS chunk
                JOIN dbo.DocumentVersions AS version ON version.Id=chunk.VersionId
                JOIN dbo.KnowledgeDocuments AS document ON document.Id=version.DocumentId
                WHERE document.ScopeId={scope} AND document.Source LIKE 'pilot-filler-%';
                """, token);
            Assert.Equal(5000, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM dbo.DocumentChunks").SingleAsync(token));

            var times = new List<double>();
            var firstPass = new List<double>();
            var matches = 0;
            var labels = 0;
            var returned = 0;
            var allocationBefore = GC.GetTotalAllocatedBytes();
            for (var pass = 0; pass < 5; pass++)
            {
                foreach (var query in data.Queries)
                {
                    await using var search = factory.Services.CreateAsyncScope();
                    var store = search.ServiceProvider.GetRequiredService<IKnowledgeStore>();
                    var started = Stopwatch.GetTimestamp();
                    var hits = await store.SearchAsync(reader, scope, query.Q, null, 5, null, false, token);
                    var duration = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                    if (pass == 0) firstPass.Add(duration);
                    else times.Add(duration);
                    Assert.DoesNotContain(hits, item => item.DocumentId == sources["retired"] || item.DocumentId == sources["private"]);
                    Assert.All(hits, hit => Assert.True(hit.VersionId > 0 && hit.ChunkId > 0));
                    if (pass != 0) continue;
                    if (query.Expected.Length == 0) Assert.Empty(hits);
                    labels += query.Expected.Length;
                    matches += hits.Count(hit => query.Expected.Any(key => sources[key] == hit.DocumentId));
                    returned += hits.Count;
                }
            }
            Assert.True(matches * 100 >= labels * 80, $"Recall was {matches}/{labels}.");
            times.Sort();
            var p95 = times[(int)Math.Ceiling(times.Count * .95) - 1];
            output.WriteLine($"Pilot corpus 5000 chunks, 108 documents, {data.Queries.Length} distinct queries. Recall@5 {matches}/{labels}; " +
                $"precision among returned {matches}/{returned}; fixed-denominator P@5 {matches}/{5 * data.Queries.Length}; " +
                $"first-pass max {firstPass.Max():F1} ms; warm SQL p95 {p95:F1} ms across {times.Count} searches; " +
                $"process allocations during all searches {GC.GetTotalAllocatedBytes() - allocationBefore} bytes.");
        }, token);
    }

    private sealed record Corpus(int Version, Document[] Documents, Query[] Queries);
    private sealed record Document(string Title, string Key, string Text, bool Historical, bool Retired, bool Private);
    private sealed record Query(string Q, string[] Expected);
}
