# Telemetry collection and exploration

The Telemetry Explorer also supports scoped historical SQL Server application logs. Its read-only source, separate detection rule and delivery boundaries are described in [SQL log monitoring](SQL_LOG_MONITORING.md).

## Local infrastructure

Use the existing SQL Server and [OIDC setup](REGISTRY.md). Apply the EF migrations from the [README](../README.md). The telemetry stack uses Collector Contrib 0.165.0 and Seq 2026.1.17182. Both ports are bound to host loopback and Seq data survives container replacement in the named volume. The Collector exposes an internal health extension at port 13133. Seq provides a process health endpoint at `http://127.0.0.1:5341/health`. [Collector distribution manifest](https://github.com/open-telemetry/opentelemetry-collector-releases/blob/v0.165.0/distributions/otelcol-contrib/manifest.yaml) · [Seq HTTP API](https://datalust.co/docs/using-the-http-api)

In PowerShell, set `SEQ_ACCEPT_EULA` to `Y` after reviewing the Seq license. Enter the first-run Seq administrator password and generate a dedicated Collector relay credential.

```powershell
$env:SEQ_ADMIN_PASSWORD = Read-Host 'Seq administrator password' -MaskInput
$env:OPSPILOT_COLLECTOR_RELAY_TOKEN = [Convert]::ToHexStringLower([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))
$env:OPSPILOT_SEQ_INGEST_KEY = 'bootstrap-placeholder'
docker compose -f deploy/compose.telemetry.yaml up -d seq
```

Open Seq at `http://127.0.0.1:5341`, complete the initial password change, and create separate Ingest-only and Read-only API keys. Set a retention policy for the IncidentPrism stream in Seq, with 14 days as the development starting point. Supply the Ingest key in the terminal and start the Collector. [Seq key permissions](https://datalust.co/docs/api-keys) · [Seq retention](https://datalust.co/docs/retention-policies)

```powershell
$env:OPSPILOT_SEQ_INGEST_KEY = Read-Host 'Seq Ingest key' -MaskInput
docker compose -f deploy/compose.telemetry.yaml up -d collector
docker compose -f deploy/compose.telemetry.yaml ps
docker compose -f deploy/compose.telemetry.yaml logs collector
```

Set these variables in the API launch shell along with the SQL Server and OIDC settings. Use the same relay credential as the Collector. For non-loopback endpoints use HTTPS. Keep service credentials in a secret store or process environment.

```powershell
$env:Telemetry__Seq__Url = 'http://127.0.0.1:5341'
$env:Telemetry__Seq__ReadKey = Read-Host 'Seq Read key' -MaskInput
$env:Telemetry__Collector__Url = 'http://127.0.0.1:4318'
$env:Telemetry__Collector__Token = $env:OPSPILOT_COLLECTOR_RELAY_TOKEN
dotnet run --project src/IncidentPrism.Api --launch-profile IncidentPrism.Api
```

Use `docker compose -f deploy/compose.telemetry.yaml down` to stop the stack. Keep the volume for subsequent sessions. For direct Windows execution of the same Collector binary, set `OPSPILOT_OTLP_LISTEN=127.0.0.1:4318` and `OPSPILOT_SEQ_OTLP_URL=http://127.0.0.1:5341/ingest/otlp`, then run `otelcol-contrib --config=deploy/otel/collector.yaml`.

## Producers and sample scenarios

In the authenticated console, create an application, environment and association. Select that scope in **Telemetry**, then register `sample/upstream` and `sample/downstream`. Each registration displays a random producer token once. Save each in the corresponding process secret configuration. Disabling a service or archiving its application blocks subsequent exports. SQL stores only the token hash.

Start two instances of the same instrumented sample project in separate terminals. Use the corresponding token, role and port for each.

```powershell
$token = Read-Host 'Producer token' -MaskInput
$env:OTEL_EXPORTER_OTLP_ENDPOINT = 'http://127.0.0.1:5080/otlp'
$env:OTEL_EXPORTER_OTLP_PROTOCOL = 'http/protobuf'
$env:OTEL_EXPORTER_OTLP_HEADERS = "Authorization=Bearer%20$token"
$env:OTEL_TRACES_SAMPLER = 'always_on'
$env:SampleService = 'downstream'
dotnet run --project samples/IncidentPrism.SampleServices --no-launch-profile -- --urls http://127.0.0.1:5192
```

For the second instance set `SampleService=upstream` and use port 5191. Send requests to `http://127.0.0.1:5191/work/success`, `/work/failure`, `/work/timeout`, `/work/database`, and `/work/connection`. The last two simulate a SQL command timeout and a database connection failure. The downstream service emits one canonical structured failure log per failed operation. The gateway and Collector allow the validated `opspilot.failure` and `opspilot.operation` fields. Incident evidence links open the explorer with the scope, event or trace ID, and original observation time. For concurrency, issue eight success requests concurrently, then compare their trace IDs in the explorer. Opt-in API instrumentation uses `Telemetry__InstrumentApi=true` with its own registered producer and the same exporter settings. Process liveness stays independent of SQL Server and telemetry storage. [Incident detection rules](INCIDENT_MANAGEMENT.md)

## Query API and React

All browser queries use the existing cookie session and SQL-backed scope access. The server authorizes the application-environment link before querying Seq and includes the trusted scope in the provider filter. A trace spanning multiple authorized services is visible within the selected scope. Spans outside that scope are omitted, and the tree labels a parent unavailable in the current page.

| Route under /api/scopes/{scopeId} | Method | Purpose |
| --- | --- | --- |
| /services | GET, POST | List scope services. Admin POST takes namespace and name, and returns a one-time producer token. |
| /services/{serviceId} | PUT | Admin sets enabled. |
| /logs, /traces, /exceptions | GET | Search logs, span events, or exception logs with typed query parameters. |
| /logs/{eventId} | GET | Fetch a log by scoped Seq event ID within the recent detail window. |
| /traces/{traceId} | GET | Fetch up to 100 spans per page for the specified trace in this scope. |

Search parameters include `from`, `to`, `serviceId`, `traceId`, `severity`, `exceptionType`, `text`, `limit` and `cursor`. Default search is the last hour, with a maximum 24-hour range and 100 events per page. Keep the original filters and time window when following `nextCursor`. Trace search returns span events rather than a global trace inventory. API reads use a five-second provider deadline and a capped Seq scan. The explorer displays the current page's severity distribution and ingestion registration status. Neither is a health probe. Unavailable storage returns 503. Unavailable event details return 404, which can reflect retention, the query window, or missing data.

Message search operates on the sanitized text and is intentionally limited. An event ID by itself cannot distinguish a never-existing event from an expired one. To inspect retained data outside the default window, supply an explicit UTC range of up to 24 hours. Queries never join telemetry across application-environment scopes.

To revoke a compromised producer token, disable the service. Re-enabling the registration restores the same token. Create a new registration with a distinct name to issue a replacement credential. This version has no in-place token rotation endpoint.

## Ingestion and data handling

The API accepts OTLP HTTP/protobuf logs and traces on `/otlp/v1/logs` and `/otlp/v1/traces`. It resolves the bearer credential against the enabled service and its active application, rebuilds the resource metadata from SQL, and forwards with a separate Collector credential. Caller-supplied identity fields are discarded. The endpoint rejects compression, limits batches to 256 KiB and 256 records, and enforces 32 concurrent requests, 240 requests per ten seconds per instance, and 30 requests per ten seconds per service per instance.

The gateway rebuilds protobuf records from a small allowlist. It drops all original free-text log bodies, arbitrary attributes, exception messages, stack traces, URLs and instrumentation scope metadata. It retains bounded protocol fields and known exception types, using generic descriptions where necessary. The Collector reapplies an attribute allowlist. This policy uses removal of untrusted text because pattern matching alone cannot identify every secret. Deploy the Collector and Seq privately and keep relay, Ingest, Read, and administrator credentials separate.

Seq's documented API client supplies scoped filters and continuation metadata. Collector acceptance means the payload entered the processing pipeline. The bounded in-memory queue and retry window can absorb a short outage, and data can be lost if the queue fills, the retry deadline elapses, or the process stops. SDK sampling may also affect completeness. [Seq event client](https://github.com/datalust/seq-api) · [Collector resilience](https://opentelemetry.io/docs/collector/resiliency/)

## Verification and troubleshooting

- Run `dotnet test -c Release` with `OPSPILOT_TEST_SQLSERVER` configured as documented in the README to test the registry migration and SQL scope enforcement. Run `npm ci`, `npm run lint`, and `npm run build` from the web project.
- Run `docker compose -f deploy/compose.telemetry.yaml config --quiet` and `docker compose -f deploy/compose.telemetry.yaml run --rm --no-deps collector validate --config=/etc/otelcol-contrib/config.yaml`.
- A producer 401 indicates that the token cannot resolve to an enabled service in an active application. Check that the SDK uses HTTP/protobuf, the correct registered token, and the base URL ending in `/otlp`. A 429 indicates a rate or concurrency limit. A query 503 warrants checking Seq health and the Read key. Check Collector logs for export failures and the Ingest key.
- In Seq, filter by `@Resource.opspilot.scope` and `@TraceId`. Compare service names, span IDs, parent IDs, and exception events with the React trace. For an outage drill, stop only the disposable Seq instance, generate a request, restart Seq within the Collector retry window, and inspect the resulting logs and trace.
