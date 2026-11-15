# Incident management

## Run the detector

Apply the latest SQL migration using the migration principal and configure the API's runtime SQL connection. Start Seq, the Collector, the identity provider and both sample services. Set `Detection__Enabled=true` before starting the API. The worker is disabled by default. Start the web application, sign in, select **Incidents**, and choose an application and environment. See the [database setup](../README.md#set-up-the-local-database), [registry setup](REGISTRY.md) and [telemetry setup](TELEMETRY.md).

| Rule configuration section | Canonical category | Sample route | Default threshold |
| --- | --- | --- | --- |
| `Detection:Http500` | `http-500` plus HTTP status 500 | `/work/failure` | 5 distinct failures |
| `Detection:SqlTimeout` | `sql-timeout` | `/work/database` | 3 distinct failures |
| `Detection:DatabaseConnection` | `database-connection` | `/work/connection` | 3 distinct failures |

Each rule has `Enabled`, `Threshold`, `WindowSeconds`, `Severity` and `Version`. The default is an enabled five-minute window, High severity and version 1. Use ASP.NET Core configuration keys such as `Detection__Http500__Threshold=5`. Admins can persist enable overrides through the rule panel. Set the same versions and definitions on all replicas. The validated global defaults are a 30-second poll, 10-second lateness delay, 120-second replay, 60-second forward slice, and 20 Seq pages per slice. The corresponding setting names are `PollSeconds`, `LatenessSeconds`, `ReplaySeconds`, `SliceSeconds` and `MaxPages`.

The gateway derives scope and service from the producer registration and accepts canonical failure categories and bounded operation aliases (`work`, `primary-db`, `report-db`). Other aliases fall into `unspecified`. Instrumentation should classify SQL command timeout and connection failures from structured driver errors and the failing operation. The sample uses deterministic categories. Legacy records without the fields remain searchable in Telemetry.

## Processing and recovery

The API's BackgroundService selects active scopes with enabled service registrations and leases each rule and scope in SQL Server. A batch reads every eligible page in a bounded Seq interval, evaluates the sliding window, and verifies the SQL lease owner, fence, version, expiry and watermark before committing. Incident mutations, automatic timeline entries, evidence, creation audit and progress commit together. Shutdown cancels the batch. A lease can be reclaimed after its 60-second expiry. A failed or incomplete slice retains its watermark. The next poll retries it. A replica with an older rule version cannot replace newer progress.

The fingerprint uses trusted scope, registered service, failure category and operation. Each occurrence uses the fingerprint and trace/span pair when available, otherwise the Seq record ID. Only canonical logs participate in the rule. Traces remain available as evidence. SQL enforces uniqueness for active automatic incidents and persisted occurrences. Further matching failures append evidence to the active episode. Once resolved, a fresh threshold of observations after the last resolution can open a new episode. Reopening the old incident returns a conflict if a newer episode is already active.

Reads include the rule window plus replay overlap before the watermark. Telemetry arriving outside that bounded horizon remains available for manual investigation while Seq retains it. Historical backfill has no operator endpoint. A slice that repeatedly exhausts the page cap needs operator review. Inspect rule density and slice settings, then increase the page budget or shorten the forward slice within the supported bounds. Dense overlap can still exceed the cap.

SQL stores `Incidents`, `IncidentEvents`, `IncidentStatusHistory`, `IncidentEvidenceReferences`, `DetectionProgress` and `DetectionRuleOverrides`. Evidence contains the provider, signal, opaque source ID, source scope, original observation time and optional trace/span IDs and minimized excerpt. The timeline timestamps detection activity when recorded.

## Console and API

The incident detail page includes **AI Investigation** for bounded diagnostic reads, optional questions and an auditable report. [AI Investigation guide](AI_AGENT.md)

Incident details suggest approved runbooks and reviewed historical incidents in the same scope. Fixture analysis can cite exact knowledge sections. [Knowledge base](KNOWLEDGE_BASE.md)

The incident detail page also supports optional AI analysis with cited observations, hypotheses and report history. Analysis uses the incident's current scope grants and a separate persistent worker. [AI integration](AI_INTEGRATION.md)

OIDC sessions use existing SQL grants. Viewers read granted scopes. Responders manage incidents in granted scopes. Admins manage incidents and rule state. Assignments require an enabled user with an explicit Responder grant in the incident scope. Every mutation requires the existing antiforgery token, and lifecycle changes require the current version from the detail response. Application and environment selectors scope the list, dashboard and evidence links. The console supports filters, manual reporting, notes, comments and assignment, including unassignment.

All incident paths below are relative to `/api/scopes/{scopeId}/incidents`.

