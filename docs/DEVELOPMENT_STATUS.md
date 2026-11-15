# Development status

## IncidentPrism rebranding and API documentation

The renamed solution and packages retain the existing SQL database and ten migrations, the local OIDC session and encrypted profile, and the telemetry contracts. Swagger UI runs behind the Development administrator policy and uses the same-origin session and antiforgery endpoint. Local verification covered 62 unit and 30 integration tests, native Windows startup, and the full Edge regression. The browser submitted an authenticated Swagger GET and a disposable POST, rejected a write without CSRF, and confirmed anonymous, Viewer and out-of-scope access boundaries. The existing StaffLoan registration stayed at checkpoint 63. [API documentation](API_DOCUMENTATION.md)

## Visual Studio integrated startup

Verified the shared F5 profile in Visual Studio Professional 2026 18.7.2. It started the API under the managed debugger and Vite with the checkout-local Node 24.22.1. The default browser opened the trusted HTTPS console. Verification covered liveness, readiness, Keycloak administrator sign-in, Telemetry, Data Sources, a C# breakpoint, React fast refresh without a reload, and switching between F5 and the PowerShell launcher. Shift+F5 released application ports while Keycloak, Seq, and Collector stayed available. [Visual Studio setup](DEVELOPER_SETUP.md#visual-studio-2026)

## Configurable SQL Server Data Sources

The Admin wizard discovers and maps approved SQL Server tables. Sources have independent leases, checkpoints, incident fingerprints and evidence links. The schema upgrade preserves the existing `SL_New.dbo.Logs` binding. [Data Sources setup and verification](DATA_SOURCES.md)

Local verification passed 90 backend tests with SQL Server enabled and the frontend lint and production build. The Edge SQL source scenario registered `SL_New.dbo.Logs` and a disposable table on the same API process. The first source initialized at ID 63. The synthetic source initialized at ID 1, detected a new error at ID 2, and recovered its checkpoint after restart. Its incident evidence and fixture AI linked to the authorized record. The live IncidentPrism database retained the original source registration and checkpoint through the upgrade.

## Milestone 10 — Portfolio release

The private candidate includes the reviewed screenshots, system and workflow diagrams, a runnable authenticated demo, engineering case study, final release notes, and interview material. The Playwright walkthrough used real local SQL, Keycloak, Seq and Collector, with fixture AI. [Demo](DEMO.md) · [Release notes](RELEASE_NOTES.md)

## Milestone 9 — Production readiness

The Linux pilot image, Compose deployment, readiness and operations console, SQL retention and recovery procedures, and hosted pilot verification are implemented. Hosted checks ran the full suite on native SQL Server 2022 and exercised HTTPS container startup, health and restart. Local five-minute browser runs measured dashboard p95 of 453 ms at 25 records/s and 149 ms at 100 records/s. The local stack recovered from SQL and Seq outages, and Milestone 8 read incidents on the upgraded schema. The current classification is ready for an isolated synthetic pilot. Integrated Linux OIDC, application image rollback, off-host recovery, live-model evaluation and a formal security assessment remain open. [Deployment](DEPLOYMENT.md) · [Operations](OPERATIONS.md) · [Disaster recovery](DISASTER_RECOVERY.md)

## Milestone 8 — Read-only AI Investigation

The shared queue runs bounded investigations with scoped diagnostic tools, audited activity and cited reports. Local Release build, 78 backend tests with SQL Server, frontend install/lint/build, and the Playwright fixture smoke passed. The hosted OpenAI path was exercised with simulated transport. [AI Investigation](AI_AGENT.md)

## Milestone 7 — RAG Knowledge Base

The knowledge module adds scoped Markdown publication, versioned document and chunk provenance, bounded hybrid search and fixture citations. The hosted adapter retains its existing evidence egress boundary. Release verification passed 63 tests with disposable SQL Server enabled, and the local browser workflow exercised versioned citations, revocation and retirement. The 5,000-chunk fixture recorded 74.1 ms warm hybrid p95. [Knowledge base](KNOWLEDGE_BASE.md)

## Milestone 6 — AI Integration and Evidence-Based Incident Summaries

