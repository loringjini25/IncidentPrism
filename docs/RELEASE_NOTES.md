# IncidentPrism release notes

## Current development

The application, solution and projects use the IncidentPrism name. Development includes a same-origin administrator Swagger UI over the existing API. The release tag below records the original portfolio candidate. [API documentation](API_DOCUMENTATION.md)

## OpsPilot AI — v1.0.0-rc.1

This is the release record for the original product name. For the current IncidentPrism API and development workflow, see [API documentation](API_DOCUMENTATION.md) and [developer setup](DEVELOPER_SETUP.md).

The private portfolio candidate packages the system diagrams, screenshots, reproducible synthetic demo, engineering case study, and deployment evidence. The application is ready for an isolated synthetic pilot.

## Delivered across the roadmap

| Milestone | Delivered |
| --- | --- |
| 1 | Product journeys, architecture, database design, decisions and acceptance roadmap. |
| 2 | .NET solution, React shell, process liveness, OpenAPI in Development, and baseline test and CI setup. |
| 3A and 3B | SQL Server registry and migrations, confidential OIDC sessions, role and scope grants, and audit. |
| 4 | OTLP gateway with trusted producer identity, Collector, Seq, scoped log and trace exploration, and synthetic services. |
| 5 | Versioned rules, durable and fenced detection progress, incident lifecycle, evidence and dashboard. |
| 6 | Queued incident analysis, fixture and OpenAI adapters, validated citations, budgets and run history. |
| 7 | Approved Markdown and related history, versioned sections, deterministic vectors, and hybrid retrieval. |
| 8 | Bounded read-only investigation, typed authorized diagnostics, activity history and structured reports. |
| 9 | Linux Compose and TLS, operational monitoring, retention, tested SQL upgrade and restore, pilot load and recovery checks, and private artifacts. |
| 10 | Reproducible fixture walkthrough, rendered app screenshots, portfolio case study and interview outline. |

## Verification

Native SQL Server 2022 CI ran all 81 backend tests. Standard verification covers backend, frontend lint and production build, and telemetry configuration. Pilot verification builds the Linux image, checks HTTPS behavior, runs dependency, history and image scans, and packages migrations. The Playwright walkthrough separately verifies the authenticated app from registration through resolution. [Demo](DEMO.md) · [Engineering metrics](CASE_STUDY.md#evidence-from-verification)

## Artifacts and versioning

The Git tag identifies the same commit as the successful standard and pilot runs. The private pilot workflow packages the SHA-labeled API image archive, including its production React assets, with image.sha256. The deployment archive includes Compose, runbooks' supporting scripts, fresh and Milestone 8 upgrade migrations, revision.txt and checksums.sha256 for the migrations. Use the private workflow run for the tagged SHA. Its artifacts have a 14-day retention window. [Pilot workflow](../.github/workflows/pilot.yml) · [Build and inspect artifacts](DEPLOYMENT.md#package-migrate-and-start)

## Readiness and release gates

| Scope | Assessment |
| --- | --- |
| Private portfolio | Ready for a technical walkthrough with synthetic inputs. |
| Isolated synthetic pilot | Ready within the exercised conditions. |
| Controlled staging | Open pending integrated Linux OIDC, prior-image rollback, Collector fault and multi-replica drills, storage pressure and actual Seq expiration. |
| Production | Open pending staging gates, longer load with concurrent writes, SQL pool and detection-under-load measurements, off-host and full log-chain restore against RPO/RTO, formal security review and dependency/image assessment. Live OpenAI and embedding relevance also need evaluation before enabling them with operational evidence. |

The repository remains private. Any public distribution is subject to separate authorization and review. [Security and publication review](SECURITY_REVIEW.md)
