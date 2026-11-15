#requires -Version 7.4
$ErrorActionPreference = 'Stop'
$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$LocalRoot = Join-Path $RepoRoot 'artifacts/windows-local'
$ProfileFile = Join-Path $LocalRoot 'profile.local'
$ApiProject = Join-Path $RepoRoot 'src/IncidentPrism.Api'
$WebProject = Join-Path $RepoRoot 'src/IncidentPrism.Web'
$Db = 'Server=localhost;Database=OpsPilot_Dev;Integrated Security=True;Encrypt=True;TrustServerCertificate=True;Connect Timeout=5'
$Authority = 'http://127.0.0.1:8080/realms/opspilot-dev'
$WebUrl = 'https://localhost:5173'
$ApiUrl = 'http://127.0.0.1:5080'
$NodeVersion = (Get-Content -LiteralPath (Join-Path $WebProject '.node-version') -Raw).Trim()
$NodeHome = Join-Path $LocalRoot "node/node-v$NodeVersion-win-x64"
$TlsRoot = Join-Path $RepoRoot 'artifacts/https'

function Invoke-Checked {
    param([string]$Executable, [string[]]$Arguments)
    & $Executable @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Executable exited with code $LASTEXITCODE." }
}

function Open-LocalLock {
    New-Item -ItemType Directory -Path $LocalRoot -Force | Out-Null
    try {
        [IO.File]::Open((Join-Path $LocalRoot 'stack.lock'), 'OpenOrCreate', 'ReadWrite', 'None')
    } catch [IO.IOException] {
        throw 'Another IncidentPrism local start or stop is in progress.'
    }
}

function Read-LocalProfile {
    if (!(Test-Path -LiteralPath $ProfileFile -PathType Leaf)) {
        throw 'Run setup-local.ps1 with the native tool paths and local credentials first.'
    }
    Get-Content -LiteralPath $ProfileFile -Raw | ConvertFrom-Json -AsHashtable
}

function Unprotect-LocalSecret([string]$Encrypted) {
    [Net.NetworkCredential]::new('', (ConvertTo-SecureString $Encrypted)).Password
}

function Get-CollectorEnvironment($Profile) {
    @{
        OPSPILOT_OTLP_LISTEN = '127.0.0.1:4318'
        OPSPILOT_SEQ_OTLP_URL = 'http://127.0.0.1:5341/ingest/otlp'
        OPSPILOT_COLLECTOR_HEALTH_LISTEN = '127.0.0.1:13133'
        OPSPILOT_COLLECTOR_METRICS_LISTEN = '127.0.0.1'
        OPSPILOT_COLLECTOR_RELAY_TOKEN = Unprotect-LocalSecret $Profile.Relay
        OPSPILOT_SEQ_INGEST_KEY = Unprotect-LocalSecret $Profile.SeqIngest
    }
}

function Test-LocalEndpoint([string]$Url) {
    try {
        (Invoke-WebRequest $Url -TimeoutSec 3 -MaximumRedirection 0 -SkipHttpErrorCheck).StatusCode -eq 200
    } catch { $false }
}

function Wait-LocalEndpoint([string]$Name, [string]$Url, [int]$Seconds = 60) {
    $deadline = [datetime]::UtcNow.AddSeconds($Seconds)
    do {
        if (Test-LocalEndpoint $Url) { return }
        Start-Sleep -Seconds 1
    } while ([datetime]::UtcNow -lt $deadline)
    throw "$Name did not respond at $Url. Check the service logs in $LocalRoot."
}

function Get-OwnedLocalProcess([string]$Name) {
    $file = Join-Path $LocalRoot "$Name.pid.local"
    if (!(Test-Path -LiteralPath $file)) { return }
    $record = Get-Content -LiteralPath $file -Raw | ConvertFrom-Json
    $process = Get-Process -Id $record.Id -ErrorAction SilentlyContinue
    if ($process -and $process.Path -eq $record.Path -and
        [string]$process.StartTime.ToUniversalTime().Ticks -eq $record.StartTicks) {
        $process
    }
}

