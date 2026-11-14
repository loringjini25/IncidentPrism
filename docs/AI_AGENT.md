# AI Investigation

Open an incident and select **Start investigation** in the AI Investigation section. A Responder or Admin can optionally ask an incident-specific question of up to 400 printable characters. The server stores the question for authorized management history and maps selected keywords to a bounded diagnostic intent. The exact question is excluded from provider payloads and Viewer history. The original **AI Analysis** section continues to run single-pass analysis.

## Execution and trust boundary

```mermaid
flowchart LR
  UI[Incident workspace] --> Queue[Scoped SQL analysis queue]
  Queue --> Worker[Bounded investigation worker]
  Worker --> Provider[Fixture or OpenAI Responses]
  Provider --> Policy[Typed argument validation and SQL authorization]
  Policy --> Diagnostics[Read-only diagnostic dispatcher]
  Diagnostics --> Seq[(Scoped telemetry)]
  Diagnostics --> SQL[(Incident and knowledge reads)]
  Diagnostics --> Audit[(Tool activity and audit)]
  Diagnostics --> Worker
  Worker --> Report[Structured output and citation validation]
  Report --> Queue
  Queue --> UI
```

A worker claims a run, checks requester access, loads baseline evidence and reserves usage. Each provider turn returns a single proposed call or final structured output. The worker validates the proposal, writes a fenced tool activity row, executes the authorized read, and feeds bounded observations back to the provider. The final turn disables tool calls. A valid report can record insufficient evidence. Structured output, exact citation validation, and confidence labels reuse the incident report contract.

## Tool contracts

| Tool | Version 1 input | Result and policy |
| --- | --- | --- |
| `incident_trace` | `{"reference":2}`, baseline citation ordinal 1–16 | Checks the linked event and trace against same-scope incident evidence. Examines up to 24 spans in a four-minute window and returns sampled span, service, and error counts plus a trace citation. |
| `failure_statistics` | `{"minutes":10}`, range 1–30 | Counts distinct canonical events for the current rule across services in the incident scope. The end of the window is bound to the baseline incident context. A three-page ceiling rejects incomplete samples. |
| `related_incidents` | `{"days":90}`, range 1–90 | Returns up to three prior resolved incidents for the same scope, rule and registered service. Supplies verified resolution status and date. Notes and root cause hypotheses remain out of the result. |
| `approved_runbooks` | `{"limit":3}`, range 1–3 | Fixture only. Searches opted-in published runbooks for the trusted incident category and cites exact document versions and chunks. |

The registry accepts exactly the declared integer field. The server supplies requester, incident, times and scope. It checks the current SQL grant and identity before each provider turn, before and after reading a tool result, and before delivering output. It checks the activity again before report persistence. Historical incidents and knowledge cannot serve as direct facts about the current incident. Source links use existing authorized pages. Retired or reopened sources can lose navigable links while citation provenance remains.

The dispatcher receives only scoped read interfaces. No tool can change incident state, run commands, execute arbitrary queries or access a caller-selected network destination. Tool outputs are treated as data. Hosted output receives generated summaries and ordinals. Raw questions, log and note text, document excerpts, source identifiers and credentials stay outside the OpenAI payload.

## Providers and budgets

Use `Analysis__Enabled=true` and `Analysis__Provider=fixture` for local runs. The fixture chooses tools deterministically and uses the real dispatcher. The OpenAI adapter uses SDK 2.15.0, strict Responses function declarations, one proposal per turn, and stateless `function_call_output` replay. It disables provider storage, parallel calls and SDK retries. It omits the runbook tool and rejects knowledge-bearing turns before transmission. OpenAI requires the existing key, spend approval and configured rates. [OpenAI function calling](https://developers.openai.com/api/docs/guides/function-calling)

| Analysis setting | Default |
| --- | --- |
| `InvestigationTools` | 6 |
| `InvestigationRequests` | 7, including synthesis |
| `InvestigationSeconds` | 90, including evidence gathering |
| `InvestigationEvidence` | 16 citations |
| `InvestigationResultBytes` | 1,600 UTF-8 bytes per tool result |
| `InvestigationInputTokens` | 24,000 across provider turns |
| `InputTokens`, `OutputTokens` | 8,000 max input per call and 1,500 output across the run |
| `TimeoutSeconds`, `MaxConcurrent` | 35 seconds per provider call and two concurrent runs across the shared queue |

The SQL transaction reserves total investigation capacity against the existing daily token and dollar limits before the first provider turn. The adapter bounds serialized input with conservative headroom. The workflow subtracts actual usage across calls. Unknown hosted usage retains the reservation. Diagnostic calls have a separate 12-second limit. Budget exhaustion stops further tools. If no valid final report exists, the run fails and completed safe activity stays visible.

## Persistence and API

Migration `20261114173423_ReadOnlyInvestigation` adds run mode, question, provider request count, tool-call activity and optional tool and historical incident references on citations. Each activity row is keyed by run and sequence and records stable tool name, contract version, sanitized arguments, start and finish times, disposition and evidence count. Only generated aggregate and trace observations are copied into activity. The audit trail covers request, selection, execution, denial, failure, completion, cancellation and exhaustion.

The existing queue owns claims and budgets. An expired lease before reservation may be reclaimed once. A worker interrupted after reservation does not continue or resubmit the investigation. The run records an uncertain outcome, closes unfinished diagnostics and preserves activity. Pending cancellation is available through the existing endpoint.

All paths sit under `/api/scopes/{scopeId}/incidents/{incidentId}/analysis`. POST `{"idempotencyKey":"UUID","investigation":true,"question":"Optional question"}` to queue an investigation. GET with `?investigation=true` lists its history. GET `/{runId}/tools` returns diagnostic activity. Existing status, report, citations and pending cancellation endpoints apply. Viewer report access follows the existing opt-in setting. The same key with a different mode or question returns conflict.

## Verification

Run `dotnet test -c Release` with the fixture. Set `OPSPILOT_TEST_SQLSERVER` for the disposable database suite. The offline HTTP handler verifies the SDK request body, function replay, strict declarations, usage parsing, and failure without retries. The SQL suite covers upgrade, deduplication, denial, revocation, interruption and tool and request ceilings. The incident Playwright smoke exercises all four tools, exact version navigation and persisted activity after the API restarts.

Local verification passed 78 backend tests, including 23 integration tests with SQL Server. The Playwright fixture on Edge, local Keycloak, the Collector and Seq used five provider turns and four successfully executed tools. The report displayed eight citations in 2.18 seconds. All four labeled questions selected the expected tool in the deterministic tests. The conflicting-evidence fixture verified direct support for both reported observations and kept the opposing observation separate in the hypothesis. Six malformed or disallowed proposal cases were rejected. A missing-evidence fixture abstained. The offline and SQL tests verified that the tested question marker did not reach hosted transport and that proposed scope overrides and mid-run revocation failed closed.

Live OpenAI behavior and model quality require an approved live evaluation. Fixture selection and citation tests measure deterministic behavior. The local verification used compatibility level 160, and [hosted pilot verification](https://github.com/loringjini25/OpsPilot-AI/actions/runs/43647810551) subsequently ran the full suite on native SQL Server 2022.
