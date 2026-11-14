[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('Retention','Backup','Verify','Restore')][string] $Operation,
    [Parameter(Mandatory)][string] $Server,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z][A-Za-z0-9_]{0,119}$')][string] $Database,
    [string] $User,
    [switch] $TrustTestCertificate,
    [switch] $Apply,
    [ValidateRange(1,100)][int] $Batch=50,
    [ValidateRange(1,3650)][int] $IncidentDays=365,
    [ValidateRange(1,3650)][int] $AuditDays=365,
    [ValidateRange(1,3650)][int] $AiDays=90,
    [ValidateSet('Full','Differential','Log')][string] $BackupKind='Full',
    [string] $BackupPath,
    [string] $DataPath,
    [string] $LogPath,
    [ValidatePattern('^[A-Za-z0-9_]+$')][string] $LogicalData,
    [ValidatePattern('^[A-Za-z0-9_]+$')][string] $LogicalLog
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
if ($Database -in @('master','model','msdb','tempdb')) { throw 'An explicit OpsPilot database is required.' }
$arguments=@('-S',$Server,'-b','-N','-l','10','-t','300')
if ($TrustTestCertificate) { $arguments+='-C' }
if ($User) {
    if (-not $env:SQLCMDPASSWORD) { throw 'Provide SQLCMDPASSWORD through the secret environment.' }
    $arguments+=@('-U',$User)
} else { $arguments+='-E' }

function Invoke-Sql([string[]] $Command) {
    & sqlcmd @arguments @Command
    if ($LASTEXITCODE -ne 0) { throw "SQL maintenance failed with exit code $LASTEXITCODE." }
}
function SqlPath([string] $Path) {
    if ($Path -notmatch '^(?:[A-Za-z]:[\\/]|/)[A-Za-z0-9_ .:/\\-]+$' -or ($Path -split '[\\/]') -contains '..') {
        throw 'Use an absolute SQL Server-side path in an approved backup or restore directory.'
    }
    "N'" + $Path + "'"
}

if ($Operation -eq 'Retention') {
    Invoke-Sql @('-d',$Database,'-i',(Join-Path $PSScriptRoot 'retention.sql'),'-v',
        "Target=$Database","Batch=$Batch","Apply=$([int]$Apply.IsPresent)",
        "IncidentDays=$IncidentDays","AuditDays=$AuditDays","AiDays=$AiDays")
    return
}
$media=SqlPath $BackupPath
if ($Operation -eq 'Verify') {
    Invoke-Sql @('-d','master','-Q',"RESTORE VERIFYONLY FROM DISK=$media WITH CHECKSUM;")
    return
}
if (-not $Apply) { throw 'Backup and restore require -Apply.' }
if ($Operation -eq 'Backup') {
    $target=if($BackupKind -eq 'Log'){'LOG'}else{'DATABASE'}
    $options=if($BackupKind -eq 'Differential'){'DIFFERENTIAL, CHECKSUM, COMPRESSION, NOINIT'}else{'CHECKSUM, COMPRESSION, NOINIT'}
    Invoke-Sql @('-d','master','-Q',@"
SET NOCOUNT ON;
IF DB_ID(N'$Database') IS NULL THROW 51010,'Backup database does not exist.',1;
IF EXISTS (SELECT 1 FROM sys.dm_os_file_exists($media) WHERE file_exists=1)
    THROW 51011,'Use a new backup filename.',1;
BACKUP $target [$Database] TO DISK=$media WITH $options;
RESTORE VERIFYONLY FROM DISK=$media WITH CHECKSUM;
"@)
    return
}
if ($Database -notmatch '^OpsPilot_(Restore|Test)_[A-Za-z0-9_]+$') { throw 'Restore requires a new OpsPilot_Restore_* or OpsPilot_Test_* target.' }
if (-not $LogicalData -or -not $LogicalLog) { throw 'Supply logical filenames from RESTORE FILELISTONLY.' }
$data=SqlPath $DataPath
$log=SqlPath $LogPath
Invoke-Sql @('-d','master','-Q',@"
SET NOCOUNT ON;
IF DB_ID(N'$Database') IS NOT NULL THROW 51012,'Restore target already exists.',1;
IF EXISTS (SELECT 1 FROM sys.dm_os_file_exists($data) WHERE file_exists=1) OR
   EXISTS (SELECT 1 FROM sys.dm_os_file_exists($log) WHERE file_exists=1)
    THROW 51013,'Restore output files already exist.',1;
RESTORE VERIFYONLY FROM DISK=$media WITH CHECKSUM;
RESTORE DATABASE [$Database] FROM DISK=$media WITH CHECKSUM, RECOVERY,
    MOVE N'$LogicalData' TO $data, MOVE N'$LogicalLog' TO $log;
DBCC CHECKDB ([$Database]) WITH NO_INFOMSGS, ALL_ERRORMSGS;
"@)