function Start-LocalProcess {
    param([string]$Name, [int[]]$Ports, [string]$Health, [string]$Executable,
        [string[]]$Arguments, [string]$Directory, [hashtable]$Environment = @{}, [int]$Seconds = 60,
        [switch]$ReuseExternal)
    $owner = Get-OwnedLocalProcess $Name
    if ($owner) {
        Wait-LocalEndpoint $Name $Health $Seconds
        Write-Output "Reusing IncidentPrism $Name (PID $($owner.Id))."
        return
    }
    if ($ReuseExternal -and (Test-LocalEndpoint $Health)) {
        Write-Output "Reusing existing $Name at $Health."
        return
    }
    $busy = @(Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue | Where-Object LocalPort -in $Ports)
    if ($busy) { throw "$Name port $($busy[0].LocalPort) is already used by PID $($busy[0].OwningProcess)." }
    $logs = Join-Path $LocalRoot 'logs'
    New-Item -ItemType Directory -Path $logs -Force | Out-Null
    $run = [datetime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff')
    $argumentText = if ($Name -eq 'keycloak') {
        # The fixed cmd arguments run kc.bat from its own working directory.
        $Arguments -join ' '
    } else { ($Arguments | ForEach-Object { '"' + $_ + '"' }) -join ' ' }
    $executablePath = (Resolve-Path -LiteralPath $Executable).Path
    $start = @{
        FilePath = $executablePath
        ArgumentList = $argumentText
        WorkingDirectory = $Directory
        Environment = $Environment
        WindowStyle = 'Hidden'
        RedirectStandardOutput = Join-Path $logs "$Name-$run.out.log"
        RedirectStandardError = Join-Path $logs "$Name-$run.err.log"
        PassThru = $true
    }
    $process = Start-Process @start
    $record = @{
        Id = $process.Id
        Path = $executablePath
        StartTicks = [string]$process.StartTime.ToUniversalTime().Ticks
    }
    $record | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $LocalRoot "$Name.pid.local")
    Wait-LocalEndpoint $Name $Health $Seconds
    Write-Output "Started $Name (PID $($process.Id))."
}

function Test-LocalDatabase {
    Invoke-Checked sqlcmd @('-S','localhost','-d','OpsPilot_Dev','-E','-C','-b','-Q',
        "SET NOCOUNT ON; IF DB_NAME() <> N'OpsPilot_Dev' THROW 50000, 'Unexpected database.', 1; SELECT DB_NAME() AS DatabaseName, CONVERT(varchar(24),SERVERPROPERTY('ProductVersion')) AS SqlVersion, compatibility_level FROM sys.databases WHERE database_id=DB_ID();")
}

function Initialize-LocalTls {
    & dotnet dev-certs https --check --trust *> $null
    if ($LASTEXITCODE -ne 0) { Invoke-Checked dotnet @('dev-certs','https','--trust') }
    $roots = @(Get-ChildItem Cert:/CurrentUser/Root,Cert:/LocalMachine/Root | Select-Object -ExpandProperty Thumbprint)
    $cert = Join-Path $TlsRoot 'localhost.pem'
    $key = Join-Path $TlsRoot 'localhost.key'
    $hasCert = Test-Path -LiteralPath $cert -PathType Leaf
    $hasKey = Test-Path -LiteralPath $key -PathType Leaf
    if ($hasCert -and $hasKey) {
        $export = [Security.Cryptography.X509Certificates.X509Certificate2]::CreateFromPemFile($cert, $key)
        try {
            if ($export.Thumbprint -in $roots -and $export.NotAfter -gt (Get-Date)) { return }
        } finally { $export.Dispose() }
    }
    if ($hasCert -or $hasKey) {
        throw 'The existing HTTPS pair is incomplete, expired, or untrusted. Back up its files before re-exporting.'
    }
    # Export the exact trusted development certificate, since dev-certs can find a different newer certificate.
    $trusted = Get-ChildItem Cert:/CurrentUser/My | Where-Object {
        $_.Subject -eq 'CN=localhost' -and $_.HasPrivateKey -and $_.Thumbprint -in $roots -and
        $_.NotBefore -le (Get-Date) -and $_.NotAfter -gt (Get-Date) -and
        $_.Extensions.Oid.Value -contains '1.3.6.1.4.1.311.84.1.1'
    } | Sort-Object NotAfter -Descending | Select-Object -First 1
    if (!$trusted) { throw 'No trusted localhost ASP.NET Core certificate with a private key was found.' }
    $privateKey = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($trusted)
    try { $pemKey = $privateKey.ExportPkcs8PrivateKeyPem() } finally { $privateKey.Dispose() }
    New-Item -ItemType Directory -Path $TlsRoot -Force | Out-Null
    [IO.File]::WriteAllText($cert, $trusted.ExportCertificatePem())
    [IO.File]::WriteAllText($key, $pemKey)
}
