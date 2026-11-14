# Private portfolio release security review

## Review scope

The review covered tracked source and configuration, the committed history and artifact paths, the synthetic SQL and browser fixtures, all portfolio screenshots, and GitHub settings and workflows relevant to artifact access. Repository access remains private. The review applies to the synthetic portfolio candidate.

| Area | Finding |
| --- | --- |
| History and source | The tracked-file and history inventory contained no local secret, key, database, backup, log, or generated dependency files. Pattern checks for standard private-key and token formats flagged no tracked files. The pilot workflow uses redacted Gitleaks over full history on every main run. The [Milestone 9 baseline](https://github.com/loringjini25/OpsPilot-AI/actions/runs/43647810551) reported no leaks. |
| Configuration | The Keycloak realm uses loopback development callbacks. Local settings are passed through the process environment or Development user secrets. The Linux pilot mounts application secrets, specifies its trusted proxy, uses protected SQL transport, and keeps the SQL and telemetry networks private. Synthetic fixtures and placeholders are expected in tests. |
| Screens and artifacts | Screenshots came from the authenticated fixture and were visually reviewed. Visible display names, service identifiers, evidence, and timeline text belong to the synthetic demo. The images omit registration token responses and login forms. The review excluded ignored local credentials, test logs, certificates and temporary screenshots from release content. |
| Dependencies and image | The milestone baseline found zero NuGet or production npm findings and zero high or critical API image findings. Seven moderate findings remain in the npm development chain through minimatch. Keep the lint dependencies on compatible versions and reassess when patched versions resolve together. |
| Ownership and visibility | The release is a private tag and private Actions artifacts for repository collaborators. The GitHub account and commit attribution remain associated with the repository. The vendored OpenTelemetry protocol files retain their upstream license. Repository-wide licensing and any public distribution require separate authorization. |

## Trust and operational limits

- Operator identity comes from OIDC. User and grant state comes from SQL. Revocation is enforced on subsequent scoped reads and at worker, report and diagnostic boundaries. State-changing browser endpoints require antiforgery validation.
- The telemetry gateway reconstructs identity metadata and removes arbitrary text before forwarding. Collector and Seq credentials are separated by role. Seq samples give a bounded view of storage and are subject to retention.
- The investigation dispatcher limits tools and typed arguments, runs authorized reads, and persists sanitized activity. Hosted AI request contracts were verified with simulated transport. Live egress behavior, quality, and account-specific retention and residency need review before hosted use with operational inputs.
- Formal security assessment, third-party image review, integrated Linux OIDC, and public publication review remain open. [Release gates](RELEASE_NOTES.md#readiness-and-release-gates)
