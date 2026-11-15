# IncidentPrism — Intelligent Observability & Incident Management

**Monitor. Detect. Investigate. Resolve.**

**AI-powered production incident intelligence platform**

IncidentPrism brings structured logs, distributed traces, and incident history into a scoped workspace. On-call engineers can trace a failure across services, work an incident from detection to resolution, search approved runbooks, and generate reports with links to the underlying evidence.

**Ready for an isolated synthetic pilot.** This private portfolio release uses synthetic workloads and fixture AI. [Release notes](docs/RELEASE_NOTES.md) · [Engineering case study](docs/CASE_STUDY.md)

![IncidentPrism incident dashboard with three incidents detected from synthetic failures](docs/images/incident-dashboard.jpg)

## What it does

| Area | Implemented capabilities |
| --- | --- |
| Registry and access | Application, environment, and service registration with OIDC sign-in and SQL-backed Admin, Responder, and Viewer access scoped to application-environment pairs. |
| Telemetry | OTLP over HTTP/protobuf, registered producer identities, allowlisted telemetry, structured log and exception exploration, and distributed trace trees. |
| Incident response | Deterministic HTTP 500, SQL timeout, and database connection rules; deduplication, assignment, evidence links, notes, and audited resolution. |
| Analysis and knowledge | Queued AI reports with validated citations, approved Markdown runbooks and historical summaries, and versioned hybrid search with exact citation links. |
| AI Investigation | Bounded diagnostic tools for failures, traces, related incidents, and approved runbooks in fixture mode. Tool history is visible alongside the report. |
| Operations | Dependency readiness, checkpoint and queue monitoring, alert transitions, bounded SQL retention, backup and restore, and a Linux Compose pilot. |

## Architecture

```mermaid
flowchart LR
    Console["React console"] -->|"Same-origin HTTPS"| API["ASP.NET Core API"]
    API <-->|"OIDC"| IdP["Identity provider"]
    Services["Instrumented services"] -->|"OTLP and producer identity"| API
    API -->|"Sanitized OTLP"| Collector["OpenTelemetry Collector"]
    Collector --> Seq[("Seq logs and spans")]
    API --> Workers["Detection and analysis workers"]
    API -->|"Authorized telemetry queries"| Seq
    Workers -->|"Evidence reads"| Seq
    API --> SQL[("SQL Server registry, incidents, knowledge")]
    Workers -->|"Leases, checkpoints, and reports"| SQL
    Workers --> Providers["Fixture provider or OpenAI adapter"]
```

[System and workflow diagrams](docs/diagrams/README.md) · [Architecture and trust boundaries](docs/ARCHITECTURE.md) · [Database design](docs/DATABASE_DESIGN.md)

| Layer | Verified versions or configuration |
| --- | --- |
| Backend and data | C# with .NET and ASP.NET Core 10, EF Core SQL Server 10.0.15, SQL Server 2022 CU24 at compatibility level 160 in CI |
| Web | React 19.3.1, TypeScript 6.0.3, Vite 8.3.8, Node.js 24.22.1 |
| Telemetry and identity | OpenTelemetry .NET 1.21.0, Collector Contrib 0.165.0, Seq 2026.1.17182, Keycloak 26.8.2 development realm |
| AI and verification | OpenAI .NET SDK 2.15.0, deterministic fixture provider, local deterministic embeddings, Playwright 1.65.0, Docker Compose, GitHub Actions |

## Screenshots

Screens captured from the running React application with Playwright, using disposable SQL, a local development realm, Seq, Collector, and synthetic sample services.

| Workspace | Screens |
| --- | --- |
| Platform | [Main dashboard](docs/images/dashboard.jpg) · [Application registry](docs/images/application-registry.jpg) · [Operations](docs/images/operations.jpg) |
| Evidence | [Structured log](docs/images/telemetry-log.jpg) · [Distributed trace](docs/images/distributed-trace.jpg) |
| Incidents | [Incident dashboard](docs/images/incident-dashboard.jpg) · [Details](docs/images/incident-details.jpg) · [Resolution timeline](docs/images/incident-timeline.jpg) |
| AI and knowledge | [Cited analysis](docs/images/ai-analysis.jpg) · [Mobile analysis](docs/images/ai-analysis-mobile.jpg) · [Knowledge base](docs/images/knowledge-base.jpg) · [Read-only investigation](docs/images/ai-investigation.jpg) |

## Getting started

### Prerequisites and Visual Studio

