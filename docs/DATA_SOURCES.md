# SQL Server Data Sources

An IncidentPrism Admin can discover, map, preview, save and enable compatible SQL Server log tables from **Data Sources**. A scope can have multiple sources, including sources linked to the same monitored service.

## Approve a SQL connection profile

The deployment operator approves each SQL endpoint and its databases outside the console. Give the API a SQL identity with CONNECT to the approved catalog and SELECT on the intended source tables. Keep that identity free of write and schema permissions. IncidentPrism issues bounded SELECT queries using read intent and never provisions SQL grants. An existing Windows integrated identity may have additional permissions.

Provide a protected JSON file and set `SqlLogs__ProfilesFile` to its absolute path at deployment. IncidentPrism reloads the file when it changes. The API process needs read access to the profile file and the separately mounted connection string file. Use a restricted filesystem location outside the repo, web root and log paths. This example contains only a reference to the secret.

```json
{
  "SqlLogs": {
    "Profiles": {
      "billing": {
        "Name": "Billing logs",
        "Endpoint": "tcp:billing-logs.internal,1433",
        "Databases": ["BillingAudit"],
        "SecretFile": "/run/secrets/billing-logs-connection"
      }
    }
  }
}
```

Use the approved endpoint verbatim in the secret's `Server` field. An alternative is `ConnectionStringName` in the profile with the corresponding `ConnectionStrings__<name>` supplied by the deployment secret provider. The profile ID is the default connection string name. Discovery tests only explicitly allowed databases. Keep profile IDs and endpoints stable for registered sources. Changes to a secret are read on subsequent connections. An endpoint change or removal of an approval degrades the affected source until access is restored.

The established local `ConnectionStrings:SlNewLogs` setting exposes **Local SL_New** in the wizard. The existing `SL_New.dbo.Logs` registration retains its source ID, baseline, checkpoint, time zone and evidence references on upgrade. Selecting its existing target and scope returns that registration when the service matches.

## Register a source in the console

1. Sign in as an Admin and open **Data Sources**. Select SQL Server application logs and an approved connection profile.
2. Pick an approved database and select **Test connection**. Choose a readable table from the results, using **Find tables** to narrow the list. Open **Column metadata** to check the types and key.
3. Map the record identifier, timestamp and severity. The ID must be a non-null `int IDENTITY` with a positive seed and increment and a unique single-column key. The timestamp must be SQL `datetime`, `datetime2` or `smalldatetime`. The source should be append-only. Optional event, classification and message mappings use text columns.
4. Enter source values for Information, Error and optionally Unknown. The match ignores case and surrounding spaces. Unmapped values are Unknown. Optionally enter previously approved aliases as `source value=display label`, one per line. Use static event codes and labels with no personal data. Only matched labels are returned. A mapped message column's content stays excluded from source queries, IncidentPrism, Seq and AI.
5. Select **Preview sanitized records** to check the latest sample and greatest record ID. Choose the application, environment and enabled service. Register a service in Telemetry first if the environment has none.
6. Confirm the source time zone with its owner. Set the poll interval and error threshold/window. Use the automatic checkpoint or enter a higher initial ID to skip further records. Save the source, then select **Enable monitoring** in the registered list. No API restart or per-table migration is required.

The first successful poll takes the greater of the source's greatest visible ID and the configured initial ID. Historical records remain searchable in **Telemetry → SQL Server application logs**. They generate no incidents or exports. Historical timestamps retain SQL precision. The source time zone is used to derive UTC for live processing. Null, invalid and ambiguous timestamps remain browsable and produce no timed events.

Each source owns its polling schedule, checkpoint, lease, failure status, incident fingerprint and evidence IDs. A degraded source leaves its checkpoint intact and does not prevent other sources from polling. Use **Refresh sources** to see recent progress and **Disable monitoring** to pause. Enable it again to continue from the durable checkpoint. Source selection and evidence links follow existing application/environment grants. Fixture analysis and investigation use sanitized scoped evidence. See [SQL log monitoring](SQL_LOG_MONITORING.md) for overlap, backfill, forwarding and evidence behavior.

## Verify locally

Run the backend suite with `OPSPILOT_TEST_SQLSERVER` pointed at a disposable-test-capable instance. The SQL workflow tests exercise discovery, antiforgery, column validation, exact timestamp precision, two sources in one scope, separate incident fingerprints, one source failing while the other advances, and restart recovery.

On the local Windows stack, start the dependencies and run the normal Playwright incident test with `OPSPILOT_E2E_SQL_DATA_SOURCES=yes`. This option requires read access to `localhost / SL_New / dbo.Logs`. It creates a separate disposable IncidentPrism database and a disposable synthetic SQL source, registers both tables through the wizard on the same running API, and inserts test rows only in the synthetic table. It verifies the historical query, monitoring baseline, isolated evidence navigation, fixture AI and recovery after restart. See [developer setup](DEVELOPER_SETUP.md) for local infrastructure.
