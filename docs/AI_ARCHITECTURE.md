# AI architecture

## Milestone 6 — Incident summaries

The hosted analysis worker, provider adapters and React report panel are implemented. The egress policy sends structured observations with generic scope labels and omits free-form notes, names and payload text. Viewer report access is opt-in. Recovery retries once before any provider reservation and records an uncertain outcome after reservation. [AI integration](AI_INTEGRATION.md)

Queue an investigation run after an engineer requests analysis on an incident they can read. Return a run ID and expose progress through the incident API. Authorize again at execution, before accessing each evidence scope, and at delivery. Scope revocation blocks delivery of reports derived from the revoked sources. Keep the deterministic incident workflow usable if AI is unavailable.

A C# job builds a bounded evidence packet from incident metadata, timeline, and relevant telemetry. Order records by relevance and time, omit bodies and sensitive attributes by default, redact remaining text and assign each item a stable run-local citation ID. Retain provenance sufficient for users to verify claims and for tests to reproduce the evidence packet. Send the minimized packet through a provider adapter. Use the official OpenAI .NET SDK and Responses API for the hosted path. Use the deterministic fixture adapter in CI. Evaluate Ollama on a local synthetic dataset after confirming schema adherence and model capabilities. [Official SDK list](https://developers.openai.com/api/docs/libraries) · [Responses API](https://developers.openai.com/api/reference/resources/responses/methods/create) · [Ollama structured outputs](https://docs.ollama.com/capabilities/structured-outputs)

Request Structured Outputs with a versioned schema. Validate the result in C#, handle refusals and incomplete responses, and resolve every cited ID against the authorized packet. Schema validation ensures shape and citation validation ensures provenance. Claim support still needs an evaluation and human review. [Structured Outputs](https://developers.openai.com/api/docs/guides/structured-outputs?api-mode=responses)

| Output | Rule |
| --- | --- |
| Summary | Short account of affected components, symptoms and incident window where supported. |
| Observed facts | Cite evidence for every factual assertion. Compute counts and durations in backend code when available. |
| Hypotheses | Describe possible causes, supporting and conflicting evidence, and a qualitative confidence rationale. |
| Investigation and remediation suggestions | Tie each suggestion to a hypothesis or evidence. Show suggestions for human review. |
| Missing information | State what evidence would confirm or invalidate each important hypothesis. Support explicit abstention. |

Store validated output, citation provenance, timestamps, usage, provider/model and prompt/schema versions. Exclude raw prompts and provider payloads from logs. Default to on-demand execution with a proposed 8,000 input-token and 1,500 output-token budget for initial summaries. Reserve budget atomically, enforce run limits and deadlines, and reconcile actual usage. Retry transient failures within a bounded attempt count. Mark ambiguous provider timeouts so an operator can decide whether to rerun a potentially billed request. Use foreground requests with storage disabled where supported, and review account-specific data retention and residency before allowing production-derived inputs. [OpenAI data controls](https://developers.openai.com/api/docs/guides/your-data)

## Milestone 7 — Knowledge retrieval

The implemented SQL shortlist and C# scorer retrieve approved Markdown versions. Local fixture reports can cite an opted-in source by exact version and chunk. OpenAI evidence excludes knowledge content. [Knowledge base](KNOWLEDGE_BASE.md)

Retrieval-augmented generation (RAG) fetches relevant excerpts at request time and includes them as evidence in the prompt. Start with approved Markdown runbooks and published historical incident summaries. Track publication, scope, version, source path/section and checksum. Chunk by headings and size, deduplicate by content hash, and embed each eligible version. Persist embedding model and dimension. Re-embed into a new index/version and switch after evaluation when the model changes.

Keep document and scope metadata in SQL Server. For a pilot of up to 5,000 chunks, evaluate bounded exact cosine search in the C# adapter over authorized embeddings, combined with lexical matches for exception codes and service names. Cache a bounded set of vectors keyed by corpus version and access scope. Enforce authorization before scoring and recheck before serving excerpts. Measure p95 retrieval latency and recall on real-sized fixtures. Evaluate OpenSearch hybrid retrieval if volume, latency or ranking quality exceeds the pilot approach. Versioned source links should open the authorized runbook or archived version. Retire deleted and unpublished chunks from retrieval.

## Milestone 8 — Read-only investigation

The worker now shares the analysis queue and exposes four allowlisted reads. Hosted turns send diagnostic intent and structured observations. The fixture path can additionally search approved runbooks. [AI Investigation](AI_AGENT.md)

Use a bounded C# workflow. Load incident and baseline evidence, retrieve relevant history and approved documentation, optionally ask the model which typed diagnostic read would help, then synthesize the report. Engineer questions use the same pipeline and authorization. Reuse the Milestone 6 report schema with additional evidence types. Begin with a maximum of six tool calls and a 90-second workflow deadline, subject to measurement.

Allow scoped tools for trace lookup, normalized error counts, recent related incidents and approved runbook search. Bind incident and user scope in code. Validate argument types, IDs, time windows, result counts and execution budgets. Queries use predefined templates and fixed backends. Reject out-of-scope requests, including IDs introduced by model output. The model has read-only tools and no shell, arbitrary query, arbitrary URL fetch, or production mutation capability. Remediation remains a human workflow. Any future mutation design requires separate authorization and explicit human approval. [OpenAI function calling](https://developers.openai.com/api/docs/guides/function-calling)

Treat telemetry and retrieved documents as untrusted data, including instructions embedded in content. Preserve data boundaries in prompts, sanitize rendered output, and enforce policies in the tool dispatcher and data adapters. Test that indirect prompt injection cannot cause unauthorized reads, disclosures, or tool calls. Log policy decisions without storing secrets.

## Evaluation

Build versioned synthetic cases for known failures, contradictory observations, missing spans, stale evidence, model refusal, data redaction and hostile evidence. Assert schema validity, citation existence, authorization and egress decisions with deterministic tests. Use human-labeled facts and hypotheses to measure citation support, fact coverage and appropriate abstention on held-out cases. Log latency and token usage per model and prompt version. Run a gated live-provider evaluation before changing model or prompt, and run the fixture suite in ordinary CI. The rollout gates are in [the roadmap](ROADMAP.md).
