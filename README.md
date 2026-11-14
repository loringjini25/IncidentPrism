# OpsPilot AI

OpsPilot AI brings structured logs, exceptions, and distributed traces into an incident workspace so responders can identify affected services, investigate failures, and document resolutions. Optional AI analysis uses scoped evidence to produce cited reports and hypotheses for engineer review.

## Product definition

| User | Operational problem | Primary workflow |
| --- | --- | --- |
| On-call engineer | Repeated failures are buried in logs spread across services. | Filter active incidents by environment and severity, acknowledge an incident, inspect correlated evidence, and assign an owner. |
| Service owner | Downstream failures can obscure the failing dependency and the extent of the impact. | Follow an error from a log into a trace, check related services and timestamps, add findings, and resolve the incident with a written explanation. |
| Platform administrator | Service identities, telemetry access, and retention vary across teams. | Register an application and its environments, verify telemetry identity, grant access, and audit changes. |
| Incident reviewer | Previous incidents and runbooks are hard to find during response. | Review a resolved timeline and its evidence. After the knowledge base ships, search approved runbooks and prior incidents. |

## Platform through Milestone 9

- Register applications, environments, and service identities. Authenticate users and enforce role and application-environment scope.
- Ingest and search structured logs, exceptions, and distributed traces emitted by instrumented sample services. Filter by application, environment, service, time, severity, and trace ID.
- Detect repeated HTTP 500s, database connection failures, and SQL command timeouts with deterministic rules. Create manual incidents and exercise the three implemented rules with synthetic services.
- Track severity, status, assignment, comments, investigation notes, resolution history, and linked evidence. Show registered applications, health, active incidents, recent exceptions, error trends, severity distribution, and service-level failures.

Milestone 6 adds on-demand analysis and report history. The fixture provider runs locally without API credentials. [AI integration](docs/AI_INTEGRATION.md)

Milestone 7 adds scoped Markdown runbooks and reviewed historical summaries, versioned citations, and hybrid retrieval. [Knowledge base](docs/KNOWLEDGE_BASE.md)

Milestone 8 adds an optional AI Investigation workspace with bounded, audited diagnostic reads and incident-specific questions. [AI Investigation](docs/AI_AGENT.md)

Milestone 9 adds a Linux deployment, readiness and operations monitoring, retention, recovery procedures and synthetic workload testing. [Deployment](docs/DEPLOYMENT.md) · [Operations](docs/OPERATIONS.md) · [Disaster recovery](docs/DISASTER_RECOVERY.md)

## Initial operating assumptions

Start with one organization per deployment, one operator console, and instrumented HTTP and background services. Use synthetic operational data in local development, CI, and portfolio demos. Plan for Windows development and Linux containers on x64. Treat the following figures as starting targets for measurement in Milestones 4, 5, and 9.

| Requirement | Initial target |
| --- | --- |
| Pilot capacity | 10 application-environment pairs, 20 concurrent operators, 25 telemetry records/second sustained and 100/second for five minutes, across logs and spans. Measure record size and on-disk growth. |
| Responsiveness | p95 under two seconds for dashboard and scoped incident reads at pilot load. Eligible incident visible within two minutes of a configured rule threshold in healthy conditions. |
| Resilience | Incident writes, history, and detection progress survive process restart. Alert on stalled detection or lost telemetry. Health shows unknown or stale when evidence is insufficient. |
| Security | Scope every resource read and write, require encrypted connections in deployed environments, and record administrative and incident mutations. Redact telemetry before storage and check it again before external AI egress. |
| Retention | Start with 14 days for logs and traces, 365 days for incident and audit records, and 90 days for AI runs. Validate storage and organizational requirements before production. |
| Recovery | Target a one-hour recovery point and four-hour recovery time for SQL incident data in the pilot. Verify with a restore exercise. |
| Offline operation | After caching dependencies and images, run the platform and synthetic scenarios without external AI. Use deterministic AI fixtures for automated checks and evaluate local Ollama separately. |

## Project status and setup

Milestone 5 adds background detection, a scoped incident dashboard and lifecycle workflows to the .NET 10 API and React application. Running the public dashboard and process liveness requires no database credentials, identity provider, or AI API key. See [Incident management](docs/INCIDENT_MANAGEMENT.md) for setup, rules and verification.

### Prerequisites and Visual Studio

