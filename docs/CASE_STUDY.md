# IncidentPrism engineering case study

## Problem and objectives

An on-call engineer can see repeated failures in logs without knowing whether they belong to the same incident, span multiple services, or match prior fixes. IncidentPrism connects those signals while preserving the scope that authorized each read. The workflow begins with a registered producer and ends with an auditable resolution that can reference the evidence used. The project is exercised with synthetic telemetry.

## Architecture and technology choices

The modular monolith hosts ASP.NET Core controllers and background workers around a C# Application project. Infrastructure implements EF Core persistence and adapters for Seq, knowledge storage, and AI. React and TypeScript provide a single operator console behind the same origin as the API. .NET 10 provides the hosting, OIDC, validation and background-service infrastructure. Keeping the rules and typed ports in C# lets unit tests exercise decisions without a host.

SQL Server holds registry permissions, incidents, timelines, audit, knowledge, leases and AI usage. EF Core maps the schema and versions changes. SQL transactions protect related writes, and tested migrations support repeatable upgrades. OpenTelemetry gives the two sample services a common log and trace protocol. Collector handles bounded batching and retries, and Seq stores and queries the telemetry. [System and deployment diagrams](diagrams/README.md)

| Decision | Tradeoff |
| --- | --- |
| Modular monolith | Fewer deployable components and straightforward transactional boundaries. Independently scaled workers or feature deploys would require extracting work from the shared host. |
| SQL Server for operational data | Existing constraints, transactions, and restore tooling cover lifecycle and coordination. An additional incident store would add consistency and recovery work. |
| Seq for telemetry | Purpose-built log and trace queries keep event volume outside the transactional schema. Evidence links rely on Seq retention and backend availability. |
| Exact cosine scoring over a bounded SQL shortlist | Works on SQL Server 2022 and keeps filtering near the authorization model. Recall depends on the shortlist and on the embedding model. Revisit the retrieval backend after larger corpus measurements. |
| Explicit C# agent orchestration | Typed proposals, enforceable per-turn limits, and narrow diagnostic ports simplify testing and auditing. New tools require an explicit contract and implementation. |

## Engineering challenges

- **Producer trust and scope.** The OTLP gateway resolves a credential to an enabled SQL service registration and rebuilds scope and identity metadata. The Collector uses a different relay credential. Query authorization combines the OIDC identity and current SQL grants before the scope is passed to Seq. Knowing a trace ID alone confers no access. [Telemetry](TELEMETRY.md)
- **Detection and incident consistency.** Event-time slices include bounded replay overlap. A SQL fence rejects an expired lease holder. A complete slice, occurrence deduplication, incident changes, and checkpoint advance commit together. Filtered uniqueness restricts active episodes for each fingerprint. Interactive updates carry a rowversion, and lifecycle, timeline and audit entries commit together. [Incident management](INCIDENT_MANAGEMENT.md)
- **AI provenance and costs.** The provider abstraction supports a deterministic fixture and an OpenAI Responses adapter. Runs are idempotent and reserve usage against daily limits before provider work. A structured response must pass validation and cite IDs from the scoped evidence packet. An uncertain hosted outcome retains its reservation and is surfaced for review. [AI integration](AI_INTEGRATION.md)
- **Knowledge versioning and retrieval.** Approved Markdown is chunked by section and indexed with its version, hash and embedding identity. Authorization and publication status restrict candidate selection. SQL narrows candidates and C# combines lexical matching with cosine scores. A citation can open the exact version and chunk. An incomplete replacement index stays inactive. [Knowledge base](KNOWLEDGE_BASE.md)
- **Untrusted evidence and tool authorization.** The server binds incident and user identity and validates each tool proposal, budget and access grant. The dispatcher exposes only four typed reads in the fixture. Tool decisions and evidence counts persist in SQL. The hosted adapter emits a smaller structured packet and excludes knowledge text and the runbook tool. A citation proves evidence provenance, and reviewers still assess whether it supports the claim. [AI Investigation](AI_AGENT.md)
- **Recovery and deployment.** The non-root Linux image bundles React with the API. Caddy terminates HTTPS, the API uses mounted secrets and a certificate-encrypted key ring, and data services sit on private networks. SQL migrations run explicitly. Retention protects active and held incidents. A verified backup restores to a separate database for inspection before any cutover. [Deployment](DEPLOYMENT.md) · [Disaster recovery](DISASTER_RECOVERY.md)

## Evidence from verification

Hosted verification ran 55 unit tests and 26 integration tests on native SQL Server 2022 with zero skips. The Linux image served the real React bundle over TLS and restarted successfully. The separate authenticated browser demo exercised a local Keycloak realm, two instrumented services, three detection rules, scoped telemetry, knowledge publication, fixture reports and a complete incident lifecycle. [Hosted baseline](https://github.com/loringjini25/OpsPilot-AI/actions/runs/43647810551) · [Browser demo](DEMO.md)

The five-minute 25 and 100 synthetic logs/s runs acknowledged 7,500 and 30,000 records, with 30 of 30 sampled Seq records queryable in each run. Twenty overlapping read loops sharing one scoped identity completed 13,711 and 13,910 requests with zero errors. Dashboard p95 was 453 ms and 149 ms, respectively. In a separate pre-burst test, a qualifying incident appeared after 2.25 seconds. The disposable SQL database recovered in 5.01 seconds after coming online, and the Seq outage drill found buffered data in 4.64 seconds including its deliberate hold. A full backup restored to a separate database with the expected recovery marker. [Test conditions and resource observations](OPERATIONS.md) · [Recovery evidence](DISASTER_RECOVERY.md)

## Limits and future work

Ready for an isolated synthetic pilot. Acknowledgements and a bounded Seq sample give complementary evidence about ingestion. Longer mixed-signal workloads, distinct operator identities and concurrent writes require separate capacity verification. The local restore establishes a recovery point in a small test database. Off-host recovery and log-chain drills still need to establish the one-hour RPO and four-hour RTO.

Before staging, validate integrated Linux OIDC, prior-image rollback, Collector and multi-replica failures, storage pressure, Seq retention expiry, and third-party image exposure. A formal security assessment and approved live OpenAI and embedding relevance evaluations remain production gates. [Release gates](RELEASE_NOTES.md#readiness-and-release-gates)
