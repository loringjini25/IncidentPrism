# Operations runbook

## Daily checks and alerts

Check public `/health/live` and `/health/ready`, the administrator **Operations** panel, and the latest backup verification. Liveness is independent of dependencies. Readiness returns only Ready or Unavailable and is based on recent SQL schema/workload, authenticated Seq read, and Collector health probes. Optional AI and detection do not prevent readiness. Operations shows per-replica alert transitions, stale checkpoints, pending/failed AI runs, OTLP request counters, Collector export and queue metrics where available, and the most recent retention execution state.

The monitor requires two consecutive failed probes before raising dependency or worker alerts. Counter deltas are raised immediately. Healthy samples emit a recovery transition. Identical active alerts are deduplicated. The local destination is structured application logs and a bounded dashboard history. A replica restart resets its local history. For notification integration, route transitions from the structured log sink using alert ID, severity and state. Keep the sink independent of IncidentPrism's own ingestion.

- API healthy, SQL or Seq unavailable, Collector export failures, or growing stale checkpoints indicate IncidentPrism infrastructure work. Check database connectivity, certificate expiry, Seq key permissions, Collector logs and queue capacity. Leave detection checkpoints intact. Incomplete slices do not advance the watermark.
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

Local measurements used Windows, a Ryzen 5 9600X with 12 logical processors, about 31 GiB of RAM, and native SQL Server 17.x, Seq, Collector, and Keycloak. Runs used ten application/environment pairs and twenty overlapping read loops for one scoped test identity. Native SQL Server 2022 was verified independently in hosted CI.

| Workload | Gateway accepted | Seq sample | Authenticated reads | Dashboard p50 / p95 / p99 | List p95 | Detail p95 |
| --- | --- | --- | --- | --- | --- | --- |
| 25 records/s for 25 seconds | 625 records in 250 requests | 30/30 | 1,106, zero errors | 71 / 1,109 / 1,130 ms | 83 ms | 18 ms |
| 25 records/s for five minutes | 7,500 records in 3,000 requests | 30/30 | 13,711, zero errors | 55 / 453 / 720 ms | 32 ms | 27 ms |
| 100 records/s for five minutes | 30,000 records in 3,000 requests | 30/30 | 13,910, zero errors | 59 / 149 / 574 ms | 24 ms | 18 ms |

During the five-minute burst, p95 was 24 ms for log queries, 26 ms for knowledge search, and 23 ms for AI history. Driver peak RSS was 133.5 MB. The last sampled operations state showed an empty Collector queue, capacity 256, zero stale checkpoints, and no reported export-failure series. The synthetic failure threshold became visible in 2.25 seconds before load. That detector poll took 182 ms and processed 11 records across three rules. Post-restart detection returned in 2.46 seconds. The first five-minute attempt lost its test IdP session and was repeated with reauthentication.

During the five-minute 25 records/s run, eight-second process samples showed peak working sets of 257 MiB for the API, 160 MiB for Collector, 204 MiB for Seq, and 691 MiB for the local SQL process. Average CPU over the sampled windows was about 20% of one logical core for the API, under 1% for Collector, and 53% for Seq. SQL CPU was unavailable. The final operations sample showed queue size zero and zero stale checkpoints. The load driver now returns a failing exit code for read failures, missing samples, rejected input or an incident-read p95 at or above two seconds.

The five-minute runs exercised synthetic logs. A 30-record sample does not establish lossless delivery. Longer soak time, SQL pool instrumentation, storage growth, concurrent incident writes under load and detection latency during the live burst remain unmeasured.

## Recovery exercises

In the local Seq outage drill, scoped log queries returned HTTP 503 while Seq was stopped. Buffered telemetry became queryable 4.64 seconds after the test began submitting during the outage, including a deliberate 2.2-second outage hold before restarting Seq. All 16 records expected by the subsequent synthetic burst were queryable. The drill also verified redaction and scope isolation.

For the SQL outage exercise, set `OPSPILOT_E2E_SQL_OUTAGE=yes` in the incident browser fixture. The fixture takes only its newly created disposable database offline and verifies that API readiness drops while the process remains live. For the application rollback exercise, set `OPSPILOT_E2E_PRIOR_RELEASE` to a separate checkout with a previously built Release API. The fixture reuses its test database and signs in again to verify incident and evidence reads and scope enforcement before switching back to the current release. [Browser fixture setup](INCIDENT_MANAGEMENT.md)

With the disposable database offline, readiness returned 503 and liveness remained 200. Readiness and existing incident reads returned after the database was online, with readiness recovering in 5.01 seconds. Rolling back the local backend to Milestone 8 commit `e0de4ab` took 1.73 seconds through fresh OIDC sign-ins, incident and evidence reads, and the revoked viewer's scoped denial. The fixture then returned to Milestone 9 and read the same incident. This exercised the application release and upgraded schema. The Linux image switch remains unverified.

## Release security review

The exercised controls include TLS redirection, a same-origin policy, secure OIDC sessions, antiforgery, scope revocation and an administrator-only operations endpoint. The existing runtime limits apply to OTLP and AI. The pilot adds a Caddy body ceiling, explicit trusted proxy, CSP and a certificate-encrypted shared key ring. The review and automated checks do not constitute a formal penetration test.

The NuGet transitive scan reported no findings, and npm found zero production dependency vulnerabilities. Upgrading ESLint reduced the npm findings from nine to seven moderate development entries. The remaining chain concerns minimatch glob processing through TypeScript ESLint. It affects lint/build tooling and is absent from the runtime image. The resolver's proposed dependency downgrade risks tooling compatibility, so the chain remains tracked. The hosted Trivy scan found zero high or critical issues in the API image. Third-party service image assessments and full staging infrastructure validation are still release work. [npm advisory](https://github.com/advisories/GHSA-g3hv-75wg-m249)
