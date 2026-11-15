# Development roadmap

| Milestone | Objective and main deliverables | Dependencies | Complexity | Acceptance criteria |
| --- | --- | --- | --- | --- |
| 1 — Architecture and Technical Planning | Product journeys and MVP, architecture and Mermaid diagram, solution layout, SQL design, technical decisions, risks, and roadmap. | Project brief | Medium | All seven planning documents exist and agree on boundaries, milestone scope and assumptions. Compatibility sources and open decisions are recorded. |
| 2 — Solution Foundation | .NET solution, API, application and infrastructure projects, React shell, tests, local config, CI. | M1 | Medium | Windows restore, build, tests, browser smoke, and hosted Linux CI passed. |
| 3A — SQL Server and Database Foundation | Registry entities, EF Core context, initial migration, internal registry lookup, and dedicated SQL Server tests. | M2 | Medium | Initial migration applies to a disposable database. Constraints and registry persistence pass on SQL Server. API startup and liveness remain independent of database connectivity. |
| 3B — Authentication and Registry Management | OIDC login, role/scope grants, authorized registry endpoints, security schema and audit. | M3A | High | Upgrade migrations succeed on real SQL Server. OIDC login works. Integration tests cover unauthenticated, wrong-role, cross-scope and permitted requests, and registration/grant mutations are auditable. |
| 4 — Telemetry Collection and Exploration | Authenticated OTLP gateway, Collector, Seq, monitored services, scoped queries, React explorer, and synthetic workloads. | M3B | High | A scripted synthetic failure produces a structured exception and related spans discoverable by trace ID. Unknown producer identities and cross-scope reads are rejected. Redaction, ingress rate and recovery behavior are demonstrated. |
| 5 — Incident Detection and Management | Versioned deterministic rules, SQL checkpoint and lease, incident lifecycle, evidence links, timeline, monitoring dashboard and browser scenarios. | M3B–4 | High | Synthetic HTTP 500s, SQL command timeouts and connection failures each produce one expected incident episode under repeated delivery and restart. Concurrent detectors and edits preserve consistency. Engineers can assign, annotate and resolve an incident through the UI. Measure pilot latency targets. |
| 6 — AI Integration | Asynchronous summaries, optional classification suggestions, provider adapter, schema validation, metering and eval dataset. | M5 | High | An authorized engineer obtains a cited report with facts, hypotheses and unknowns. Contract tests reject invalid citations and scope violations. Hosted eval achieves at least 90% supported factual claims and 80% labeled fact coverage on held-out synthetic cases, with zero observed scope or secret leaks. Fixture tests run without external access. |
| 7 — RAG Knowledge Base | Approved document workflow, versioning, chunking, embeddings, scoped retrieval and citations. | M3B and M6 | High | Versioned sources resolve to approved sections. Tests cover retired and unauthorized content. On a labeled pilot corpus, recall@5 reaches at least 80% and retrieval p95 stays under one second. |
| 8 — AI Investigation Agent | Bounded investigation workflow, incident Q&A, authorized diagnostic reads, tool auditing and evidence-backed reports. | M6–7 | High | A synthetic multi-service incident yields a report with cited supporting and conflicting evidence. Tests cover authorization revocation, malicious source instructions, malformed or out-of-scope tool calls, and deadline and budget enforcement. |
| 9 — Production Readiness | CI/CD hardening, Linux deployment, load and recovery tests, security controls, retention and operational runbooks. | M5–8 | High | Run load and restart scenarios, meet or explicitly revise measured pilot targets, verify restore and cleanup, and demonstrate alerting for ingestion and detection failures. Deployment and rollback are documented and exercised. |
| 10 — Portfolio Release | Private candidate with diagrams, rendered screenshots, a synthetic demo, setup, case study and interview notes. | M9 | Medium | Reproduce the synthetic walkthrough, review release assets and history, and verify the private candidate in CI. |

## Milestones 9–10 delivery