The optional AI pipeline queues incident analyses, minimizes authorized evidence, validates structured reports, and stores citations and usage. Local Release build, 57 backend tests with SQL Server enabled, frontend install/lint/build, and live Playwright fixture smoke passed. The OpenAI transport is tested offline. See [AI integration](AI_INTEGRATION.md) for configuration, results, and live-provider limits.

## Milestone 5 — Incident Detection and Management

The API hosts the deterministic Seq detector, and SQL Server persists incidents, evidence, history, rule overrides, checkpoints and leases. Responders can manage incidents in the scoped React console. The additive M4-to-M5 upgrade preserved registry rows in disposable SQL Server. Release restore/build, frontend lint/build, 51 backend tests with SQL Server enabled, and the live Playwright smoke passed locally. See [Incident management](INCIDENT_MANAGEMENT.md) for the measured timings and limitations.

## Milestone 4 — Telemetry collection and exploration

Implemented the SQL-backed producer registry, authenticated OTLP gateway, Collector and Seq configuration, scoped query API, sample workload, and React telemetry explorer. The development stack was exercised with native Collector Contrib 0.165.0 and Seq 2026.1.17182 on Windows, real Keycloak, disposable SQL Server 2025 at compatibility level 160, and Edge. See [setup, limits, and API contracts](TELEMETRY.md).

The downstream HTTP 500 produced three linked spans and four exception records for one trace. The trace was queryable in about one second. Edge opened the exception, its span hierarchy, and related logs, including at a 390 px viewport. Known trace IDs could not bypass scope checks. An existing Viewer session lost access on its next request after revocation.

Eight concurrent requests produced eight distinct traces and all 16 expected scenario logs were queryable. The five local sample queries took 7–12 ms. During a short Seq outage, queries returned 503. Collector retries delivered the buffered logs after restart, with recovery observed at about 5.9 seconds. Unknown and disabled producer credentials were rejected. A forged scope and service name were replaced, and synthetic secret text was absent from the stored result. These measurements cover a small local workload.

Release build passed without warnings, all 36 tests passed with isolated SQL Server enabled, and frontend clean install, lint, and build passed. EF reported no pending model changes. Direct SQL Server 2022 and production deployment remain unverified. Native processes were used for the live run because Docker is unavailable locally. Hosted CI validates Compose and Collector configuration. The development npm lint advisory remains.

## GitHub source control and CI

