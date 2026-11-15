# Knowledge base

## Publish a source

Open **Knowledge**, choose an application and environment, and import Markdown as a draft. Administrators enter a stable source identifier, title and type. Historical incident summaries require a resolved incident in the same scope. Review the draft and select **Publish approved version**. The reviewer supplies the historical resolution and confirms any root cause before publishing. The system does not publish incident reports automatically.

A document has one mutable draft at a time. Saving after publication creates a new numbered version. A published version's Markdown, chunks, hash and approval remain unchanged. Search uses only the current published version. Explicit links to superseded published versions remain readable under current scope grants. Retiring the current version retires the document and excludes it from search. Administrators can still inspect retired records in the editor. Responders and Viewers can read eligible published versions in their granted scopes.

Import accepts Markdown text in a bounded JSON request. It normalizes line endings and limits the text to 40,000 characters, headings to 160 characters, and each line to 2,000. The source identifier is metadata. IncidentPrism never fetches it. The preview renders headings, paragraphs, simple lists and code blocks as React text. HTML and link syntax remain inert.

## Storage, indexing and recovery

SQL Server compatibility level 160 uses ordinary tables and binary vectors. `20261114101628_KnowledgeBase` adds `KnowledgeDocuments`, `DocumentVersions`, `DocumentChunks`, `KnowledgeEmbeddings` and `KnowledgeIndexes`, and a nullable chunk foreign key to existing AI citations. Keys enforce unique source identity, historical incident ownership, version number and hash, chunk order and hash, and chunk/model pairs. A document rowversion fences stale edits. Scope mutations use a transaction-owned application lock. Embeddings are generated and validated before the approval transaction commits publication, chunks, vectors, and audit records together.

The chunker splits Markdown at headings and prefers line or word boundaries for long sections. The defaults are 900 characters per chunk and 120 characters of overlap. Per-version SHA-256 deduplicates repeated chunks. Original Markdown and immutable chunk provenance stay in SQL. `Knowledge:ChunkSize`, `Knowledge:Overlap`, `Knowledge:CandidateLimit` and `Knowledge:MinimumScore` tune the behavior.

The local deterministic provider supplies `hash-v1` (128 dimensions) and `hash-v2` (192 dimensions). It hashes normalized terms into numeric bins and makes no network requests. Vectors are little-endian float32 blobs with model, provider, dimensions, generation time and source hash. Cosine rejects invalid shapes and non-finite values. The fixture models measure retrieval contracts and do not establish model semantics.

To stage a replacement index, POST `{"model":"hash-v2","activate":false}` repeatedly to the scoped `/index` route. Each call indexes up to 80 missing chunks. When `ready` is true, repeat with `activate:true`. Activation revalidates coverage under the publication lock. Interruption leaves the prior active index in place and the next call resumes missing work. Previous model vectors remain available for switching back. No partial publication is visible if embedding generation fails.

## Retrieval

SQL applies scope, type and current-publication eligibility before selecting a bounded shortlist. Up to three quarters of the shortlist come from lexical matches, with the remaining slots filled by recent candidates. Search loads at most 256 vectors by default and computes exact cosine within that shortlist. The hybrid score is 60% nonnegative cosine and 40% normalized exact-token overlap. Tokens containing digits carry triple lexical weight. Ties use chunk IDs, and at most one result per document is returned. The default minimum score is 0.18. Scope, active embedding version and publication eligibility are rechecked before returning excerpts. There is no application result or authorization cache.

The default result count is five, capped at 20. The shortlist limits semantic coverage for older documents that share no query terms. Sparse results and empty results are valid.