Install a .NET 10 SDK compatible with [global.json](global.json) and Node.js with npm matching [the web version pin](src/IncidentPrism.Web/.node-version). Run the CLI on Windows or Linux. On Windows, open [IncidentPrism.slnx](IncidentPrism.slnx) in Visual Studio 2026 and select **IncidentPrism (API + Web)** for integrated F5 startup with the checkout-local Node installation. The authenticated workflow uses SQL Server, Keycloak, Seq, and Collector. Docker Compose is required for the Linux pilot and optional for the native Windows demo. [Visual Studio setup](docs/DEVELOPER_SETUP.md#visual-studio-2026)

In Development, administrators can open **API Documentation** from the console and try authenticated requests in Swagger. [API documentation](docs/API_DOCUMENTATION.md)

### Clone the repository

Use a GitHub account with access to the [private repository](https://github.com/loringjini25/OpsPilot-AI).

```sh
git clone https://github.com/loringjini25/OpsPilot-AI.git
cd OpsPilot-AI
```

### Run the development shell

From the repository root, start the API.

```sh
dotnet run --project src/IncidentPrism.Api --launch-profile IncidentPrism.Api
```

In a second terminal, start Vite.

```sh
cd src/IncidentPrism.Web
npm ci
npm run dev
```

Open the [local dashboard](http://127.0.0.1:5173) and [process liveness](http://127.0.0.1:5080/health/live). These work before the database and sign-in dependencies are configured.

### Set up the local database

Use a dedicated development SQL Server and apply EF Core migrations explicitly. The [setup guide](docs/DEVELOPER_SETUP.md#configure-the-development-database) covers Windows integrated authentication, Linux SQL authentication, and local secrets. Follow the [registry guide](docs/REGISTRY.md) for OIDC and the [telemetry guide](docs/TELEMETRY.md) for Seq and Collector.

## Synthetic demo

The Playwright fixture signs in two test identities, provisions an isolated database and service registrations, and starts both instrumented sample services. It triggers three detection rules, verifies linked logs and traces, runs cited fixture analysis, publishes and retrieves an approved runbook, exercises the four read-only diagnostic tools, and assigns and resolves an incident. The fixture can also capture the screenshots above. [Demo steps and commands](docs/DEMO.md)

## Testing and measured evidence

```sh
dotnet restore
dotnet build -c Release
dotnet test -c Release
cd src/IncidentPrism.Web
npm ci
npm run lint
npm run build
```

Set the disposable SQL connection before running the backend tests to include SQL cases. Standard CI covers .NET, web lint and build, and Collector configuration. Pilot CI runs the backend suite with native SQL Server 2022, exercises Linux HTTPS, scans dependencies and image contents, and packages the image and migration bundle with SHA-based names and checksums. [Setup and verification](docs/DEVELOPER_SETUP.md#verify-the-project) · [Workflows](https://github.com/loringjini25/OpsPilot-AI/actions)

Local five-minute runs at 25 and 100 synthetic logs/s acknowledged 7,500 and 30,000 records. Each run found all 30 sampled logs in Seq. Dashboard p95 was 453 ms and 149 ms, respectively, with twenty concurrent read loops sharing one scoped identity. [Conditions and recovery evidence](docs/OPERATIONS.md#synthetic-pilot-load)

## Security and AI limits

The API derives producer identity from SQL registration, drops arbitrary telemetry text and attributes, and enforces SQL-backed access at resource and tool boundaries. Browser writes use antiforgery tokens. AI requests reserve usage, limit evidence and tool calls, and validate reports and citation IDs before delivery. The agent has no mutation or arbitrary execution tool. [Security review](docs/SECURITY_REVIEW.md)

The browser demo uses fixture AI without API spend. OpenAI request contracts were exercised with simulated transport. Live-model quality, hosted OIDC integration, and relevance with a real embedding model remain open. The hosted provider currently excludes knowledge excerpts and the runbook tool. [AI integration](docs/AI_INTEGRATION.md) · [AI Investigation](docs/AI_AGENT.md)

## Roadmap and portfolio

Milestones 1–5 established the architecture, persistence, scoped access, telemetry, and incident lifecycle. Milestones 6–9 added cited analysis, knowledge retrieval, the read-only agent, and pilot operations. Milestone 10 packages the portfolio demonstration. Longer and mixed pilot loads, integrated Linux sign-in, failure and rollback drills, off-host recovery, and formal security review remain staging work. [Roadmap](docs/ROADMAP.md) · [Release gates](docs/RELEASE_NOTES.md#readiness-and-release-gates)

[Interview outline](docs/INTERVIEW_PRESENTATION.md) · [CV and profile copy](docs/PORTFOLIO_SUMMARY.md)

## License

Repository access is private. No open-source license has been granted for the project.
