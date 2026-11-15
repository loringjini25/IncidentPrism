# SQL Server application log monitoring

This guide describes the existing `SL_New.dbo.Logs` integration and the monitoring behavior shared by SQL sources. Register additional compatible tables through the [Data Sources wizard](DATA_SOURCES.md). Each registration is bound to its table and application/environment scope.

```mermaid
flowchart LR
    S["SL_New.dbo.Logs"] -->|"Fixed, parameterized SELECT"| R["Read-only reader"]
    R -->|"Historical pages"| U["Scoped React SQL log explorer"]
    R -->|"Fenced live batch and overlap"| P["SQL log monitor"]
    P -->|"One IncidentPrism SQL transaction"| D["Checkpoint, normalized rows, and incident evidence"]
    D --> I["Existing incident lifecycle"]
    D -->|"Durable sanitized export queue"| C["Authenticated Collector relay"]
    C --> Q["Seq"]
    I --> A["Fixture analysis and read-only diagnostics"]
```

## Inspected schema

- `LogId` is an `int IDENTITY`, non-null and unique under the clustered `PK_Logs`. The inspected IDs were 1–63, with no inversions in source timestamp order. Identity values can be assigned before commit.
- `LoggedOnDate` is nullable SQL `datetime` with no offset. The inspected 63 rows had timestamps. The timestamp timezone and application append-only behavior are unconfirmed. Table metadata showed no triggers, CDC, or temporal history. The integrated Windows identity can update the table.
- `Level`, `Event`, `EventData`, `CallSite`, `Type`, `Message`, `StackTrace`, and `InnerException` are nullable `varchar(max)`. The other nullable text columns are `EventID` (`varchar(50)`), `Username` and `Host` (both `varchar(200)`).
- Read-only inspection returned 52 Info rows from 2026-06-12 16:24:30.170 through 2026-09-28 20:03:54.263, and 11 Error rows from 2026-07-01 11:03:26.363 through 2026-07-08 10:19:34.163. These are source-clock timestamps. The dashboard queries counts at runtime.

## Local setup and access

Configure `ConnectionStrings:SlNewLogs` in the API's Development user secrets. A fixed local development example using Windows authentication is below. Use the normal Windows startup scripts to restart after applying the IncidentPrism migration. A deployment can supply `ConnectionStrings__SlNewLogsFile` through the existing mounted-secret mechanism.

```powershell
dotnet user-secrets set 'ConnectionStrings:SlNewLogs' 'Server=localhost;Database=SL_New;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Application Intent=ReadOnly;Connect Timeout=5' --project src/IncidentPrism.Api
./deploy/local/stop-local.ps1
./deploy/local/setup-local.ps1
./deploy/local/start-local.ps1
./deploy/local/verify-local.ps1 -ExpectAdministrator
```

The source adapter permits `SL_New` on approved local server aliases. It forces read intent and uses parameterized SELECT statements, a five-second connection/command timeout, and cancellation. Database-enforced least privilege requires an independently approved SQL identity with SELECT on the source and verified absence of write or schema permissions. Integrated authentication with a write-capable Windows identity relies on the application's read-only implementation. `ApplicationIntent=ReadOnly` expresses connection intent. It does not grant or enforce SQL permissions. Certificate trust overrides are for local development. Provisioning or permission changes to the source require separate approval.

Register or reuse an application and environment, then register an enabled monitored service in Telemetry. Use **Data Sources** to register the table. Switch the **Telemetry source** selector to **SQL Server application logs** to browse historical records and configure monitoring. Viewers and Responders use the existing grants. Administration requires an Admin, antiforgery validation, and an IncidentPrism audit record for configuration changes and explicit backfill imports.

Restart the Collector alongside the API when deploying the updated Collector configuration. This allows the safe SQL source identifier, LogId, and event alias to reach Seq while retaining the existing text minimization.

## Historical browsing and disclosure

Historical reads query the source directly, independently of Seq retention and monitor enablement. Filters use the source clock, with an inclusive lower bound and exclusive upper bound. Pages support descending timestamp plus LogId or descending LogId, and a stable detail link. LogId breaks timestamp ties. Missing timestamps remain missing.