| Method and path under `/api/scopes/{scopeId}/knowledge` | Contract |
| --- | --- |
| `GET /` | Filter by `type`, `state`, `sort` and `page`. |
| `GET /{documentId}?version={versionId}` | Document, exact version, history and section IDs. |
| `GET /search?q=...&type=...&limit=5` | Ranked published excerpts with document, version and chunk IDs. |
| `POST /` | Admin creates a draft using `title`, `source`, `type`, `markdown`, optional `incidentId` and `allowFixtureAnalysis`. |
| `PUT /{documentId}/draft` | Admin saves Markdown using the document's current `version` rowversion. |
| `POST /{documentId}/versions/{versionId}/publish` or `/retire` | Admin approves or retires using the current `version` rowversion. |
| `POST /index` | Admin stages a batch or activates a complete model index. |

Types are Runbook (0) and HistoricalIncident (1). Publication states are Draft (0), Published (1) and Retired (2). Mutations require the existing antiforgery token. Inaccessible resources return 404. Admin-only operations in a visible scope return 403. Duplicate sources and stale writes return 409.

## Incident analysis and egress

The Milestone 8 fixture investigation can invoke the approved runbook diagnostic. It retains exact publication and section checks. Hosted investigation declarations omit that tool. [AI Investigation](AI_AGENT.md)

Incident details suggest approved runbooks and historical summaries using the failure category. The fixture worker can add up to three approved, opted-in knowledge excerpts to the existing bounded analysis packet. Historical context can inform investigation suggestions. The output validator rejects knowledge citations as direct observations of the current incident. Fixture recommendations use fixed wording, so embedded instructions remain data and the stored report carries only a generic citation label. The worker verifies citation scope, document, exact version, chunk and publication state again before committing.

OpenAI receives the existing Milestone 6 packet. The adapter rejects any packet carrying a knowledge citation. This release has no external disclosure path for knowledge content, and it makes no embedding API calls. OIDC scope revocation blocks report and source access. Retired knowledge citations preserve a citation slot while withholding source content and navigation. Older Milestone 6 reports have a null chunk reference and remain readable.

## Evaluate and troubleshoot

Run `dotnet test -c Release` with `OPSPILOT_TEST_SQLSERVER` set for disposable database tests. `tests/IncidentPrism.IntegrationTests/Fixtures/knowledge-v1.json` provides labeled synthetic cases for known failures, a historical summary, retired and private sources, and a missing answer. The SQL harness seeds 5,000 chunks, measures five passes over the queries, and checks scope and publication eligibility. The existing [Playwright smoke](INCIDENT_MANAGEMENT.md#verify-and-troubleshoot) exercises approval, exact-version navigation, and retirement.

The local evaluation used 5,000 chunks across 108 documents and seven distinct queries. Recall@5 was 8/8 (100%). Precision among returned hits was 8/10 (80%). Fixed-denominator Precision@5 was 8/35 (22.9%), counting empty slots for sparse and no-answer queries. The missing-answer query returned no hits. The run returned no retired or cross-scope hits. Hybrid search p95 was 74.1 ms across 28 warm searches. The slowest first-pass search was 120.2 ms. There was no application cache. SQL and runtime caches warmed naturally. Process-wide allocation during all 35 searches was about 111 MB cumulative, which includes the test harness and is not peak memory.

The test host used Windows, an AMD Ryzen 5 9600X with 12 logical processors, about 31 GiB available physical RAM, and a local SQL Server 17.0 instance with disposable databases at compatibility level 160. Native SQL Server 2022 remains unverified. The migration uses standard SQL storage and no native vector type. One-section publication took 52.9 ms over HTTP, single-scope index generation and activation took 51.9 ms, and a separate 90-chunk sample took 4.9 ms to chunk and 4.9 ms to embed. Scoring 900 candidates in memory took 1.4 ms for lexical matching and 2.3 ms for cosine. The browser smoke displayed the fixture RAG report in 1.81 seconds with six citations, including the versioned knowledge citation.

If a result is missing, verify the active scope, publication state and index activation. For a stale edit, reload the document before retrying. If a historical citation is unavailable, check its version's publication state and the viewer's current grant. Real-model relevance remains unevaluated.
