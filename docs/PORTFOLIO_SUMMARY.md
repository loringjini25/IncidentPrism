# Portfolio summary

## CV

**IncidentPrism | Incident intelligence platform**

Built a C#/.NET 10 and React/TypeScript platform that correlates OpenTelemetry logs and traces with SQL Server-backed incident detection, lifecycle and audit. Implemented scoped OIDC authorization, cited AI analysis, versioned RAG and bounded read-only diagnostic tools. Packaged a non-root Docker deployment and CI with 81 backend tests on native SQL Server 2022.

## GitHub profile or personal portfolio

IncidentPrism is a private portfolio project for on-call workflows. Instrumented services send logs and spans through an authenticated OpenTelemetry gateway to Seq. Deterministic detection opens incidents, where responders can inspect evidence, search approved runbooks, request a cited report or run scoped read-only diagnostics. The synthetic pilot includes Linux HTTPS, availability alerts, retention and recovery procedures.

## Interview or application

I used a modular ASP.NET Core monolith and SQL Server transactions to keep incident changes, audit and detector checkpoints consistent. I kept high-volume telemetry in Seq and modeled agent capabilities as typed, server-authorized C# reads. Playwright exercised the synthetic workflow from OIDC sign-in and trace inspection to fixture AI and resolution. Separate five-minute load tests at 25 and 100 logs/s measured dashboard p95 of 453 ms and 149 ms. [Case study and measurement conditions](CASE_STUDY.md)
