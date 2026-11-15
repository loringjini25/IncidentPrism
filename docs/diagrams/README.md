# Architecture diagrams

## System architecture

```mermaid
flowchart LR
    Operator["On-call engineer"] --> SPA["React console"]
    subgraph Host["IncidentPrism .NET host"]
        API["ASP.NET Core API and OTLP gateway"]
        UseCases["Application services and policies"]
        Workers["Detection, analysis, and operations workers"]
        Retrieval["Scoped knowledge retrieval"]
        Adapters["EF Core, Seq, and AI provider adapters"]
        API --> UseCases
        Workers --> UseCases
        UseCases --> Retrieval
        UseCases --> Adapters
        Retrieval --> Adapters
    end
    SPA -->|"Same-origin HTTPS and sessions"| API
    API <-->|"Authorization code and PKCE"| OIDC["OIDC provider"]
    Workloads["Instrumented services"] -->|"OTLP with registered identity"| API
    API -->|"Allowlisted OTLP"| Collector["OpenTelemetry Collector"]
    Collector --> Seq[("Seq")]
    Adapters --> Seq
    Adapters --> DB[("SQL Server")]
    Adapters --> AI["Deterministic fixture or gated OpenAI"]
```

## Telemetry flow

```mermaid
flowchart LR
    Service["Instrumented service"] -->|"HTTP/protobuf and bearer credential"| Gateway["Authenticate OTLP producer"]
    Registry[("SQL service registration")] -->|"Canonical service and scope"| Gateway
    Gateway -->|"Rebuilt attributes and separate relay token"| Collector["Collector batch and retry"]
    Collector -->|"Scoped logs and spans"| Seq[("Seq")]
    React["React telemetry explorer"] -->|"Selected scope, time window, trace ID"| Query["Scoped query API"]
    Query -->|"Authorize before querying"| Seq
    Seq -->|"Bounded event or span page"| Query
    Query --> React
```

## Incident detection

```mermaid
flowchart LR
    Logs[("Canonical scoped failure logs in Seq")] --> Poll["Detection worker reads a bounded slice"]
    Checkpoint[("SQL lease, fence, and watermark")] --> Poll
    Poll --> Rules["Versioned rules and event deduplication"]
    Rules -->|"Complete slice and valid lease"| Commit["Atomic checkpoint, incident, evidence, and audit"]
    Commit --> Checkpoint
    Commit --> Incidents[("SQL incident records")]
    Incidents --> Project["Scoped incident dashboard"]
    Poll -->|"Incomplete slice"| Retry["Retry from existing watermark"]
```

## AI analysis

```mermaid
flowchart LR
    Request["Authorized incident analysis request"] --> Queue[("SQL run and budget reservation")]
    Queue --> Gather["Reauthorize, minimize, and label evidence"]
    Gather --> Provider["Fixture or gated OpenAI Responses adapter"]
    Provider --> Validate["Validate schema, citation IDs, and scope"]
    Validate --> Report[("Persisted report, usage, and provenance")]
    Report --> Delivery["Authorized report and evidence links"]
```

## Knowledge retrieval

```mermaid
flowchart LR
    Markdown["Runbook or reviewed historical Markdown"] --> Publish["Scoped approval and publication"]
    Publish --> Chunk["Versioned sections and content hashes"]
    Chunk --> Embed["Local deterministic feature vectors"]
    Embed --> Index[("SQL versions, chunks, and vectors")]
    Query["Scoped search or fixture AI"] --> Gate["Authorize and select eligible versions"]
    Index --> Gate
    Gate --> Rank["Bounded lexical shortlist and exact cosine scoring"]
    Rank --> Links["Snippets and exact version / section citations"]
```

## Read-only investigation

```mermaid
flowchart LR
    Req["Investigation on a scoped incident"] --> Job["SQL queue and bounded C# loop"]
    Job --> Proposal["Typed provider proposal"]
    Proposal --> Gate["Validate contract, limits, and current grant"]
    Gate --> Tools["Failure counts, trace, related incidents, fixture runbooks"]
    Tools --> Activity[("Sanitized diagnostic history")]
    Tools -->|"Evidence for the next bounded turn"| Job
    Job --> Validate["Validate final report and citation provenance"]
    Validate --> Report["Authorized cited report"]
```

## Linux pilot deployment

```mermaid
flowchart LR
    Operator["Browser and OTLP producers"] -->|"HTTPS"| Proxy["Caddy reverse proxy"]
    Proxy -->|"Trusted proxy on edge network"| API["Non-root ASP.NET Core and React container"]
    API <-->|"OIDC HTTPS"| Identity["External identity provider"]
    API -->|"Encrypted SQL on data network"| DB[("SQL Server 2022")]
    API -->|"Authenticated OTLP on telemetry network"| Collector["Collector"]
    Collector -->|"Ingest key"| Seq[("Seq")]
    API -->|"Read key"| Seq
    Secret["Mounted secrets and certificate"] --> API
    Keys[("Encrypted session key ring")] --- API
```

[Architecture and security boundaries](../ARCHITECTURE.md) · [Deployment](../DEPLOYMENT.md) · [Demo workflow](../DEMO.md)
