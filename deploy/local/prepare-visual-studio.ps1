#requires -Version 7.4
[CmdletBinding()]
param()

. (Join-Path $PSScriptRoot 'common.ps1')
$null = Read-LocalProfile
foreach ($path in (Join-Path $NodeHome 'node.exe'), (Join-Path $WebProject 'node_modules/vite/bin/vite.js'),
    (Join-Path $TlsRoot 'localhost.pem'), (Join-Path $TlsRoot 'localhost.key')) {
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw 'Run deploy/local/setup-local.ps1 before starting Visual Studio.' }
}

& (Join-Path $PSScriptRoot 'stop-local.ps1') -ApplicationOnly
$busy = Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
    Where-Object LocalPort -in 5080,5173 | Select-Object -First 1
if ($busy) {
    throw "Port $($busy.LocalPort) belongs to PID $($busy.OwningProcess). Stop its launch session before pressing F5."
}
& (Join-Path $PSScriptRoot 'start-local.ps1') -DependenciesOnly
Write-Output 'Select IncidentPrism (API + Web) in Visual Studio and press F5.'