Supported event filters and search apply to safe classifications and numeric identifiers. The built-in classes are **Application Log Information**, **Application Log Error**, and **Unclassified Log**. A protected configuration map `SqlLogs:ApprovedEvents` can match exact, pre-reviewed source event values to safe aliases. The queries only project approved aliases, never original Event text. Raw usernames, hostnames, message bodies, call sites, exception data, and arbitrary source text are omitted from SQL results consumed by the app, persisted records, Seq, and AI. Raw log detail is outside the connector's disclosure policy.

The dashboard separates historical totals and the most recent 90 days with source activity from the live checkpoint, poll status, pending exports, and detected incidents. An absence of new rows is not a health verdict.

## Checkpoints, historical imports, and detection

When enabled, the first successful poll records the greatest visible identifier in IncidentPrism as the initial checkpoint. Existing records remain browsable and generate no incidents or exports. Confirm the source's IANA or Windows time zone with its owner before enabling timed processing. Until then, the live checkpoint stays at its initial value. Rows with null, ambiguous, or invalid timestamps remain usable in the SQL viewer and produce no timed incident or export. UTC conversion preserves the original observation time.

Admin backfill previews at most 500 identifiers per request. An explicit import stores sanitized copies at or below the initial checkpoint, reports duplicates and skipped records, and generates no incidents or exports. Read-only browsing never requires backfill.

The worker advances only to the last row in each forward batch. It also re-reads a configurable range of previously processed IDs beyond the initial baseline. Missing rows that commit within the replay range can be handled on the next poll. An out-of-order commit beyond that ID overlap, edits to an already observed row, and delete/reseed scenarios are not captured by this insert monitor. A backwards maximum ID is reported as degraded. An outage leaves the last durable checkpoint intact. A fenced lease coordinates replicas. If a detection window exceeds the candidate budget, it fails without advancing so the operator can review the source and configuration.

The separate **Application Log Error** rule defaults to three confirmed Error records in five minutes at High severity. Scope, registered service, source identity and LogId anchor detection and deduplication. Checkpoint updates, normalized rows, newly detected incidents, and occurrence/evidence writes commit together to IncidentPrism SQL. HTTP 500, SQL timeout and database connection rules retain their existing semantics. SQL records have no invented trace identifiers.

Fresh normalized rows with a usable timestamp join a durable delivery queue. The internal producer derives scope from the stored service registration and uses the existing authenticated Collector relay. The public OTLP gateway strips SQL-specific attributes supplied by callers. Collector acceptance marks the local send as accepted, not as independently proven Seq persistence. A crash after remote acceptance can produce duplicate Seq records identified by the same source and LogId. Incidents are independent of relay delivery and deduplicate transactionally. The current export eligibility window is 14 days.

## Evidence and AI

The incident uses an explicit SQL evidence provider with `sql-log-<source>-<LogId>` references. Clicking an authorized incident or fixture citation opens the scoped SQL record in React. If the source row disappears, the persisted reference still records its identifier, observation time, and safe classification.

Fixture analysis uses persisted confirmed Error observations. The read-only investigator reuses its bounded failure statistics tool for source-scoped samples, severity counts, and recent error IDs, and checks access before and after the read. Related incident and runbook tools remain available. SQL evidence and statistics are restricted to the fixture provider. Model limits and the existing hosted egress rules remain in effect.

## Persistence and verification

`20261115002323_SqlApplicationLogMonitoring` adds `SqlLogSources` and `ProcessedSqlLogs` in IncidentPrism and extends the existing incident rule constraint. Audit and incident tables are reused. Separate disposable source and IncidentPrism databases cover schema upgrade, pagination, approved classification, baseline and backfill, late commit replay, persistent evidence, relay payload minimization, fixture investigation, outage, restart, and scope revocation. Hosted SQL tests use those fixtures without contacting SL_New.

If reads fail, inspect the protected configuration, source identity grants, and the connector's sanitized status. If the checkpoint has not moved, check the timezone, the registered service state, and the initial checkpoint before altering settings.
