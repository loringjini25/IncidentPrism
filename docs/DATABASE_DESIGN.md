# Database design

SQL Server 2022 at compatibility level 160 is the schema target. Milestone 3A implements the first three registry tables using EF Core 10. The later entities in this document remain design proposals. Use generated bigint primary keys for operational rows, bounded strings for codes and identity claims, UTC datetime2 timestamps, and rowversion for mutable incident rows. Use opaque external IDs if a future integration needs stable public IDs. Sequence gaps are acceptable.

## Implemented in Milestone 3A

The `InitialApplicationRegistry` migration creates `Applications`, `Environments`, and `ApplicationEnvironments`, plus EF Core's migration history. It seeds no registry rows.

- Applications have an identity PK, a unique slug, a display name, and nullable UTC `ArchivedUtc`. Environments have an identity PK, a unique code, and a display name. Slugs and codes use `varchar(64)` with case-insensitive, accent-sensitive collation. The Application layer trims and lowercases identifiers and accepts ASCII letters, digits, and single hyphen separators. Display names use `nvarchar(200)`.
- ApplicationEnvironments links each application and environment through two required foreign keys. The unique `(ApplicationId, EnvironmentId)` index enforces one link per pair. An index on `EnvironmentId` supports reverse lookup. Both foreign keys use `NO ACTION` so a referenced row cannot be deleted by cascading. Archival keeps historical scope links intact and excludes the application from active-scope lookup.
- `OpsPilotDbContext` is scoped and uses SQL Server compatibility level 160, a 30-second command timeout, and EF Core's default disabled sensitive-data logging. Database configuration is read from `ConnectionStrings:OpsPilot`. Missing configuration fails at registry use. Connection failures propagate through the infrastructure boundary for future authorized callers to handle. The public liveness endpoint performs no database access.

