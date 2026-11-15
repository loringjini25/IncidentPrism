# Native Windows IncidentPrism stack

Run the scripts with PowerShell 7.4 or newer from the repository root. They use the SQL Server default instance on localhost with Windows authentication, preserve existing OpsPilot_Dev data and use only loopback listeners. The setup script installs the pinned Node ZIP into the checkout after comparing its SHA-256 with Node's official manifest. The machine-wide PATH and Node installation remain available to other projects.

## First setup

1. Prepare the supported native dependencies using the [registry guide](../../docs/REGISTRY.md#local-identity-provider) and [telemetry guide](../../docs/TELEMETRY.md#local-infrastructure). Start Keycloak and Seq long enough to provision the local client and synthetic users, and separate Seq Read and Ingest keys. The Seq storage path is an existing local directory. Preserve any data it contains.
2. Supply the executable and data paths on first setup. It prompts securely for the OIDC secret and Seq keys. Setups using an existing Collector can supply its relay credential as a SecureString using the RelayToken parameter. New configurations generate a relay token for the API and Collector to share.

```powershell
$paths = @{
    KeycloakHome = '<native Keycloak folder>'
    JavaHome = '<compatible Java folder>'
    SeqExe = '<native Seq.exe>'
    SeqStorage = '<local Seq storage folder>'
    CollectorExe = '<native otelcol-contrib.exe>'
}
./deploy/local/setup-local.ps1 @paths -WithPlaywright
```

Setup restores and builds .NET, installs web dependencies, checks the development database before applying migrations, validates Collector config, and exports the trusted localhost certificate. It keeps the OIDC and telemetry secrets encrypted for the current Windows account in the ignored profile. The database connection is also available through .NET development user secrets. The local profile and certificate files belong to the checkout and should stay on this computer.

On subsequent checkouts or configuration changes, stop the app and run setup again using the saved profile. When replacing an expired or untrusted Vite certificate, stop the app and back up both ignored files in artifacts/https, then rerun setup to export the current trusted pair. The Windows trust prompt may appear for a new development certificate.

## Start, verify, and stop

```powershell
./deploy/local/start-local.ps1
./deploy/local/verify-local.ps1
./deploy/local/verify-local.ps1 -ExpectAdministrator
./deploy/local/stop-local.ps1
```

Open [the authenticated console](https://localhost:5173). On a new database, provision the intended administrator using the reviewed [first-admin workflow](../../docs/REGISTRY.md#local-identity-provider). The registration and Operations pages require sign-in. Start reuses owned processes and healthy dependency services. Stop terminates the recorded local processes after confirming their executable and start time. Dependencies that were already running under another launcher remain available. Logs and the PID records are under the ignored artifacts/windows-local directory.

API liveness checks the running process. Readiness checks SQL, authenticated Seq reads and Collector health. The verifier checks the OIDC authorization redirect and Seq Read credential. With ExpectAdministrator it also checks the local administrative grant and reports persisted detection and fixture execution evidence. Use the administrator Operations view to inspect live worker and queue status.

## Use Visual Studio instead

Run `./deploy/local/prepare-visual-studio.ps1` to release script-owned application ports and start or reuse the dependencies. Open `IncidentPrism.slnx`, choose **IncidentPrism (API + Web)**, and press **F5**. See [Visual Studio setup and switching instructions](../../docs/DEVELOPER_SETUP.md#visual-studio-2026).

## Run the isolated regression

Use stop-local.ps1 -ApplicationOnly to free the API and Vite ports. Keep Keycloak, Seq and Collector available. Follow the [browser fixture guide](../../docs/DEMO.md) to provide the test identities and credentials. Use the portable node.exe under artifacts/windows-local/node on this checkout. With the trusted localhost PEM selected, set OPSPILOT_E2E_TRUST_TLS=yes and set NODE_EXTRA_CA_CERTS to the PEM's absolute path for Playwright's Node HTTP client. The fixture uses its own disposable SQL database. Start the persistent stack again when it exits.
