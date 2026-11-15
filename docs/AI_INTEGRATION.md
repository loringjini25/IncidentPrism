# AI incident analysis

Milestone 8 adds a separate investigation mode to the same queue and report API. Its provider-call accounting and diagnostic limits are documented in [AI Investigation](AI_AGENT.md).

Milestone 7 adds eligible knowledge citations to fixture reports. The hosted OpenAI adapter rejects packets carrying knowledge content. [Knowledge base](KNOWLEDGE_BASE.md)

An authorized engineer opens an incident and selects **Analyze with AI**. The API returns a run ID after SQL persistence. The detail page polls the run history, renders validated reports, and links citations to the incident timeline and the existing telemetry explorer. Observed facts, possible causes, recommendations for human review and missing information have separate sections.

## Providers and configuration

AI is disabled by default. For a local development run set `Analysis__Enabled=true` and `Analysis__Provider=fixture` before launching the API. The fixture emits deterministic reports from the same bounded packet and uses the same queue, output validator, persistence and UI as OpenAI. It makes no external requests.

OpenAI uses the official .NET SDK 2.15.0 and the Responses API. The SDK marks its Responses surface experimental. The adapter isolates that surface and pins the package. For an approved development test, use a dedicated development project key and configure the following values outside source control.

| Setting | Purpose |
| --- | --- |
| `Analysis__Enabled=true` | Enable new jobs and the worker |
| `Analysis__Provider=openai` | Select the hosted adapter |
| `Analysis__Model` | Choose an approved model that supports Responses Structured Outputs |
| `OPENAI_API_KEY` or `Analysis__OpenAiApiKey` | Supply the development key via environment or .NET user secrets |
| `Analysis__AllowBillableCalls=true` | Enable billable requests after approval |
| `Analysis__DailyUsdLimit` | Set the approved daily estimated spend |
| `Analysis__PricingVersion`, `Analysis__InputUsdPerMillion`, `Analysis__OutputUsdPerMillion` | Set a pricing label and current approved rates for this model |