| Method and path | Behavior |
| --- | --- |
| `GET /` | Filter by `status`, `severity`, `origin`, `assignedUserId`, `from`, `to` and title `search`. Page via `page` and `limit`. Sort by `updated`, `opened` or `severity`. |
| `GET /dashboard` | SQL counts and service aggregates, recent automatic incidents, scope checkpoints, worker status and a bounded Seq exception sample. |
| `GET /capabilities`, `GET /responders` | Management capability and eligible assignees. The second route requires management access. |
| `POST /` | Create an incident with `title`, `severity`, optional `description`, `serviceId`, `note`, and up to five same-scope `evidence` items with `sourceId` and `observedUtc`. |
| `GET /{id}` | Details and base64 rowversion in `version`. |
| `GET /{id}/timeline`, `GET /{id}/evidence` | Page via the returned `next` value as `after`. |
| `POST /{id}/transition` | Send `version`, `status`, and a `note` for resolution. |
| `POST /{id}/assign` | Send `version` and `assignedUserId` (null to unassign). |
| `POST /{id}/comment`, `POST /{id}/note` | Send `version` and `note`. |
| `GET /api/detection/rules`, `PUT /api/detection/rules/{rule}` | Admin-only absolute paths. PUT accepts `enabled`. |

Status codes are Open (0), Acknowledged (1), Investigating (2), and Resolved (3). An active incident can resolve directly with an explanation. A resolved incident can reopen. Severity codes are Low (0), Medium (1), High (2) and Critical (3). Rules use codes 1–3 in the order above. Requests can return 400 for invalid input or missing antiforgery, 401 for an unauthenticated session, 403 for a forbidden action in a visible scope, 404 for a missing or inaccessible resource, and 409 for stale changes or unavailable transitions. SQL commits mutations, status history and audit together.

## Verify and troubleshoot

Run `dotnet test -c Release` and the web project's `npm ci`, `npm run lint` and `npm run build`. For the SQL tests, set `OPSPILOT_TEST_SQLSERVER` to an isolated server's master connection with permission to create and drop disposable databases. Standard CI runs fallback tests, frontend checks and Collector validation. Pilot CI runs the SQL-backed suite on native SQL Server 2022 and exercises Linux HTTPS. The [authenticated browser demo](DEMO.md) runs on separate local infrastructure.

The Playwright smoke at `src/IncidentPrism.Web/e2e/incidents.mjs` starts the API, Vite and samples against native local infrastructure. Run Release builds first. Start the development realm, Seq and Collector on the documented loopback ports. Use a disposable development SQL Server with `sqlcmd` and integrated authentication, and leave ports 5080, 5173, 5191 and 5192 free. The script creates and drops its own `OpsPilot_Test_*` database. Install Playwright for the smoke with `npm install --prefix src/IncidentPrism.Web --no-save --package-lock=false playwright@1.65.0`. The browser defaults to installed Microsoft Edge. `OPSPILOT_E2E_BROWSER` selects another installed Chromium channel.

Set `OPSPILOT_E2E_ADMIN`, `OPSPILOT_E2E_VIEWER` and the matching `_PASSWORD` and `_SUBJECT` variables for two local Keycloak users. Set `Authentication__Oidc__ClientSecret`, `Telemetry__Collector__Token`, `Telemetry__Seq__ReadKey` and the Vite TLS paths from the existing setup. `OPSPILOT_E2E_SQL_SERVER` defaults to `lpc:localhost`. Run `node src/IncidentPrism.Web/e2e/incidents.mjs` from the repository root.

The smoke checks one episode per rule, log and trace links, timeline, assignment, note and resolution, filtering, manual creation, scope access and revocation, restart checkpoint consistency, and an HTTP recurrence. The local run used a two-second poll and one-second lateness delay. All three incidents were visible 3.15 seconds after the final threshold-crossing request returned. The successful poll took 180 ms and processed 11 records, deduplicated zero, and created three episodes. The SQL integration test also replayed two records and deduplicated both. Across ten requests each, dashboard p95 was 25 ms and incident detail p95 was 34 ms. The restarted worker reported running after 1.42 seconds. Seq and SQL latency were measured together within polling, without separate dependency timings.

`/health/live` reports process liveness. The dashboard shows the current replica's detector state and durable scope checkpoints. Check the worker's last successful poll, scope watermark, rule state, producer binding, and Seq read credentials if results are missing. The dashboard's healthy signal means recent telemetry with no matching Error or Fatal logs in the sampled hour. Missing data, an incomplete query, or unavailable Seq has a distinct state. Seq retention can remove the original telemetry while SQL still holds the evidence reference and timeline. Exception trends are a bounded sample of up to 100 records and indicate when a continuation exists.

Pilot-load performance, retention enforcement, and automated backfill are outside the local smoke scope.
