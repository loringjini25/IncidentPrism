# Authentication and registry management

## Local identity provider

Use the pinned Keycloak development realm on loopback. With Docker, run the following from the repository root. Set a private bootstrap password in the current shell, or enter one using `Read-Host -MaskInput`.

```powershell
$env:KC_BOOTSTRAP_ADMIN_USERNAME = 'local-operator'
$env:KC_BOOTSTRAP_ADMIN_PASSWORD = Read-Host 'Keycloak bootstrap password' -MaskInput
$realm = (Resolve-Path deploy/identity/opspilot-dev-realm.json).Path
docker run --rm --name opspilot-idp -p 127.0.0.1:8080:8080 -e KC_BOOTSTRAP_ADMIN_USERNAME -e KC_BOOTSTRAP_ADMIN_PASSWORD --mount "type=bind,source=$realm,target=/opt/keycloak/data/import/opspilot-dev-realm.json,readonly" quay.io/keycloak/keycloak:26.8.2 start-dev --import-realm
```

Alternatively, extract the Keycloak 26.8.2 distribution, use a compatible Java runtime, place the realm JSON in its `data/import` directory, and run `bin\kc.bat start-dev --http-host=127.0.0.1 --import-realm`. Use a hostname consistent with the configured authority. The development setup here uses `127.0.0.1` for Keycloak and `localhost` for the browser console. [Keycloak local setup](https://www.keycloak.org/getting-started/getting-started-docker)

Open the Keycloak admin console at `http://127.0.0.1:8080`. In the `opspilot-dev` realm, create the intended administrator and another test user, populate their names and email, and set their local credentials in Keycloak. Obtain the `opspilot-web` confidential client's secret from its Credentials tab. The imported client enables authorization code with S256 PKCE and restricts both callback addresses to the local HTTPS console.

In the API terminal, configure the migrated development database as in the README and set the OIDC settings. User secrets are another option for Development.

```powershell
$env:Authentication__Oidc__Enabled = 'true'
$env:Authentication__Oidc__Authority = 'http://127.0.0.1:8080/realms/opspilot-dev'
$env:Authentication__Oidc__ClientId = 'opspilot-web'
$env:Authentication__Oidc__ClientSecret = Read-Host 'OIDC client secret' -MaskInput
dotnet run --project src/IncidentPrism.Api --launch-profile IncidentPrism.Api
```

In the frontend terminal, use the localhost development certificate. Keep the exported private key in the ignored `artifacts` directory.

```powershell
dotnet dev-certs https --trust
New-Item -ItemType Directory -Force artifacts/https | Out-Null
$tls = (Resolve-Path artifacts/https).Path
dotnet dev-certs https --export-path (Join-Path $tls 'localhost.pem') --format PEM --no-password
$env:OPSPILOT_VITE_TLS_CERT = Join-Path $tls 'localhost.pem'
$env:OPSPILOT_VITE_TLS_KEY = Join-Path $tls 'localhost.key'
Set-Location src/IncidentPrism.Web
npm ci
npm run dev
```

Open [the authenticated console](https://localhost:5173). Sign in once as the intended administrator. A successful OIDC callback provisions an identity with no grants. A deployment operator then runs [the first-admin script](../deploy/identity/grant-first-admin.sql) against the verified IncidentPrism database, using the exact issuer and subject from the IdP. The script grants Admin only if the role has no members and records the target and outcome in the same transaction. Refresh the browser. Other users must sign in before an Admin can assign them Viewer or Responder on an application-environment pair.

## Permissions and sessions

- Admin manages applications, environments, associations, and grants across the deployment. The HTTP API cannot grant Admin. A deployment operator manages this role outside the browser.
- Viewer and Responder have the same read-only registry permissions in this milestone. Each grant covers one application-environment pair. Application lists, details, and environment lists use SQL grant filters. Out-of-scope details return 404. Archival hides the application from scoped readers and preserves historical associations and grants.
- The server resolves the validated issuer and subject against SQL on each request and ignores provider roles. Unknown or disabled identities cannot use the registry. Revocation takes effect on subsequent requests, including existing sessions.
- ASP.NET Core owns the confidential OIDC client, protocol validation, and cookie session. The cookie is Secure, HTTP-only, SameSite=Lax and expires within an hour. The browser sends a request-specific antiforgery token for unsafe methods, including logout. No provider tokens are saved in the session. Logout clears the local session and requests provider logout using the client ID. Some providers require an ID-token hint or ask for confirmation, so verify provider-specific logout before deployment.
- When OIDC is disabled, sign-in is unavailable and registry routes stay protected. In a deployment, enable OIDC with an HTTPS authority, use HTTPS for the browser origin, provision Data Protection keys for the deployment topology, and restrict database credentials by role. For TLS termination at a reverse proxy, set `Hosting__TrustedProxy` to the immediate proxy IP and have it overwrite `X-Forwarded-Proto` and enforce the public host. The app accepts forwarded scheme only from that proxy. Use a dedicated browser origin for the console.

## HTTP API

All registry endpoints require a known, enabled identity. Mutations require Admin and an antiforgery token. Identifiers in create requests use normalized slugs or codes. Updates accept only `displayName`.

| Method and route | Access and response |
| --- | --- |
| GET /auth/session | Public session status and, when signed in, the current display name, permissions and CSRF request token |
| GET /auth/login | Starts OIDC sign-in over HTTPS |
| POST /auth/logout | Clears the session and initiates provider sign-out. Accepts the antiforgery token as a form field or header |
| GET /api/applications | 200 with visible applications |
| GET /api/applications/{id} | 200 with application details and visible environment associations |
| POST /api/applications | Admin. Body `slug`, `displayName`. 201 |
| PUT /api/applications/{id} | Admin. Body `displayName`. 204 |
| POST /api/applications/{id}/archive | Admin. 204, including repeat requests |
| GET /api/environments | 200 with visible environments |
| POST /api/environments | Admin. Body `code`, `displayName`. 201 |
| PUT /api/environments/{id} | Admin. Body `displayName`. 204 |
| POST /api/applications/{id}/environments | Admin. Body `environmentId`. 201 |
| GET /api/access/users | Admin. Lists enabled, known identities by local ID and display name |
| GET /api/scopes/{scopeId}/grants | Admin. Lists grants for one application-environment association |
| POST /api/scopes/{scopeId}/grants | Admin. Body `userId`, `roleId` (2 Viewer or 3 Responder). 204 |
| DELETE /api/scopes/{scopeId}/grants/{userId}/{roleId} | Admin. Revokes the specified grant. 204 |

API callers receive 401 for missing sessions, 403 for insufficient privileges, 404 for missing or invisible resources, and 409 for conflicts such as duplicates. Browser mutations pass `X-CSRF-TOKEN` from the session response. Audit rows capture successful security-sensitive changes and have no editing API.

Use the [telemetry guide](TELEMETRY.md) for the monitored service registration and scoped query endpoints.
