#requires -Version 7.4
[CmdletBinding()]
param([switch]$DependenciesOnly)
. (Join-Path $PSScriptRoot 'common.ps1')

$lock = Open-LocalLock
try {
    $profile = Read-LocalProfile
    Test-LocalDatabase
    $keycloak = @{
        Name = 'keycloak'; Ports = 8080; Health = "$Authority/.well-known/openid-configuration"
        Executable = $env:ComSpec; Directory = Join-Path $profile.KeycloakHome 'bin'
        Arguments = @('/d','/c','kc.bat','start-dev','--http-host=127.0.0.1','--import-realm')
        Environment = @{ JAVA_HOME = $profile.JavaHome }; Seconds = 110; ReuseExternal = $true
    }
    Start-LocalProcess @keycloak
    $seq = @{
        Name = 'seq'; Ports = 5341; Health = 'http://127.0.0.1:5341/health'; Executable = $profile.SeqExe
        Directory = Split-Path -Parent $profile.SeqExe; Arguments = @('run','--nologo',"--storage=$($profile.SeqStorage)")
        ReuseExternal = $true
    }
    Start-LocalProcess @seq
    $collector = Get-CollectorEnvironment $profile
    $collectorConfig = Join-Path $RepoRoot 'deploy/otel/collector.yaml'
    $otel = @{
        Name = 'collector'; Ports = 4318,13133,8888; Health = 'http://127.0.0.1:13133/'
        Executable = $profile.CollectorExe; Directory = $RepoRoot; Arguments = @("--config=$collectorConfig")
        Environment = $collector; ReuseExternal = $true
    }
    Start-LocalProcess @otel
    if ($DependenciesOnly) { return }

    $apiAssembly = Join-Path $ApiProject 'bin/Release/net10.0/IncidentPrism.Api.dll'
    $nodeExe = Join-Path $NodeHome 'node.exe'
    $vite = Join-Path $WebProject 'node_modules/vite/bin/vite.js'
    $cert = Join-Path $TlsRoot 'localhost.pem'
    $key = Join-Path $TlsRoot 'localhost.key'
    foreach ($file in $apiAssembly, $nodeExe, $vite, $cert, $key) {
        if (!(Test-Path -LiteralPath $file -PathType Leaf)) { throw "Required file missing: $file. Run setup-local.ps1." }
    }
    $apiEnvironment = @{
        ASPNETCORE_ENVIRONMENT = 'Development'
        DOTNET_ENVIRONMENT = 'Development'
        ConnectionStrings__OpsPilot = $Db
        ConnectionStrings__OpsPilotFile = ''
        Authentication__Oidc__Enabled = 'true'
        Authentication__Oidc__Authority = $Authority
        Authentication__Oidc__ClientId = 'opspilot-web'
        Authentication__Oidc__ClientSecret = Unprotect-LocalSecret $profile.OidcClientSecret
        Telemetry__Seq__Url = 'http://127.0.0.1:5341'
        Telemetry__Seq__ReadKey = Unprotect-LocalSecret $profile.SeqRead
        Telemetry__Collector__Url = 'http://127.0.0.1:4318'
        Telemetry__Collector__Token = $collector.OPSPILOT_COLLECTOR_RELAY_TOKEN
        Operations__Enabled = 'true'
        Operations__CollectorHealth = 'http://127.0.0.1:13133/'
        Operations__CollectorMetrics = 'http://127.0.0.1:8888/metrics'
        Detection__Enabled = 'true'
        Analysis__Enabled = 'true'
        Analysis__Provider = 'fixture'
        Analysis__AllowBillableCalls = 'false'
    }
    $api = @{
        Name = 'api'; Ports = 5080; Health = "$ApiUrl/health/live"; Executable = (Get-Command dotnet).Source
        Directory = $ApiProject; Arguments = @($apiAssembly,'--urls',$ApiUrl); Environment = $apiEnvironment
    }
    Start-LocalProcess @api
    $web = @{
        Name = 'web'; Ports = 5173; Health = $WebUrl; Executable = $nodeExe; Directory = $WebProject
        Arguments = @($vite,'--strictPort'); Environment = @{ OPSPILOT_VITE_TLS_CERT = $cert; OPSPILOT_VITE_TLS_KEY = $key }
    }
    Start-LocalProcess @web
    Wait-LocalEndpoint 'IncidentPrism readiness' "$ApiUrl/health/ready"
    Write-Output "IncidentPrism is ready at $WebUrl"
} finally { $lock.Dispose() }
