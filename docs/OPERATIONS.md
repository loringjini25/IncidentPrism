# Operations runbook

## Daily checks and alerts

Check public `/health/live` and `/health/ready`, the administrator **Operations** panel, and the latest backup verification. Liveness is independent of dependencies. Readiness returns only Ready or Unavailable and is based on recent SQL schema/workload, authenticated Seq read, and Collector health probes. Optional AI and detection do not prevent readiness. Operations shows per-replica alert transitions, stale checkpoints, pending/failed AI runs, OTLP request counters, Collector export and queue metrics where available, and the most recent retention execution state.

The monitor requires two consecutive failed probes before raising dependency or worker alerts. Counter deltas are raised immediately. Healthy samples emit a recovery transition. Identical active alerts are deduplicated. The local destination is structured application logs and a bounded dashboard history. A replica restart resets its local history. For notification integration, route transitions from the structured log sink using alert ID, severity and state. Keep the sink independent of OpsPilot's own ingestion.

- API healthy, SQL or Seq unavailable, Collector export failures, or growing stale checkpoints indicate OpsPilot infrastructure work. Check database connectivity, certificate expiry, Seq key permissions, Collector logs and queue capacity. Leave detection checkpoints intact. Incomplete slices do not advance the watermark.
- When pipeline checks pass and incident evidence shows canonical failures, inspect the scoped trace or logs and account for observation gaps.
- If analysis is disabled, it is displayed as disabled. For degraded queues, inspect pending age, expired leases, and failure categories. Unknown provider outcomes retain the reservation for that budget day.
- Resume interrupted reindexing by rerunning bounded batches. Activate only once the index reports ready. Check [Knowledge base](KNOWLEDGE_BASE.md).
- Check free space on SQL backup/data and Seq storage independently at the host. The app exposes Collector queue pressure and does not have host volume visibility.

## Retention

Set a 14-day unfiltered All events retention policy under Seq **Data → Storage**. Apply it first on synthetic data and inspect the policy and oldest retained timestamp after the next retention sweep. The SQL retention command supports incident, audit, and AI retention defaults of 365, 365, and 90 days. Tool activity shares its terminal AI run's retention. [Seq retention policies](https://datalust.co/docs/retention-policies)

```powershell
./deploy/sql/Invoke-Maintenance.ps1 -Operation Retention -Server <server> -Database <target>
./deploy/sql/Invoke-Maintenance.ps1 -Operation Retention -Server <server> -Database <target> -Batch 50 -Apply
```

The first command previews a bounded batch. Schedule the second externally with a dedicated maintenance identity. Run small batches repeatedly and monitor contention and audit outcomes. SQL serializes selection against queue admission. Expired terminal runs lose citations and tool activity before the parent run. Active incidents, published historical source references, referenced historical citations, held incidents and same-scope historical candidates during active AI work are preserved. Incidents with references retained in this pass may become eligible in later passes. Maintain `dbo.RetentionHolds` through a privileged reviewed operation. SQL and Seq have independent retention clocks. [Seq CLI retention reference](https://docs.datalust.co/docs/command-line-client)

## Secrets

Use file mounts or protected injection and never print effective Compose environment. Rotate OIDC by overlapping client credentials where supported, updating the mounted secret and restarting. Rotate SQL by provisioning a second least-privilege login, reconnecting the API, then retiring the first. Rotate Seq Read and Ingest independently and verify queries or exports before removing prior keys. Rotate a producer through new registration and disable its old identity after the exporter switches. Rotate the relay in a coordinated Collector and API restart. Rotate OpenAI independently with the existing budget and enablement gate. Remove local fixture credentials, temporary cookies and backups according to the workspace owner’s retention policy. The test harness deletes its temporary session fixture on exit.

## Synthetic pilot load

Run the existing incident Playwright fixture with `OPSPILOT_RUN_PILOT_LOAD=yes`, `OPSPILOT_LOAD_RATE=25` or `100`, and `OPSPILOT_LOAD_SECONDS=300`. The browser provisions ten synthetic scopes and executes twenty authenticated virtual operators using a scoped test account. The load driver counts gateway acknowledgements separately from sampled queryable logs. It reports per-route p50/p95/p99, request failures, driver RSS and Collector counters from the operations snapshot. End-of-run sample age is not ingestion latency. Five-minute throughput alone cannot establish sustained capacity or losslessness.

The 25 records/second, 25-second check accepted 625 generated records across 250 requests and found all 30 sampled log IDs. The 1,106 authenticated reads recorded no failures. Dashboard p95 was 1,109 ms, incident list p95 was 83 ms, and incident detail p95 was 18 ms. The synthetic detection threshold became visible in 2.30 seconds during the browser sequence before load. Driver peak RSS was 98.9 MB. A first five-minute burst accepted 30,000 records, but the test IdP session expired during the run and invalidated read and durability verification. The harness now renews that synthetic session.
