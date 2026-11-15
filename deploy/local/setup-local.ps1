#requires -Version 7.4
[CmdletBinding()]
param(
    [string]$KeycloakHome, [string]$JavaHome, [string]$SeqExe, [string]$SeqStorage, [string]$CollectorExe,
    [securestring]$OidcClientSecret, [securestring]$SeqReadKey, [securestring]$SeqIngestKey, [securestring]$RelayToken,
    [switch]$WithPlaywright
)
. (Join-Path $PSScriptRoot 'common.ps1')

function Install-ProjectNode {
    $node = Join-Path $NodeHome 'node.exe'
    if (Test-Path -LiteralPath $node -PathType Leaf) {
        if ((& $node --version) -ne "v$NodeVersion") { throw 'Project Node executable does not match the version pin.' }
        return
    }
    if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -ne 'X64') {
        throw 'This setup script uses the pinned Windows x64 Node package.'
    }
    $folder = Split-Path -Parent $NodeHome
    New-Item -ItemType Directory -Path $folder -Force | Out-Null
    $file = "node-v$NodeVersion-win-x64.zip"
    $release = "https://nodejs.org/dist/v$NodeVersion"
    $manifest = (Invoke-WebRequest "$release/SHASUMS256.txt" -TimeoutSec 45).Content
    $record = @($manifest -split '\r?\n' | Where-Object { $_ -match ('^[a-f0-9]{64}\s+'+[regex]::Escape($file)+'$') })
    if ($record.Count -ne 1) { throw 'Pinned Node package is missing from the official checksum manifest.' }
    $zip = Join-Path $folder $file
    Invoke-WebRequest "$release/$file" -OutFile $zip -TimeoutSec 120
    if ((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne ($record[0] -split '\s+')[0]) {
        throw 'Node archive failed its SHA-256 check.'
    }
    Expand-Archive -LiteralPath $zip -DestinationPath $folder
    if ((& $node --version) -ne "v$NodeVersion") { throw 'Installed Node does not match the version pin.' }
    Write-Output "Verified and installed Node v$NodeVersion for this checkout."
}

