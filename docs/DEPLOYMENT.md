# Isolated pilot deployment

The Linux amd64 image serves the compiled React files and ASP.NET Core API on the same origin. Caddy terminates TLS and proxies to an unpublished API port. Seq and Collector share a private telemetry network. SQL Server 2022 can use the private Compose data network and optional `sql` profile. Configure an external HTTPS OIDC provider reachable by the API and browsers. The pilot stack is for synthetic data.

## Prepare

- Use a Linux amd64 host with Docker Compose, persistent storage, adequate memory for the SQL Developer profile, and a private source checkout. Review port and subnet allocations before starting. The proxy's fixed address must match `Hosting__TrustedProxy`.
- Provision a certificate and key with the configured host in the SAN. Place them in the directory identified by `OPSPILOT_CERT_DIR` as `tls.crt` and `tls.key`. Use a trusted issuer for staging. The CI smoke creates a dedicated disposable certificate. Mount replacements and restart the proxy after validating them. Keep certificate directories outside the repository.
- For an external IdP, register the exact `https://<host>[:port]/signin-oidc` and logout callbacks, use a confidential client and authorization code with PKCE, and set `OPSPILOT_OIDC_AUTHORITY` and `OPSPILOT_OIDC_CLIENT_ID`. The development realm is a fixture. HTTPS metadata is mandatory outside development.
- Provide `OPSPILOT_SECRET_DIR` with readable files for API UID 1654. Use `sql-connection`, `oidc-client`, `seq-read`, `collector-relay`, `key-ring.pfx` and `key-ring-password`. Keep files owner-readable only, and retain a protected backup of the shared key ring and its encryption certificate. Named volumes are initialized with the image's key-directory permissions. Give each replica the same application discriminator, shared key ring and certificate. Plan key certificate rotations with old decryptors retained or intentionally invalidate sessions.
- Initialize Seq through the loopback management port. Supply the reviewed license acceptance and transient bootstrap password. Create independent Read and Ingest keys and require authenticated ingestion. Set the Ingest key and relay secret in a protected launch environment. The relay must be 64 hex characters. Private Compose telemetry accepts only the explicit internal `seq` and `collector` hostnames over HTTP. Use encrypted private links when traversing hosts.
- Create an empty database on a verified SQL Server 2022 engine at compatibility level 160. Use encrypted connections and validate the SQL Server certificate for staging. The SQL image profile uses Developer edition for validation, and the API must use a separate runtime user. Use the SQL container's local CLI or a trusted maintenance network for bootstrap.

## Package, migrate and start

On a verified checkout, build the immutable revision tag and generate reviewed scripts. The private GitHub run uploads the Linux image and SQL/deployment bundle with checksums. Extract image archives locally with `gzip -dc archive.tar.gz | docker load`. The image label carries the revision. No registry publication or deployment occurs from CI.

```bash
export OPSPILOT_RELEASE="$(git rev-parse HEAD)"
docker compose -f deploy/compose.pilot.yaml config --quiet
docker compose -f deploy/compose.pilot.yaml build api
dotnet tool restore
dotnet build -c Release
dotnet ef migrations script --idempotent --project src/IncidentPrism.Infrastructure --startup-project src/IncidentPrism.Api --configuration Release --no-build -o release/migrations.sql
```

Use a dedicated migration identity during a maintenance window. Identify the exact SQL host and database. Run `deploy/sql/Assert-MigrationTarget.sql` via `sqlcmd -b -d <database> -v Target=<database> -i <script>`, verify a checksum backup, and apply the reviewed idempotent script with `sqlcmd -b -i`. Capture the exit code and sanitized change log. Apply `deploy/sql/runtime-role.sql`, add the pre-provisioned runtime database user to `OpsPilotRuntime`, and verify the app cannot alter schema or delete operational records beyond grant revocation. The application never auto-migrates.

Start the stack with `docker compose -f deploy/compose.pilot.yaml up -d`. Add `--profile sql` before `up` to operate the disposable SQL container. Provision SQL and Seq first when bootstrapping. A private external SQL endpoint must be reachable via a trusted connector network. Check `/health/live` for process liveness and `/health/ready` for dependency readiness. Sign in, grant the first Admin using the existing bootstrap script, verify Operations, and run the scoped incident browser smoke against a disposable fixture before approving a staging rollout.

## Rollback

Keep the prior compatible image and its SHA and retain a pre-upgrade backup. Stopping intake preserves producer failure visibility. For a failed application rollout, select the last compatible image and recreate the API with `--no-build`, then confirm liveness, readiness, OIDC, scoped reads and checkpoints. Plan for operators to sign in again when returning to a release with a different data protection configuration. The additive Milestone 9 migration introduces a hold table. For incompatible schema/data changes, restore into a separate database, verify recovery, explicitly switch the API connection secret, and restart. This can lose writes after the backup point. Preserve the original database for reconciliation. [Disaster recovery](DISASTER_RECOVERY.md)

Pin reviewed image tags and record digests at release approval. CI built the bundled API image as non-root amd64, served React over TLS, verified redirection and security headers, and restarted the API. That smoke disables OIDC sign-in and uses an unavailable SQL target. A separate hosted job ran the integration suite on native SQL Server 2022, and the native local browser stack exercised OIDC, telemetry, detection, knowledge and fixture AI. Integrated Linux OIDC sign-in and prior-image rollback still require a staging exercise. [SQL Server 2022 containers](https://learn.microsoft.com/sql/linux/quickstart-install-connect-docker?view=sql-server-ver16)