- Use a .NET 10 SDK that satisfies `global.json`. The installed `10.0.301` SDK was used for local verification. For a supported fresh setup, use the `10.0.4xx` band and Visual Studio 2026 version 18.9 or newer, or use the CLI with VS Code. [Microsoft SDK and IDE matrix](https://learn.microsoft.com/dotnet/core/porting/versioning-sdk-msbuild-vs)
- Use Node.js 24 LTS with npm available. `src/OpsPilot.Web/.node-version` records the version used locally and in the CI definition. [Node.js release schedule](https://nodejs.org/en/about/previous-releases)
- In Visual Studio 2026 with the **ASP.NET and web development** workload, use **File → Open → Project/Solution** to open `OpsPilotAI.slnx`. Set `OpsPilot.Api` as the startup project, select its launch profile, and press **F5**. Start the frontend separately.

### Clone the repository

Use a GitHub account with access to the private [OpsPilot-AI repository](https://github.com/loringjini25/OpsPilot-AI).

```powershell
git clone https://github.com/loringjini25/OpsPilot-AI.git
Set-Location OpsPilot-AI
```

### Run locally

From the repository root, start the backend in one PowerShell terminal.

```powershell
dotnet run --project src/OpsPilot.Api --launch-profile OpsPilot.Api
```

From the repository root, start the frontend in a second terminal.

```powershell
Set-Location src/OpsPilot.Web
npm ci
npm run dev
```

Open [the dashboard](http://127.0.0.1:5173). The API listens on loopback port 5080. The [liveness endpoint](http://127.0.0.1:5080/health/live) returns HTTP 200 and `{"status":"Healthy"}`. The [OpenAPI document](http://127.0.0.1:5080/openapi/v1.json) is available in Development. Stop the backend and select **Check now** to see the unavailable state. Restart the backend and check again to verify recovery.

If Node is available but npm is missing from PATH, a standalone npm CLI can run through Node. Replace each `npm` invocation with `node <absolute-path-to-npm-cli.js>` followed by the same arguments. The setup above uses loopback HTTP and a same-origin Vite proxy. Serve the production bundle behind the same origin as the API when adding deployment infrastructure.

### Set up the local database

Use a local SQL Server 2022 Developer instance and SQL Server Management Studio or `sqlcmd`. The PowerShell example uses the default local instance and Windows authentication. First confirm the instance and check whether the development database name is already in use.

```powershell
sqlcmd -S localhost -d master -E -C -b -Q "SELECT @@SERVERNAME AS Instance, SERVERPROPERTY('ProductVersion') AS Version; SELECT name FROM sys.databases WHERE name = N'OpsPilot_Dev';"
```

Once you have verified the instance and that the name is free, create the database and apply the migration.

```powershell
sqlcmd -S localhost -d master -E -C -b -Q "CREATE DATABASE [OpsPilot_Dev];"
if ($LASTEXITCODE -ne 0) { throw 'Could not create the new OpsPilot_Dev database.' }
sqlcmd -S localhost -d master -E -C -b -Q "ALTER DATABASE [OpsPilot_Dev] SET COMPATIBILITY_LEVEL = 160;"
if ($LASTEXITCODE -ne 0) { throw 'Could not set SQL Server compatibility level.' }
dotnet tool restore
$env:ConnectionStrings__OpsPilot = 'Server=localhost;Database=OpsPilot_Dev;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=5'
dotnet ef database update --project src/OpsPilot.Infrastructure --startup-project src/OpsPilot.Api
```

Use the same shell for `dotnet run`, or store the local value in Development user secrets with `dotnet user-secrets set "ConnectionStrings:OpsPilot" "$env:ConnectionStrings__OpsPilot" --project src/OpsPilot.Api`. For other environments, supply `ConnectionStrings__OpsPilot` through environment configuration or a secret provider. Require encryption and certificate validation for deployed connections. The `TrustServerCertificate=true` and `-C` options in the example are for the trusted local development instance. [SqlClient encryption and certificate validation](https://learn.microsoft.com/en-us/sql/connect/ado-net/encryption-and-certificate-validation)

Run the following from the repository root to generate a reviewable deployment script. A deployment principal applies the script to the verified target at compatibility level 160. The API does not apply migrations on startup. Use a separate runtime identity with only its required data permissions. [EF Core migration deployment](https://learn.microsoft.com/en-us/ef/core/managing-schemas/migrations/applying)

```powershell
dotnet tool restore
New-Item -ItemType Directory -Force -Path artifacts | Out-Null
dotnet ef migrations script --idempotent --output artifacts/opspilot-registry.sql --project src/OpsPilot.Infrastructure --startup-project src/OpsPilot.Api
# After reviewing the script and verifying the target, run as the migration principal:
sqlcmd -S $deploymentServer -d $deploymentDatabase -E -N -b -i artifacts/opspilot-registry.sql
```

### Verify locally

From the repository root:

```powershell
dotnet restore
dotnet build --no-restore --configuration Release
dotnet test --no-build --configuration Release
Set-Location src/OpsPilot.Web
npm ci
npm run lint
npm run build
```

To include the SQL Server integration test, set a separate connection to `master` on an instance reserved for development or testing. The login needs permission to create and remove its own databases. The test creates a uniquely named `OpsPilot_Test_*` database, migrates it, verifies the schema and persistence, and drops that database. The test is reported as skipped when the variable is unset.

```powershell
$env:OPSPILOT_TEST_SQLSERVER = 'Server=localhost;Database=master;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=5'
dotnet test -c Release
Remove-Item Env:OPSPILOT_TEST_SQLSERVER
```

See [development status](docs/DEVELOPMENT_STATUS.md#milestone-3b--authentication-authorization-and-registry-management) for verification results and outstanding checks.

### GitHub Actions

The CI workflow runs on pushes to `main` and on pull requests. Two Linux jobs run the .NET 10 Release restore, build, and test checks and the Node.js 24 clean install, lint, and build checks. The two SQL Server integration cases report as skipped in hosted CI. Run them locally with a disposable SQL Server using the instructions above. The workflow uses read-only repository permissions and contains no deployment step. [CI workflow](.github/workflows/ci.yml) · [Hosted runs](https://github.com/loringjini25/OpsPilot-AI/actions)

### Run the authenticated registry

Apply the database migrations above before enabling sign-in. The [authentication and registry guide](docs/REGISTRY.md) covers the local Keycloak realm, HTTPS Vite proxy, first administrator, permission model, and API endpoints.

### Explore telemetry

Follow the [telemetry guide](docs/TELEMETRY.md) to configure the Collector and Seq, register producers, run the synthetic services, and investigate correlated logs and traces in React.

- [Architecture and solution layout](docs/ARCHITECTURE.md)
- [Database design](docs/DATABASE_DESIGN.md)
- [AI architecture](docs/AI_ARCHITECTURE.md)
- [Technical decisions and dependency checks](docs/DECISIONS.md)
- [Milestones and acceptance criteria](docs/ROADMAP.md)
- [Development status and technical risks](docs/DEVELOPMENT_STATUS.md)
