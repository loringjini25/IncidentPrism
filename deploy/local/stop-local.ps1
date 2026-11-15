#requires -Version 7.4
[CmdletBinding()]
param([switch]$ApplicationOnly)
. (Join-Path $PSScriptRoot 'common.ps1')

$lock = Open-LocalLock
try {
    $order = @('web','api')
    if (!$ApplicationOnly) { $order += @('collector','seq','keycloak') }
    foreach ($name in $order) {
        $process = Get-OwnedLocalProcess $name
        if ($process) {
            # Keycloak starts Java under the owned cmd wrapper. Stop only that verified process tree.
            if ($name -eq 'keycloak') {
                Invoke-Checked taskkill.exe @('/PID', [string]$process.Id, '/T', '/F')
            } else {
                Stop-Process -InputObject $process
            }
            Wait-Process -InputObject $process -Timeout 15 -ErrorAction SilentlyContinue
            Write-Output "Stopped IncidentPrism $name (PID $($process.Id))."
        }
        $file = Join-Path $LocalRoot "$name.pid.local"
        if (Test-Path -LiteralPath $file -PathType Leaf) { Remove-Item -LiteralPath $file }
    }
} finally { $lock.Dispose() }
