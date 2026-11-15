# Developer setup

## Tools and environments

- Install a .NET 10 SDK satisfying [global.json](../global.json), Node.js 24 with npm matching [the pinned version](../src/IncidentPrism.Web/.node-version), and Git. Run commands from the repository root unless a different directory is shown.
- The basic development shell uses the API on loopback port 5080 and the Vite proxy on 5173. Use [the README](../README.md#run-the-development-shell) to start both.
- The authenticated development path additionally needs isolated SQL Server, the Keycloak development realm or an equivalent OIDC provider, Seq, and Collector. Docker Compose can run the local telemetry stack. Native Windows installations work as documented in the linked guides.
- The production-like pilot uses Linux x64 and Docker Compose, mounted secrets, external OIDC over HTTPS, and validated SQL transport. Use [the pilot runbook](DEPLOYMENT.md) for its network, TLS, migration identity, and rollback steps.
- To start the complete authenticated stack with native Windows dependencies, use the [Windows setup, start, stop and verification scripts](../deploy/local/README.md).
- To enable the separate SQL log source, configure its allowlisted connection and register it using the [SQL log monitoring guide](SQL_LOG_MONITORING.md).

## Visual Studio 2026

1. Install the **ASP.NET and web development** workload in Visual Studio 2026. On a new checkout, complete the [native Windows setup](../deploy/local/README.md#first-setup) under the Windows account that will run Visual Studio. Setup installs Node 24.22.1 into the checkout, restores Vite dependencies, applies IncidentPrism migrations and prepares the trusted localhost certificate. Rerun setup when these prerequisites change.
2. Run `./deploy/local/prepare-visual-studio.ps1` from PowerShell 7.4 or later before the first debug session, after rebooting the dependencies, or when switching from script-managed execution. It stops the script-owned API and frontend, checks ports 5080 and 5173, and starts or reuses Keycloak, Seq, and Collector.
3. Open `IncidentPrism.slnx`. Choose **IncidentPrism (API + Web)** from the startup projects dropdown. Press **F5**. The API starts with C# debugging at `http://127.0.0.1:5080`, and Vite opens [the HTTPS console](https://localhost:5173). Both projects start from the shared solution profile. The JavaScript project skips npm installation and the production build during solution builds.
4. Sign in with the configured Keycloak account. The **IncidentPrism.Api (Windows Local)** profile uses `OpsPilot_Dev`, detection, and fixture AI. It reads the existing OIDC client, Seq Read, and Collector relay credentials into the API process from the Windows profile encrypted with DPAPI. SQL Data Sources use the existing development configuration. The Vite launch target uses the existing trusted certificate and loopback proxy.

Set C# breakpoints in Visual Studio. Saving a React file triggers Vite fast refresh. Use the browser's developer tools for client-side debugging. To stop both projects, press **Shift+F5**. Keycloak, Seq, and Collector stay available for the next F5.

To switch back to PowerShell, stop debugging and run `./deploy/local/start-local.ps1`. To switch to Visual Studio, run the preparation command again. If a port is still in use, the preparation command reports its PID. Stop the owning session before retrying.

Use `./deploy/local/verify-local.ps1 -ExpectAdministrator` during either launch mode to check dependency health, API liveness and readiness, HTTPS, OIDC, and the administrator grant.

In Development, sign in as an administrator to use [Swagger through the HTTPS console](API_DOCUMENTATION.md).

## Compatibility after the rename

- Keep the existing SQL database `OpsPilot_Dev`, `ConnectionStrings:OpsPilot`, database runtime role, migration history, and SQL application locks.
- Keep the `opspilot-dev` realm, `opspilot-web` client, existing redirects and cookies, `OpsPilotAI-Development` user-secrets ID, and Windows DPAPI profile. Configured deployments still use the Data Protection application name `OpsPilot`. Renamed checkouts retain the corresponding former API content-root discriminator for the default key ring.
- Keep `opspilot.*` telemetry keys, telemetry service names, the Collector/Seq compatibility settings, and existing `OPSPILOT_*` automation inputs and pilot artifacts.
- Keep the private `loringjini25/OpsPilot-AI` repository and original release tag. If the repository is renamed to `IncidentPrism` later, coordinate the redirect, local remotes, workflow and integration references, and release links as a separate operation.

## Configure the development database

The project targets SQL Server 2022 at compatibility level 160. Hosted CI verifies the native 2022 engine. Use a disposable instance or database for development. Verify the instance and check that the database name is free before creating it.

Windows with an isolated default SQL Server instance, PowerShell and sqlcmd:

```powershell
sqlcmd -S localhost -d master -E -C -b -Q "SELECT @@SERVERNAME AS Instance, SERVERPROPERTY('ProductVersion') AS Version; SELECT name FROM sys.databases WHERE name=N'OpsPilot_Dev';"
sqlcmd -S localhost -d master -E -C -b -Q "CREATE DATABASE [OpsPilot_Dev];"
if ($LASTEXITCODE -ne 0) { throw 'Could not create the development database.' }
sqlcmd -S localhost -d master -E -C -b -Q "ALTER DATABASE [OpsPilot_Dev] SET COMPATIBILITY_LEVEL=160;"
if ($LASTEXITCODE -ne 0) { throw 'Could not configure the development database.' }
$env:ConnectionStrings__OpsPilot = 'Server=localhost;Database=OpsPilot_Dev;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=5'
dotnet tool restore
dotnet ef database update --project src/IncidentPrism.Infrastructure --startup-project src/IncidentPrism.Api
```

On Linux, provision the same isolated database with a migration login using your SQL administration client. Supply its connection string interactively and then run the same EF commands:

```bash
read -rsp 'Local SQL migration connection string: ' ConnectionStrings__OpsPilot
echo
export ConnectionStrings__OpsPilot
dotnet tool restore
dotnet ef database update --project src/IncidentPrism.Infrastructure --startup-project src/IncidentPrism.Api
unset ConnectionStrings__OpsPilot
```

Use a separate runtime identity with data permissions for deployments. Keep runtime credentials in the API process environment or the Development user-secret store. Trust overrides in the Windows example apply to the local development instance. Require server-certificate validation in deployment. SQL migrations are an explicit step. [Deployment and migration sequence](DEPLOYMENT.md#package-migrate-and-start)

## Configure the authenticated console

1. Start Keycloak with the supplied realm, create synthetic test identities, and retrieve the local confidential-client secret. Export the development certificate for the HTTPS Vite console. Keep the exported key in the ignored artifacts directory. [Registry setup](REGISTRY.md#local-identity-provider)
2. Start Seq, create separate Ingest and Read keys, and start the Collector with the Ingest key and a relay credential. The native path uses the same Collector config. [Telemetry setup](TELEMETRY.md#local-infrastructure)
3. Start the API with the runtime SQL connection and the following settings. Start Vite with the development certificate and key configured. Sign in once and bootstrap the first local Admin against the verified development database, or use the [demo fixture](DEMO.md) to provision its isolated database and grant automatically.

| Process | Configuration |
| --- | --- |
| API | ConnectionStrings__OpsPilot, Authentication__Oidc__Enabled, Authentication__Oidc__Authority, Authentication__Oidc__ClientId, Authentication__Oidc__ClientSecret |
| API telemetry | Telemetry__Seq__Url, Telemetry__Seq__ReadKey, Telemetry__Collector__Url, Telemetry__Collector__Token |
| Vite | OPSPILOT_VITE_TLS_CERT and OPSPILOT_VITE_TLS_KEY |
| Collector | OPSPILOT_COLLECTOR_RELAY_TOKEN, OPSPILOT_SEQ_INGEST_KEY, OPSPILOT_SEQ_OTLP_URL for native execution |
| Optional features | Detection__Enabled=true and Analysis__Enabled=true with Analysis__Provider=fixture for synthetic work |

## Verify the project

Use the repo root and an isolated SQL instance. The integration login must be able to create and drop its own databases and write a backup to SQL's configured backup directory. Set OPSPILOT_TEST_SQLSERVER to a connection to master. Without the setting, SQL-dependent cases report as skipped.

```powershell
$env:OPSPILOT_TEST_SQLSERVER = 'Server=localhost;Database=master;Integrated Security=true;Encrypt=true;TrustServerCertificate=true;Connect Timeout=5'
dotnet restore
dotnet build -c Release
dotnet test -c Release
Remove-Item Env:OPSPILOT_TEST_SQLSERVER
Set-Location src/IncidentPrism.Web
npm ci
npm run lint
npm run build
```

On Linux, read the disposable master connection interactively as above using OPSPILOT_TEST_SQLSERVER. The .NET and npm commands are the same. The [standard workflow](../.github/workflows/ci.yml) checks the fallback without SQL and the frontend and Collector. The [pilot workflow](../.github/workflows/pilot.yml) uses native SQL Server 2022, runs the Linux HTTPS smoke and security scans, and packages private artifacts. The full browser demo uses the separate [local fixture](DEMO.md).