See the [local setup and migration commands](../README.md#set-up-the-local-database).

The product rename retains `OpsPilot_Dev`, the existing schema, and all migration IDs. Historical migration model metadata still uses its original CLR names. The rename introduces no migration.

## Configurable SQL log sources

`20261115123521_DynamicSqlLogSources` adds a display name, source mapping, optional initial ID and filtered unique binding key to `SqlLogSources`. The binding key covers scope, approved endpoint, database, schema and table. The service FK index allows multiple bindings to the same registered service. The existing rows retain their IDs, checkpoints, leases and settings. `ProcessedSqlLogs` adds a `datetime2(7)` source timestamp and retains historical values in its existing datetime column. Credentials reside in the deployment's profile secret provider. [Data Sources](DATA_SOURCES.md)

## Implemented in Milestone 3B

`20261113173420_RegistryAccessAndAudit` adds `Users`, `Roles`, `UserRoles`, `ApplicationAccessGrants`, and `AuditRecords` and seeds Admin, Viewer, and Responder. The migration preserves the existing registry tables.

- Users use a unique, binary-collated issuer and subject pair. Only a completed OIDC sign-in provisions a user. The local display name is bounded and users can be disabled at the database boundary.
- UserRoles accepts only the deployment-wide Admin role. ApplicationAccessGrants accepts only Viewer and Responder, references the user and existing application-environment link, and uses a composite key to prevent duplicates. An index supports queries by scope and user.
- AuditRecords records the actor when applicable, target type and ID, optional scope and role, outcome, and UTC timestamp. The first-admin deployment operation records a system actor and the target identity. Registry changes and their audit rows share one transaction. Audit records contain no token, secret, or request body.

## Core schema through Milestone 5

`20261113205853_IncidentLifecycleAndDetection` adds six tables and their indexes. Existing registry and audit tables are referenced by foreign keys. `DetectionRuleOverrides` stores the Admin-controlled enable flag per rule. Filtered unique indexes enforce one active automatic incident per scope, rule and fingerprint and one timeline entry per occurrence key. Timeline pages use the monotonically increasing event ID. Evidence retains the original observation time. Progress stores the last successful window start and UTC time alongside the watermark. An incident read returns its SQL rowversion for the next mutation.

Milestone 4 implements `ServiceRegistrations` with a bigint identity key, a restricted foreign key to the existing application-environment link, unique scope/namespace/name, and a unique SHA-256 producer credential digest. Enabled state controls ingestion and service changes reuse the audit transaction. Seq retains the telemetry payloads.

| Entity | Milestone | Keys and relationships | Essential indexes and invariants |
| --- | --- | --- | --- |
| Applications | 3A | PK ApplicationId. Slug, display name, archived timestamp. | Unique normalized Slug. Archive when references exist. |
| Environments | 3A | PK EnvironmentId. Code and display name. | Unique normalized Code. |
| ApplicationEnvironments | 3A | PK ApplicationEnvironmentId. FKs to Applications and Environments. | Unique ApplicationId, EnvironmentId. |
| ServiceRegistrations | 4 | PK ServiceRegistrationId. FK to ApplicationEnvironments. Namespace, name, trusted workload identity binding. | Unique scope, namespace, name. Unique verified workload binding under its issuing authority. |
| Users | 3 | PK UserId. OIDC issuer, subject, display name, disabled timestamp. | Unique issuer and subject pair with case-sensitive identifier comparison. Deactivate referenced users. |
| Roles | 3 | PK RoleId. Seed Admin, Responder and Viewer. | Unique Code. Admin is deployment-wide. |
| UserRoles | 3 | Composite PK UserId, RoleId. FKs to Users and Roles. | Deployment-wide administrative grant. Audit grants and revocations. |
| ApplicationAccessGrants | 3 | Composite PK UserId, ApplicationEnvironmentId, RoleId. FKs to Users, ApplicationEnvironments and Roles. | Reverse index on scope and user. Responder and Viewer grants carry resource scope. |
| Incidents | 5 | PK IncidentId. FK to ApplicationEnvironments and nullable assigned UserId. Status, severity, opened/updated/closed timestamps, origin, rule ID and fingerprint for detected incidents, rowversion. | Scope, Status, UpdatedUtc descending for queues. AssignedUserId, Status, UpdatedUtc for workload. Unique filtered scope, RuleCode and Fingerprint for active detected incidents using a persisted business-state flag updated with Status. |
| IncidentEvents | 5 | PK IncidentEventId. FK to Incidents and nullable actor UserId for system actions. Event type, timestamp and bounded payload. Stores creation, assignment, comments, notes, rule occurrences and resolution details. | IncidentId, OccurredUtc, IncidentEventId for ordered pagination. Unique filtered OccurrenceKey for detector retries. |
| IncidentEvidenceReferences | 5 | PK EvidenceId. FKs to Incident and source ApplicationEnvironment. Store provider, signal kind, opaque source record ID, observed time, optional trace/span IDs and bounded redacted excerpt. | IncidentId, ObservedUtc for detail. Unique incident, source scope, provider, signal kind and source ID. Scope-check links on write and read. |
| IncidentStatusHistory | 5 | PK StatusHistoryId. FK to IncidentEvents with one row per linked event. From/to status, including null From on creation. Actor and time come from the linked event. | Unique IncidentEventId. Timeline index on IncidentEvents supports history lookup. |
| DetectionProgress | 5 | Composite PK ApplicationEnvironmentId, RuleCode. Watermark, bounded rule checkpoint, lease owner, expiry, fencing token and version. | Lease expiry index if scheduling scans by expiry. Persist lease-guarded checkpoint in the same transaction as incident changes. |
| AuditRecords | 3 onward | PK AuditId. Nullable actor FK, optional resource scope FK, resource type/ID, action, result and UTC timestamp. | Scope and time for scoped review, actor and time for access investigations. Record identifiers and decisions with minimized metadata. |

Use stable service identity from the registry. Evidence may come from any service in the incident's own scope. Each reference stores its source scope and is filtered by that scope on read. The incident endpoints enforce access before returning the reference, and the telemetry endpoints authorize the source again when opening it.

Open → Acknowledged → Investigating → Resolved supports an explicit Resolved → Open transition. Direct resolution from an active state requires a note. Reopening returns a conflict that identifies the active incident when another episode owns the same fingerprint. An incident mutation, typed status history, timeline events and audit commit together. Stale versions return a conflict.

## Implemented in Milestone 6

`20261114093736_AiIncidentAnalysis` adds `AiInvestigationRuns` and `AiRunEvidence` with restricted foreign keys to incidents, users, scopes, timeline events and evidence references. Run indexes cover scoped history, the queue, reservation time and request admission. A unique index binds requester, incident and idempotency key. Evidence uses a composite key of run and citation ID. A transaction-owned SQL application lock and expiring owner token protect claims, reservations and finalization.

## Implemented in Milestone 7

The knowledge migration adds five tables and a nullable provenance FK from AI citations. Embeddings use little-endian float32 bytes in SQL Server 2022-compatible storage. Publication, retirement and index activation use scope-level transaction locks. Existing analysis and incident rows are preserved. [Knowledge base](KNOWLEDGE_BASE.md)

## Implemented in Milestone 8

`20261114173423_ReadOnlyInvestigation` adds `InvestigationToolCalls`, keyed by run and sequence, investigation mode and provider request count on the shared queue, and nullable tool and historical incident citation relationships. It preserves Milestone 6 and 7 reports. [AI Investigation](AI_AGENT.md)

## AI and later entities

| Entity | Milestone | Design |
| --- | --- | --- |
| AiInvestigationRuns | 6 | PK RunId. FKs to Incident and requester. Track type, status, job timestamps, lease and attempts, provider/model, prompt/schema version, idempotency key, usage, failure code and validated output. Index IncidentId plus RequestedUtc, and Status plus NextAttemptUtc. Unique requester, incident, idempotency key. |
| AiRunEvidence | 6 onward | PK RunEvidenceId. FK to RunId and optionally IncidentEvidenceReferences. Store run-local citation ID, provenance, source scope, source ID/version, redacted extract or digest. Unique RunId and citation ID. Extend to versioned knowledge citations in M7 and scoped tool results in M8. |
| KnowledgeDocuments, DocumentVersions, DocumentChunks | 7 | Canonical SQL IDs and publication/scope metadata. Version and chunk ordinals are unique within their parents. Store content hashes, source URI/section, embedding model and dimensions. Scope and publication changes govern retrieval eligibility. |
| InvestigationToolCalls | 8 | PK ToolCallId, FK RunId. Sequence, tool name, policy decision, latency, status and evidence IDs. Unique RunId and sequence. Retain minimized invocation metadata. |

## Retention and operations

- Milestone 9 adds `RetentionHolds` with one hold per incident and tests bounded, transactional SQL cleanup. Cleanup preserves active and held incidents and protects sources referenced by retained evidence. [Retention controls](OPERATIONS.md#retention)
- Apply a 14-day starting retention window in Seq. Links to expired telemetry show an unavailable-source state and any authorized retained excerpt. Save only minimal redacted excerpts needed for incident review, with their own incident/evidence retention policy.
- Start with 365 days for resolved incident and audit records and 90 days for AI runs and tool traces. Use shorter evidence-excerpt retention where data sensitivity requires it. Purge in bounded, restartable batches. Plan explicit FK deletion order and operational exceptions for preservation holds. Keep active incidents until disposition.
- For knowledge retirement, remove retrieval eligibility immediately, delete derived embeddings under the retention policy, and keep only approved minimal provenance needed by existing investigations.
- Start with one database. Apply migrations as a release step with a separate principal. Test empty-database migration, upgrade, restore, filtered uniqueness, concurrent writes, and cleanup against real SQL Server. Review query plans and growth before adding indexes or partitioning.