$lock = Open-LocalLock
try {
    if (Get-OwnedLocalProcess api) { throw 'Stop the IncidentPrism app with stop-local.ps1 -ApplicationOnly before setup.' }
    $updateProfile = $KeycloakHome -or $JavaHome -or $SeqExe -or $SeqStorage -or $CollectorExe
    if ($updateProfile) {
        foreach ($path in $KeycloakHome,$JavaHome,$SeqExe,$SeqStorage,$CollectorExe) {
            if (!$path -or !(Test-Path -LiteralPath $path)) { throw 'Supply all five existing dependency paths for local setup.' }
        }
        $profile = @{
            KeycloakHome = (Resolve-Path -LiteralPath $KeycloakHome).Path
            JavaHome = (Resolve-Path -LiteralPath $JavaHome).Path
            SeqExe = (Resolve-Path -LiteralPath $SeqExe).Path
            SeqStorage = (Resolve-Path -LiteralPath $SeqStorage).Path
            CollectorExe = (Resolve-Path -LiteralPath $CollectorExe).Path
        }
        foreach ($path in (Join-Path $profile.KeycloakHome 'bin/kc.bat'),(Join-Path $profile.JavaHome 'bin/java.exe'),
            $profile.SeqExe,$profile.CollectorExe) {
            if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Native dependency executable is missing: $path" }
        }
        if (!$OidcClientSecret) { $OidcClientSecret = Read-Host 'Local OIDC client secret' -AsSecureString }
        if (!$SeqReadKey) { $SeqReadKey = Read-Host 'Seq Read key' -AsSecureString }
        if (!$SeqIngestKey) { $SeqIngestKey = Read-Host 'Seq Ingest key' -AsSecureString }
        if (!$RelayToken) {
            $RelayToken = ConvertTo-SecureString ([Convert]::ToHexString([Security.Cryptography.RandomNumberGenerator]::GetBytes(32))) -AsPlainText -Force
        }
        foreach ($secret in $OidcClientSecret,$SeqReadKey,$SeqIngestKey,$RelayToken) {
            if (!$secret.Length) { throw 'Setup requires nonempty local credentials.' }
        }
        $profile.OidcClientSecret = ConvertFrom-SecureString $OidcClientSecret
        $profile.SeqRead = ConvertFrom-SecureString $SeqReadKey
        $profile.SeqIngest = ConvertFrom-SecureString $SeqIngestKey
        $profile.Relay = ConvertFrom-SecureString $RelayToken
        $import = Join-Path $profile.KeycloakHome 'data/import'
        New-Item -ItemType Directory -Path $import -Force | Out-Null
        $realm = Join-Path $import 'opspilot-dev-realm.json'
        if (!(Test-Path -LiteralPath $realm)) {
            Copy-Item -LiteralPath (Join-Path $RepoRoot 'deploy/identity/opspilot-dev-realm.json') -Destination $realm
        }
    } else { $profile = Read-LocalProfile }

    Install-ProjectNode
    Invoke-Checked (Join-Path $NodeHome 'node.exe') @('--version')
    $npm = Join-Path $NodeHome 'npm.cmd'
    Invoke-Checked $npm @('--version')
    $previousPath = $env:Path
    $env:Path = $NodeHome+';'+$env:Path
    Push-Location $WebProject
    try {
        Invoke-Checked $npm @('ci')
        if ($WithPlaywright) { Invoke-Checked $npm @('install','--no-save','--package-lock=false','playwright@1.65.0') }
    } finally { Pop-Location; $env:Path = $previousPath }

    Push-Location $RepoRoot
    $previousConnection = $env:ConnectionStrings__OpsPilot
    $previousEnvironment = $env:ASPNETCORE_ENVIRONMENT
    $env:ConnectionStrings__OpsPilot = $Db
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    try {
        Invoke-Checked dotnet @('--version')
        Invoke-Checked dotnet @('restore')
        Invoke-Checked dotnet @('build','-c','Release')
        Invoke-Checked dotnet @('tool','restore')
        Invoke-Checked sqlcmd @('-S','localhost','-d','master','-E','-C','-b','-Q',
            "IF DB_ID(N'OpsPilot_Dev') IS NULL CREATE DATABASE [OpsPilot_Dev];")
        Invoke-Checked sqlcmd @('-S','localhost','-d','OpsPilot_Dev','-E','-C','-b','-Q',
            "IF DB_NAME() <> N'OpsPilot_Dev' THROW 50000, 'Unexpected database.', 1; IF OBJECT_ID(N'dbo.__EFMigrationsHistory') IS NULL AND EXISTS (SELECT 1 FROM sys.tables) THROW 50001, 'Existing tables without IncidentPrism migration history. Inspect this database before applying migrations.', 1; ALTER DATABASE [OpsPilot_Dev] SET COMPATIBILITY_LEVEL=160;")
        $ef = @('--project','src/IncidentPrism.Infrastructure','--startup-project','src/IncidentPrism.Api','--configuration','Release','--no-build')
        Invoke-Checked dotnet (@('ef','database','update','--connection',$Db)+$ef)
        Invoke-Checked dotnet (@('ef','migrations','has-pending-model-changes')+$ef)
        Invoke-Checked dotnet @('user-secrets','set','ConnectionStrings:OpsPilot',$Db,'--project',$ApiProject)

        Initialize-LocalTls
    } finally {
        $env:ConnectionStrings__OpsPilot = $previousConnection
        $env:ASPNETCORE_ENVIRONMENT = $previousEnvironment
        Pop-Location
    }

    Invoke-Checked (Join-Path $profile.JavaHome 'bin/java.exe') @('-version')
    Invoke-Checked $profile.CollectorExe @('--version')
    $collectorEnvironment = Get-CollectorEnvironment $profile
    $previousCollectorEnvironment = @{}
    try {
        foreach ($name in $collectorEnvironment.Keys) {
            $previousCollectorEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
            [Environment]::SetEnvironmentVariable($name, $collectorEnvironment[$name])
        }
        Invoke-Checked $profile.CollectorExe @('validate',"--config=$(Join-Path $RepoRoot 'deploy/otel/collector.yaml')")
    } finally {
        foreach ($name in $previousCollectorEnvironment.Keys) {
            [Environment]::SetEnvironmentVariable($name, $previousCollectorEnvironment[$name])
        }
    }
    if ($updateProfile) { $profile | ConvertTo-Json | Set-Content -LiteralPath $ProfileFile }
    Write-Output 'Setup complete. Run deploy/local/start-local.ps1 to start the configured stack.'
} finally { $lock.Dispose() }