The private repository is [loringjini25/OpsPilot-AI](https://github.com/loringjini25/OpsPilot-AI). See the [README](../README.md#clone-the-repository) for clone and local setup commands. The Linux CI workflow runs for pushes to `main` and on pull requests. It checks the .NET 10 Release build and tests and the Node.js 24 clean install, lint, and build.

The first hosted run passed both jobs for the 72-file initial commit. Backend results were 27 passed, two skipped, and zero failed. Both skips are SQL Server integration tests that require a disposable database. All 29 tests passed locally with disposable SQL Server during Milestone 3B. [First hosted run](https://github.com/loringjini25/OpsPilot-AI/actions/runs/43478114207)

The initial local and remote Git trees matched. The staged review found no credentials or production data. The environment blocked deletion of the temporary OIDC smoke-test directory. Git ignores `artifacts/`, and the smoke-test directory is absent from the published tree.

## Milestone 3B — Authentication, Authorization and Registry Management

Implemented and verified locally. ASP.NET Core owns the confidential OIDC client, secure cookie, sign-out, and antiforgery checks. The React shell adds session and permission states, application and environment management, and scoped grant management. SQL-backed policies and application services enforce access independently of navigation. Audit rows are committed with the corresponding successful mutation. The public dashboard still checks process liveness without database access.

### Verification results

- Restored and built the .NET solution in Release with zero warnings or errors. All 29 tests passed with isolated SQL Server enabled, including the 25 cases carried forward from 3A. Tests cover anonymous and denied requests, protected HTTP redirection, antiforgery, cross-scope isolation, duplicates, archival, grant revocation, and rollback when audit persistence fails.
- Generated and reviewed the additive migration SQL, verified no pending EF Core model changes, and verified fresh installation and upgrade from 3A with registry data preserved. SQL checks used SQL Server 2025 Developer at compatibility level 160. Direct SQL Server 2022 engine verification remains open.
- npm clean install, lint, and production build passed using a temporary npm CLI. The development-only lint-toolchain advisory from 3A remains.
- Edge verified the authenticated workflow against a real Keycloak 26.8.2 development realm and the HTTPS Vite proxy. It checked anonymous dashboard and protected states, secure cookie flags, first-admin bootstrap, application registration, environment creation and association, Viewer access, revocation, and provider and local logout. The smoke test used the local development certificate with browser trust checking disabled in the test context. Setup instructions document trusting the development certificate.

A production identity provider has yet to be verified. The [registry guide](REGISTRY.md) documents local execution, deployment boundaries, and the HTTP API.

## Milestone 3A — SQL Server and Database Foundation

Implemented the application and environment registry, its SQL Server DbContext and scoped async lookup, and migration `20261113171531_InitialApplicationRegistry`. EF Core provider, design package, and local CLI tool are pinned to 10.0.15. The API starts with or without database configuration and exposes process liveness. Registry management has no HTTP routes in this milestone.

### Verification results

- `dotnet restore`, `dotnet build -c Release` and `dotnet test -c Release` succeeded. The build reported zero warnings and errors. All 25 tests passed with the SQL Server test enabled, including the 11 original tests.
- The local SQL Server 2025 Developer instance (17.0.1000.7) was used with newly created databases at compatibility level 160. Verified persistence and UTC archival, case-insensitive identifier uniqueness, pair uniqueness, foreign keys, and restricted deletion. The SQL Server 2022 engine itself still needs verification. The disposable test databases were removed.
- Generated the migration and idempotent SQL script, confirmed no pending model changes, ran the EF CLI update against an isolated database, and verified that reapplying the script preserved a single migration-history entry.
- Edge verified dashboard connectivity through Vite while the API was configured with an unreachable SQL Server. The browser also verified the dashboard's API outage and recovery states.

The [database setup and migration commands](../README.md#set-up-the-local-database) cover development, isolated SQL tests, and reviewed deployments. Hosted CI skips the database test. Use a disposable SQL Server instance to run it locally.

## Milestone 2 — Solution Foundation

Complete and verified locally on Windows. The solution follows the planned modular monolith. Application and Infrastructure are project scaffolds for the next feature work.

| Path | Implemented |
| --- | --- |
| `IncidentPrism.slnx`, `global.json`, `.gitignore` | Five .NET projects, SDK selection, and ignore rules for generated files and local credentials. |
| `src/IncidentPrism.Api` | ASP.NET Core composition and DI, startup options validation, JSON logs, Problem Details, Development OpenAPI, and process liveness. |
| `src/IncidentPrism.Application`, `src/IncidentPrism.Infrastructure` | Class library project boundaries. Infrastructure references Application. |
| `src/IncidentPrism.Web` | React, TypeScript, Vite, Tailwind, and a local card adapted from shadcn/ui. Includes responsive navigation, persisted themes, live health status, and a development proxy. |
| `tests/IncidentPrism.UnitTests`, `tests/IncidentPrism.IntegrationTests` | Options validation tests and HTTP tests via WebApplicationFactory. |
| `.github/workflows/ci.yml` | Linux backend and frontend verification jobs. |

### Verification results

- `dotnet restore` and Release build succeeded with zero warnings and errors. All 11 xUnit cases passed, including startup configuration, liveness, OpenAPI availability by environment, and Problem Details. NuGet audit reported zero vulnerable direct or transitive packages after pinning the patched OpenAPI dependency. [Microsoft.OpenApi advisory](https://github.com/advisories/GHSA-v5pm-xwqc-g5wc)
- `npm ci`, `npm run lint`, and `npm run build` succeeded on Node 24.22.1 with a temporary npm 11.17.0 CLI. The shell still lacks npm on PATH. No global installation or PATH change was made.
- Edge rendered the dashboard on desktop and at 390 px. The browser smoke check covered loading, API connection, backend shutdown, recovery, mobile navigation, and theme persistence. The live API and Vite proxy both returned the expected liveness JSON.
- Repeated restore, Release build, both test projects, npm clean install, lint, and production build from a clean Windows copy of the source.
- `npm audit --omit=dev` found zero vulnerabilities. The full audit reports a moderate transitive minimatch advisory in the lint toolchain. Update ESLint and TypeScript ESLint when their dependency ranges include the patched minimatch major. [minimatch advisory](https://github.com/advisories/GHSA-g3hv-75wg-m249)

The .NET CLI used installed SDK 10.0.301. Visual Studio 2026 18.7 was detected. IDE launch remains unverified. Use the supported SDK and matching IDE in the [setup instructions](../README.md#prerequisites-and-visual-studio) for new development.

## Milestone 1 — Architecture and Technical Planning

The workspace contains the seven planning documents. Product definition and pilot targets are in [the README](../README.md). [Architecture](ARCHITECTURE.md) records the data flow, trust boundaries and proposed solution layout. [Database design](DATABASE_DESIGN.md), [AI architecture](AI_ARCHITECTURE.md) and [technical decisions](DECISIONS.md) specify the proposed interfaces and choices. [The roadmap](ROADMAP.md) defines delivery and verification gates for all ten milestones.

Verified all seven documents and their local links, parsed the architecture diagram with Mermaid, and checked upstream compatibility documentation and frontend package metadata. Builds, application tests, telemetry benchmarks, provider calls and deployments belong to later milestones. The current shell reported .NET SDK 10.0.301 and Node.js 24.22.1, with npm unavailable on PATH. Use a supported .NET 10 SDK feature band and a Node.js installation that includes npm for M2. The supported 10.0.4xx SDK band ships with Visual Studio 2026 18.9. [Microsoft SDK support matrix](https://learn.microsoft.com/dotnet/core/porting/versioning-sdk-msbuild-vs)

## Technical risks and planned validation

| Risk | Practical mitigation | Validate |
| --- | --- | --- |
| Telemetry volume and cardinality | Bound ingress sizes and query windows, normalize route and dependency dimensions, batch exports, preserve detection logs, and apply separate trace sampling where appropriate. Monitor queue fill and drops. | M4 load and burst test |
| Database and storage growth | Keep raw telemetry in Seq. Track on-disk bytes per record, enforce retention, cap evidence excerpts, and monitor SQL data and index growth. Test cleanup and adjust thresholds from measured volume. | M4–5 storage baseline, M9 purge |
| Sensitive information exposure | Minimize at instrumentation, scrub at Collector before storage, and independently enforce field allowlists and redaction on AI egress. Keep prompts and raw payloads out of logs. | M4 redaction cases, M6 egress cases |
| Hallucinated facts or causes | Supply a bounded evidence packet and required citations. Validate references, measure semantic support on labeled cases, and permit abstention. Engineers review conclusions. | M6 eval, M8 end-to-end eval |
| Prompt injection through evidence | Treat logs, comments and documents as data. Limit tool availability and enforce argument validation and access independently of model instructions. | M6 adversarial fixtures, M8 policy tests |
| API usage costs | On-demand jobs, per-run token limits, per-organization daily budget, bounded retry policy, deduplication, and metered usage by model and operation. | M6 metering and budget tests |
| Offline and restricted networks | Pre-cache packages and container images. Use a local test IdP and synthetic workload, deterministic AI adapter, and an optional Ollama path after model download. | M3 local authentication, M6 offline smoke |
| Security and authorization | Enforce OIDC session protection, resource scope, least privilege and separate data-plane credentials. Check all evidence scopes for reports and test revocation and grant changes. | M3 access matrix, M8 tool policy, M9 review |
| Long-running background processing | Persist leases, fencing tokens, checkpoints, retries and deduplication keys. Use bounded batches, deadlines, graceful cancellation and observable terminal states. | M5 restart and duplicate tests, M6 failed-run recovery |
| Observability system reliability | Use Collector retry and bounded persistent export queues where needed. Measure ingress loss and query failures. Monitor pipeline health from a separate signal or external health check, show stale/unknown data, and document replay. [Collector resiliency](https://opentelemetry.io/docs/collector/resiliency/) | M4 outage drill, M9 recovery exercise |

## Open release gates

Readiness is limited to the isolated synthetic pilot. [Release gates](RELEASE_NOTES.md#readiness-and-release-gates) records remaining staging and production validation.
