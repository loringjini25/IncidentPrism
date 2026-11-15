# Synthetic incident investigation demo

This Playwright walkthrough exercises the running application with native Windows SQL Server, Keycloak, Seq, OpenTelemetry Collector, the real React console, and two sample service processes. It starts a Release API and Vite and creates a fresh compatibility-160 OpsPilot_Test database per run. The fixture sets Analysis__Provider to fixture and explicitly disables billable requests.

## Prepare the local dependencies

1. Install [the pinned SDK and Node versions](DEVELOPER_SETUP.md#tools-and-environments), PowerShell 7, Microsoft Edge, and sqlcmd. Use an isolated SQL Server with Windows authentication and permission to create and drop test databases. The fixture defaults to lpc:localhost. A local named SQL instance can be supplied via OPSPILOT_E2E_SQL_SERVER.
2. Start the [Keycloak development realm](REGISTRY.md#local-identity-provider) on 127.0.0.1:8080. Create two local synthetic identities and obtain the two subjects and the confidential client secret. Use synthetic display names because the console includes them in its session header and audit timeline.
3. Start [Seq and Collector](TELEMETRY.md#local-infrastructure) at 127.0.0.1:5341 and 127.0.0.1:4318. Use distinct Ingest and Read keys and a shared API-to-Collector relay credential. For the Operations view enable the native Collector health and metrics listeners on loopback ports 13133 and 8888. Docker is optional for the Windows path. Keep ports 5080, 5173, 5191 and 5192 free for the harness.
4. Export the localhost certificate and key as in [the registry guide](REGISTRY.md#local-identity-provider). Supply all fixture settings in the same PowerShell session. Use a fresh, disposable local telemetry store or grants scoped to the synthetic system.

```powershell
dotnet tool restore
dotnet build -c Release
npm --prefix src/IncidentPrism.Web ci
npm --prefix src/IncidentPrism.Web install --no-save --package-lock=false playwright@1.65.0

$env:OPSPILOT_E2E_ADMIN = Read-Host 'Synthetic administrator username'
$env:OPSPILOT_E2E_ADMIN_PASSWORD = Read-Host 'Synthetic administrator password' -MaskInput
$env:OPSPILOT_E2E_ADMIN_SUBJECT = Read-Host 'Synthetic administrator subject'
$env:OPSPILOT_E2E_VIEWER = Read-Host 'Synthetic responder username'
$env:OPSPILOT_E2E_VIEWER_PASSWORD = Read-Host 'Synthetic responder password' -MaskInput
$env:OPSPILOT_E2E_VIEWER_SUBJECT = Read-Host 'Synthetic responder subject'
$env:Authentication__Oidc__ClientSecret = Read-Host 'Local confidential-client secret' -MaskInput
$env:Telemetry__Collector__Token = Read-Host 'Local Collector relay token' -MaskInput
$env:Telemetry__Seq__ReadKey = Read-Host 'Local Seq Read key' -MaskInput
$env:OPSPILOT_VITE_TLS_CERT = (Resolve-Path artifacts/https/localhost.pem).Path
$env:OPSPILOT_VITE_TLS_KEY = (Resolve-Path artifacts/https/localhost.key).Path

# Optional screenshot output. Review the resulting files before copying them to docs/images.
$env:OPSPILOT_E2E_SCREENSHOTS = Join-Path (Get-Location).Path 'artifacts/demo-screenshots'
node src/IncidentPrism.Web/e2e/incidents.mjs
```

OPSPILOT_E2E_BROWSER can select another installed Chromium channel. The fixture bypasses trust validation for the local browser certificate only. The Linux Compose pilot has a separate [deployment runbook](DEPLOYMENT.md), and its hosted smoke exercises HTTPS startup independently of this authenticated Windows demo.

## Walkthrough

| Step | What the fixture performs | What to show a reviewer |
| --- | --- | --- |
| Register | Sign in and grant a synthetic operator access to Sample system / Development. Register upstream and downstream services through the API and pass the per-service tokens only to child processes. | Registry entry and monitored services. |
| Generate and ingest | Call the simulated HTTP 500, SQL timeout and connection-failure routes. Both services emit OTLP logs and spans. | Open an evidence log and follow the resulting trace to both services. |
| Detect | Wait for one incident per versioned rule and verify the scoped dashboard. | Repeat HTTP failures, checkpoint health and links to incident details. |
| Investigate | Open the incident and review linked error logs, exception metadata, trace spans and timeline. | Evidence ties the incident to the original synthetic request. |
| Analyze | Trigger the fixture report and follow cited logs and traces. | Observed facts, hypotheses, and evidence references. |
| Retrieve | Publish successive versions of a synthetic SQL timeout runbook, verify the cited section and search scope, and use a synthetic resolved incident for historical context. | Published version and exact-section link. |
| Run the agent | Upgrade the test user's grant to Responder and request an investigation. Verify failure statistics, trace lookup, related incidents and approved runbook diagnostics. | Diagnostic history and cited report with tool provenance. |
| Resolve | Acknowledge, begin investigation, assign, add a note and resolve with an explanation. | Audited timeline, final status and scope revocation. |

The fixture also exercises denial, grant revocation, API restart and subsequent detection. Success prints JSON with status pass and measured evidence and timings. Processes and the run's SQL database are cleaned up on exit. The backing Seq store keeps synthetic telemetry until its retention sweep.

## Published screenshots and demo evidence

[README screenshot index](../README.md#screenshots) links the actual Playwright captures. Desktop viewports were 1440 by 960 and the mobile viewport was 390 by 844. Tall report or timeline images show the captured element. The verified browser run found three automatic incidents, five linked HTTP failure records and four successful read-only diagnostics. Fixture analysis produced five citations, the runbook-enriched report six, and the agent report eight. The 2.55-second threshold-to-incident observation in this run used the fixture's two-second poll. Timings from the separate M9 workload drills are documented in [Operations](OPERATIONS.md#synthetic-pilot-load).