A key alone cannot activate the provider. The adapter needs a positive configured spend limit and rates that fit one reservation. The SDK sends a foreground HTTPS request with storage and truncation disabled, strict JSON schema, a capped output, no tools and SDK retries disabled. The cost estimate uses configured base rates. Set an independent project budget in the provider account for controls outside OpsPilot. Consider data retention and residency before authorizing external evidence. [Official SDKs](https://developers.openai.com/api/docs/libraries) · [Responses API](https://developers.openai.com/api/reference/resources/responses/methods/create) · [Data controls](https://developers.openai.com/api/docs/guides/your-data)

Ollama could use the same provider interface if the chosen local model supports the report schema and has measured evidence grounding. No Ollama adapter ships in this milestone.

## Evidence and validation

The worker rechecks the requester's active SQL permissions before reading each source and again when reserving usage and committing the result. The current implementation uses same-scope evidence only. It selects up to five recent linked logs from Seq, reads up to two related traces with bounded per-query windows and result counts, and includes up to five recent timeline observations. It extracts known structured failure classes and a finite exception-type vocabulary. Traces contribute observed span and service counts. Incident metadata contributes category, severity, status and timestamps. The packet uses generic scope labels and up to 16 run-local citation IDs.

The external payload contains structured, application-generated descriptions and timestamps. It excludes names, free-form incident titles, notes and comments, raw log messages, raw exceptions, bodies, headers, arbitrary attributes, and original log and trace IDs. The timeline can report that a note exists without exporting its contents. This deliberately limits context for manual incidents. Redaction and injection tests check that raw text stays outside the provider payload. SDK content logging and SDK tracing are disabled. SQL persists only validated report JSON and referenced, minimized provenance.

Prompt and schema version 1 require an incident ID, outcome, cited summary, cited facts, hypotheses with qualitative confidence and supporting and conflicting references, cited investigation and remediation suggestions, and missing information. Strict provider output is followed by C# validation of shape, lengths, allowed fields and values, citation existence, incident association, and abstention when no diagnostic evidence exists. Refusal, incomplete responses and unsafe output fail the run. Factual support and coverage are separate evaluation criteria. Human review remains necessary.

## Queue, recovery and cost

SQL Server persists Pending, Running, Completed, Failed and Cancelled runs. A transaction-owned SQL application lock serializes queue claims, admission, and reservations across replicas. A short-lived owner token fences stale completion. The same requester, incident and UUID return the same run. The requester or a current administrator may cancel a pending run. The worker is independent of deterministic detection and process liveness.

An expired run can be reclaimed once if it never reserved provider usage. After reservation, an interrupted or ambiguous call becomes `provider_outcome_unknown` with the reservation retained for that budget day. IncidentPrism does not automatically replay a possibly billable request. A user can request a new run with a fresh UUID after reviewing usage. A pending run remains queued while the feature is disabled and can be cancelled. A changed provider, model or contract version fails an incompatible queued run when processing resumes.

Defaults are 8,000 input tokens, 1,500 output tokens, 95,000 tokens per UTC day, four requests per user per hour, two concurrent runs, 32 queued runs and a 35-second provider deadline. Configure these through `InputTokens`, `OutputTokens`, `DailyTokens`, `RequestsPerUserPerHour`, `MaxConcurrent`, `MaxPending` and `TimeoutSeconds` under `Analysis`. The input packet is bounded in UTF-8 bytes with headroom for schema and instructions. This is a conservative estimate, not a model-specific tokenizer count. Actual usage reconciles the token and optional dollar reservation when available. Report history records model, versions, timestamps, attempts, usage, latency and estimated cost. Fixture runs have no provider token charges.

## API and access

All paths below are relative to `/api/scopes/{scopeId}/incidents/{incidentId}/analysis`.

| Method and path | Result |
| --- | --- |
| `GET /` | Availability, request capability, newest 20 runs. Use `before` with the oldest ID for another page. |
| `POST /` | Submit JSON with `idempotencyKey` (UUID). Returns 202, the run and a status URL. |
| `GET /{runId}` | Status, model, attempts, timing, failure category and usage. |
| `GET /{runId}/report` | Completed report and validated citations. |
| `GET /{runId}/citations` | Authorized citation provenance. |
| `POST /{runId}/cancel` | Cancel a pending run. |

Responders and Admins can request analysis. `Analysis__AllowViewerReports=true` permits scoped Viewers to read completed reports. The default is off. Report reads recheck current SQL access, source scope and incident association. Browser mutations use the existing antiforgery protection. Completed reports remain readable to authorized users when a provider is disabled. After telemetry retention expires, its stored provenance can still appear in the report, while the explorer may no longer find the source record.

## Tests and troubleshooting

Run the backend suite with the fixture and no external credentials. Set `OPSPILOT_TEST_SQLSERVER` to an isolated master connection to exercise the migration, queue, leases and authorization on SQL Server. The [incident Playwright smoke](INCIDENT_MANAGEMENT.md#verify-and-troubleshoot) also submits fixture analysis, navigates citations, verifies access revocation, restarts the API, and checks historical access with the provider disabled. Hosted CI uses the fixture and a simulated SDK HTTP transport.

The local browser smoke rendered a fixture report with five citations in about two seconds from submission. It used native local Keycloak, SQL Server, Seq and Collector with Edge. This elapsed time includes queue polling, local evidence reads and browser polling.

Dataset `tests/IncidentPrism.UnitTests/Fixtures/analysis-v1.json` defines 14 labeled synthetic cases. The deterministic suite supported 10 of 10 reported facts, covered 10 of 10 labeled facts, abstained on all three expected cases, and handled three simulated provider failures. It observed zero secret or scope sentinel leaks. The disposable SQL integration test additionally rejected a report with mismatched citation scope. These are fixture contract measurements. Independent held-out quality, live provider cost and latency need a separately authorized live run.

If the action is unavailable, inspect the selected provider configuration and the active grant. For a failed run, inspect its sanitized failure category. For stalled runs, check SQL connectivity and worker logs, then inspect lease expiry and budget state. Use the application-level enable switch to stop new work. No worker output triggers an operational action.
