# Architecture

## System context

IncidentPrism is a modular ASP.NET Core monolith and React SPA. The backend groups use cases around Applications, Incidents, Telemetry, Access, Knowledge and Investigations. The pilot serves the SPA and API on one origin, and Vite proxies API traffic in development. [System and workflow diagrams](diagrams/README.md)

The SQL log connector discovers readable tables inside operator-approved SQL profiles and validates mappings before querying a source. Each application/environment binding polls via its own fenced lease and writes sanitized occurrences, checkpoint updates and scoped evidence to IncidentPrism SQL. The existing Collector relay and fixture AI use that bound evidence. Historical queries read directly from the approved source independently of Seq retention. [Data Sources](DATA_SOURCES.md)

IncidentPrism was previously named OpsPilot AI. The public product name and project identities changed, while the SQL catalog, migration IDs, OIDC realm and client, cookies, Data Protection and user secrets identifiers, and telemetry property names carry forward. The development-only OpenAPI document and Swagger UI use the existing same-origin administrator session and antiforgery policy. [API documentation](API_DOCUMENTATION.md)

```mermaid
flowchart LR
    User[On-call engineer] --> Web[React incident console]
    Web -->|Same-origin HTTPS| API[ASP.NET Core API]
    IdP[OIDC identity provider] <-->|Sign-in and identity| API
    Apps[Instrumented applications] -->|Workload bearer credential and OTLP| Gateway[IncidentPrism OTLP ingress]
    Gateway -->|Resolve workload binding| SQL
    Gateway -->|Authenticated sanitized OTLP| Collector[OpenTelemetry Collector]
    Collector -->|Filtered logs and spans| Seq[(Seq telemetry store)]
    subgraph Host[IncidentPrism .NET host]
        API --> Features[Registry, telemetry and incident use cases]
        Worker[Hosted detection worker] --> Rules[Deterministic rule evaluation]
        Rules -->|Scoped canonical log reads| Seq
        API --> Analysis[Incident analysis API]
        Analysis -->|Queue and report history| SQL
        AiWorker[Hosted analysis worker] -->|Lease, reserve usage, persist report| SQL
        AiWorker -->|Authorized evidence reads| Seq
        API --> Knowledge[Versioned knowledge and retrieval]
        Knowledge -->|Approved versions and embedding indexes| SQL
        AiWorker -->|Scoped knowledge for fixture reports| Knowledge
        AiWorker --> Diagnostics[Authorized read-only diagnostics]
        Diagnostics -->|Incident history and tool activity| SQL
        Diagnostics -->|Trace and failure counts| Seq
        Diagnostics -->|Fixture runbook search| Knowledge
        AiWorker -->|Bounded structured packet| Provider[OpenAI or local deterministic fixture]
        Features -->|Scoped telemetry queries| Seq
    end
    Features --> SQL[(SQL Server)]
    Worker -->|Lease, then atomic incident and checkpoint writes| SQL
```

## Backend and frontend

The SQL application log connector adds fixed, scoped historical SQL reads and a fenced ingestion worker. Normalized events, incident occurrences and the connector checkpoint commit in IncidentPrism SQL. Eligible new rows use the authenticated Collector relay. [SQL log monitoring](SQL_LOG_MONITORING.md)

The pilot image co-hosts React and ASP.NET Core behind Caddy. SQL and the telemetry pipeline use separate Compose networks. Public readiness exposes only availability, and per-replica workload and alert details require an administrator. [Deployment](DEPLOYMENT.md) · [Operations](OPERATIONS.md)

The AI worker uses a separate SQL queue and an optional provider. It rechecks the requesting user's incident scope, constructs an allowlisted evidence packet, validates the structured report and publishes it through the scoped incident API. [AI integration](AI_INTEGRATION.md)

- ASP.NET Core controller-based REST API with DTOs, OpenAPI, Problem Details, consistent pagination, and an application use case per meaningful operation. Use EF Core directly in infrastructure implementations. Introduce narrow ports for telemetry queries, authorization, incident persistence where needed, AI, and knowledge retrieval.
- Keep incident lifecycle invariants and severity rules in plain C#. Start with domain types inside the Application project. Extract a domain project if invariants grow and multiple consumers need to share them.
- A hosted BackgroundService resolves scoped services per batch. SQL Server leases and fencing coordinate the same rule and scope across API replicas. The rule evaluator is independent of the host.
- React and Vite serve the registry, incident dashboard and telemetry explorer. Incident and evidence links encode scope and resource identity in the URL. The dashboard uses accessible HTML tables and CSS bars.
- SQL Server holds operational state and audit data. Seq holds logs and spans. The API gateway authenticates producers and rebuilds telemetry before forwarding to the Collector. The operations snapshot includes ingest counts, detector lag, backlog, and dependency health. Application health reflects recent telemetry, with stale and unknown represented explicitly.

### Milestone 3A database foundation

Application owns the registry entities, identifier rules, and an async active-scope lookup. Infrastructure implements that lookup with EF Core and owns the DbContext, SQL Server mappings, and migrations. The API registers the scoped services and supplies configuration. Registry lookups are internal and have no HTTP endpoint. The lookup will be available to future authorized use cases.

SQL commands use compatibility level 160 and a 30-second command timeout. The provider opens a connection when a database operation needs it. The API starts and serves `/health/live` even with no database configuration or an unreachable server. There is no database readiness endpoint in this milestone. Production migration execution remains an explicit deployment step.