The isolated pilot adds Linux HTTPS, native SQL Server 2022 CI, operational monitoring, retention and recovery tooling. The private candidate packages the authenticated synthetic walkthrough and engineering evidence. The original evaluation targets above remain planning criteria where validation is still open. [Release notes and remaining gates](RELEASE_NOTES.md) · [Demo](DEMO.md)

## Milestone 8 implementation

The incident workspace supports bounded investigation, four typed diagnostics, progress and provenance. Live-model evaluation remains separate. Milestone 9 covers deployment readiness, load and recovery exercises, and operational controls. [AI Investigation](AI_AGENT.md)

## Milestone 7 implementation

Scoped draft publication, versioned retrieval, local fixture embeddings and report citations are implemented. The deterministic pilot measures retrieval behavior and latency. A real embedding-model relevance gate remains open. [Knowledge base](KNOWLEDGE_BASE.md)

## Milestone 6 implementation

The incident analysis queue, OpenAI Responses adapter, deterministic fixture, report viewer and synthetic evaluation are implemented. The quality gates in the table apply to a separately approved live-model evaluation. Milestone 7 adds published, versioned runbooks and historical summaries, scoped retrieval and evidence citations.

## Milestone 5 implementation

The incident module ships the three versioned rules, SQL-backed incident lifecycle and scoped React console. See [Incident management](INCIDENT_MANAGEMENT.md) for the implementation, runbook and validation scope. Milestone 6 adds on-demand summaries that cite authorized incident evidence, with structured outputs, evaluation fixtures and usage limits.

## Milestone 2 scope

- Scaffold IncidentPrism.slnx with API, Application, Infrastructure, UnitTests and IntegrationTests projects. Use net10.0, nullable references, checked-in SDK configuration, and explicit project references.
- Add GET /health/live using ASP.NET Core health checks. Expose a development OpenAPI document and include the liveness contract. Use built-in logging and configuration.
- Scaffold the React/TypeScript Vite shell with Tailwind and a shadcn/ui component. Display API liveness through the development proxy, including loading and unavailable states.
- Add one meaningful unit test for the foundation behavior and an HTTP integration test that boots the API via WebApplicationFactory and checks liveness. Add README setup steps and a GitHub Actions workflow definition for backend and frontend verification. Use local launch profiles and ignored local settings where needed.
- Defer Compose service dependencies, database configuration, authentication, telemetry ingestion, incident workflows, and all AI integration to their scheduled milestones.

## Milestone 2 verification gates

1. From a clean Windows checkout, the documented prerequisites and commands restore the solution and launch the API and Vite dev server. The browser renders the shell, shows healthy API status via the proxy, and shows unavailable status if the API stops.
2. The .NET solution loads with the documented Visual Studio 2026/SDK combination or builds via the CLI. Run `dotnet restore`, `dotnet build --no-restore` and `dotnet test --no-build` successfully. Both test projects execute assertions.
3. In the frontend directory, `npm ci`, `npm run lint` and `npm run build` succeed with the committed lockfile and produce a production bundle.
4. The development OpenAPI document is reachable and the liveness test verifies the HTTP 200 contract. Fresh setup and smoke tests run without database credentials, an identity provider or an AI API key.
5. The Linux CI workflow defines the same restore, build, lint and test checks. Run it in GitHub when a repository and push are authorized. Until then, report local verification and hosted CI execution separately.

## Milestone 3A scope

- Add EF Core 10 persistence and the first migration for applications, environments, and their relationship. Support local SQL Server Developer and explicit migrations.
- Verify migrations and registry constraints against a disposable SQL Server database. Keep application liveness available without database connectivity.

## Milestone 3B scope

- Add the users, roles, scope grants, and audit schema. Provide a repeatable Keycloak realm and use the existing local SQL Server setup.
- Integrate an OIDC provider and same-origin browser sessions. Enforce application-environment grants in backend use cases and provide a local identity provider for offline development.
- Expose registry management only through authenticated, authorized endpoints. Verify upgrades from the 3A migration on real SQL Server. Exercise sign-in, scope and role enforcement, revoked access, and audit records for registration and grant changes.
