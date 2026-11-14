#requires -Version 7.4
[CmdletBinding()]
param([switch]$ExpectAdministrator)
. (Join-Path $PSScriptRoot 'common.ps1')

$profile = Read-LocalProfile
Invoke-Checked (Join-Path $NodeHome 'node.exe') @('--version')
Invoke-Checked (Join-Path $NodeHome 'npm.cmd') @('--version')
Push-Location $RepoRoot
try { Invoke-Checked dotnet @('--version') } finally { Pop-Location }
Test-LocalDatabase
Invoke-Checked sqlcmd @('-S','localhost','-d','OpsPilot_Dev','-E','-C','-b','-Q',
    "SET NOCOUNT ON; SELECT MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId; SELECT COUNT(*) AS ActiveAdministrators FROM dbo.UserRoles r JOIN dbo.Users u ON u.UserId=r.UserId WHERE r.RoleId=1 AND u.DisabledUtc IS NULL;")
$metadata = Invoke-RestMethod "$Authority/.well-known/openid-configuration" -TimeoutSec 5
if ($metadata.issuer -ne $Authority) { throw 'Unexpected Keycloak issuer.' }
Write-Output "OIDC issuer $($metadata.issuer)"
foreach ($url in 'http://127.0.0.1:5341/health','http://127.0.0.1:13133/','http://127.0.0.1:8888/metrics',
    "$ApiUrl/health/live","$ApiUrl/health/ready",$WebUrl) {
    if (!(Test-LocalEndpoint $url)) { throw "Health check failed: $url" }
    Write-Output "$url OK"
}
$handler = [Net.Http.HttpClientHandler]::new()
$handler.AllowAutoRedirect = $false
$client = [Net.Http.HttpClient]::new($handler)
$client.Timeout = [TimeSpan]::FromSeconds(5)
try {
    $response = $client.GetAsync("$WebUrl/auth/login").GetAwaiter().GetResult()
    try {
        if ([int]$response.StatusCode -ne 302 -or [string]$response.Headers.Location -notlike "$Authority/protocol/openid-connect/auth*") {
            throw 'OIDC authorization redirect failed.'
        }
    } finally { $response.Dispose() }
} finally { $client.Dispose() }
$seqRead = Unprotect-LocalSecret $profile.SeqRead
Invoke-RestMethod 'http://127.0.0.1:5341/api/events?count=1' -Headers @{ 'X-Seq-ApiKey' = $seqRead } -TimeoutSec 5 | Out-Null
Write-Output 'Seq query credential accepted.'
if ($ExpectAdministrator) {
    Invoke-Checked sqlcmd @('-S','localhost','-d','OpsPilot_Dev','-E','-C','-b','-Q',
        "SET NOCOUNT ON; IF NOT EXISTS (SELECT 1 FROM dbo.UserRoles r JOIN dbo.Users u ON u.UserId=r.UserId WHERE r.RoleId=1 AND u.DisabledUtc IS NULL) THROW 50002, 'No active administrator.', 1; SELECT COUNT(*) AS DetectionCheckpoints, MAX(LastSuccessUtc) AS LastSuccessfulDetectionUtc FROM dbo.DetectionProgress; SELECT Provider, COUNT(*) AS CompletedRuns FROM dbo.AiInvestigationRuns WHERE Status=2 GROUP BY Provider;")
}
Write-Output 'Sign in to Operations to inspect current worker state and scope-specific activity.'