## Application error to investigation

1. A synthetic Payments API request calls an instrumented downstream service. A SQL command times out. The service emits a structured exception event and marks the relevant span as failed. Use W3C trace context, UTC timestamps, service namespace/name, environment, and stable event IDs on eligible detection logs.
2. IncidentPrism authenticates the workload and binds it to an enabled SQL service registration. It rebuilds the payload with trusted scope metadata and an allowlist of fields. The Collector authenticates the IncidentPrism relay separately, batches sanitized logs and spans, and exports OTLP/HTTP to Seq. See the [telemetry guide](TELEMETRY.md).
3. The detector queries Seq by authorized application-environment and bounded UTC windows. Start with canonical failure logs so a failed span and its matching log cannot both increment the threshold. An initial rule example is five distinct HTTP 500 records for a normalized route within five minutes. Database rules use structured failure codes or exception types and a normalized dependency alias. Tune thresholds against synthetic scenarios.
4. Poll on a configurable cadence, initially 30 seconds. Process bounded event-time windows with a short lateness allowance, overlapping re-reads, stable record identity, and deduplication inside each rule evaluation. Derive a deterministic occurrence key from the fingerprint and trace/span identity or Seq event ID. Atomically persist cursor progress and incident changes in SQL after fully reading the bounded slice. Late arrivals beyond the replay horizon still support manual investigation while Seq retains them. [Detection implementation](INCIDENT_MANAGEMENT.md#processing-and-recovery)
5. A filtered unique key allows one open incident per detection fingerprint in scope. Repeated failures update its counts and timeline. After closure, a new episode can open a new incident when fresh qualifying events cross the threshold. Resolve cursor and incident-write races with a lease, fencing, unique constraints, and transactions. Use trace ID first for related spans and logs, and time and service proximity as secondary evidence with lower confidence. Cross-service queries remain within the caller's authorized scope.
6. An engineer inspects the incident, evidence and source traces, adds a note, and records a resolution. In Milestone 6 an on-demand job builds a bounded evidence packet and generates a structured summary. Milestones 7–8 add authorized runbook and historical-incident retrieval and bounded read-only diagnostics. Display facts tied to evidence, hypotheses tied to supporting evidence, and unresolved questions. See [AI architecture](AI_ARCHITECTURE.md).

## Security boundaries

- The Milestone 3B implementation uses a confidential OIDC client and same-origin cookie sessions. The API checks explicit registry and platform-administrator policies. Application services require the current actor, and EF queries filter scoped reads using persisted grants. A registry write rechecks Admin inside the transaction that commits the change and its audit entry. See the [authentication and registry guide](REGISTRY.md).
- Use one configured OIDC provider for operator sign-in and an HTTP-only, secure same-origin session cookie. Apply antiforgery protection to browser state changes. Use a local OIDC fixture for offline work. Map provider issuer and subject to local users. Admin manages registrations and grants. Scoped Viewers read incident and telemetry data. Scoped Responders also update incidents and, from M6, request AI runs. Check that assignees have responder access to the incident scope. Apply resource checks to API and job operations, evidence, and search queries. [ASP.NET Core OIDC](https://learn.microsoft.com/en-us/aspnet/core/security/authentication/configure-oidc-web-authentication?view=aspnetcore-10.0)
- Isolate Collector and Seq management endpoints from public access. Use separate telemetry ingest, query, and administrative credentials. Scope platform query templates in backend code and use storage/network isolation for trust zones when required. Do not expose vendor credentials, raw SQL, or vendor query text to browsers or model tools.
- Use a runtime SQL principal for application data and separate migration credentials. Store secrets in user secrets locally and a managed secret store or protected environment injection in deployed environments. Log decisions and identifiers with sensitive values excluded.
- Model calls leave the platform only after access checks, data classification, minimization, and redaction. Restrict egress to approved provider endpoints. Model tools inherit requester scope and offer bounded read-only operations. See [AI architecture](AI_ARCHITECTURE.md).

## Solution layout

```text
IncidentPrism.slnx
global.json
src/
  IncidentPrism.Api/                  HTTP API, composition, auth, hosted services
  IncidentPrism.Application/          Feature use cases, domain rules and integration ports
  IncidentPrism.Infrastructure/       EF Core, migrations and provider adapters
  IncidentPrism.Web/                  React and TypeScript application
    e2e/                         Playwright scenario and screenshot capture
tests/
  IncidentPrism.UnitTests/            Domain rules and application behavior
  IncidentPrism.IntegrationTests/     In-process HTTP and disposable SQL tests
samples/
  IncidentPrism.SampleServices/       Synthetic instrumented service workloads from M4
deploy/
  compose.telemetry.yaml        Local Seq and Collector
  compose.pilot.yaml            Linux HTTPS pilot
  otel/                         Collector configuration
docs/                           Architecture, decisions, data, AI and delivery plans
.github/workflows/              CI from Milestone 2
```

The API references Application and Infrastructure. Infrastructure implements Application ports and references Application. Application has no reference to ASP.NET Core, EF Core or vendors. Unit tests reference Application. HTTP integration tests reference the API and use its normal startup path. The frontend uses the API contract without a .NET project reference. The first worker runs under the API host. Add a separate Worker project only when workload isolation is justified.
