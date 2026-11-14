SET NOCOUNT ON;
IF DB_NAME() <> N'$(Target)' OR DB_NAME() IN ('master','model','msdb','tempdb')
    THROW 51000,'Unexpected target database.',1;
IF TRY_CONVERT(int,SERVERPROPERTY('ProductMajorVersion')) <> 16
    THROW 51001,'Deploy to a verified SQL Server 2022 instance.',1;
IF NOT EXISTS (SELECT 1 FROM sys.databases WHERE database_id=DB_ID() AND compatibility_level=160 AND state=0 AND is_read_only=0)
    THROW 51002,'Target must be writable, online and at compatibility level 160.',1;
SELECT DB_NAME() AS Target, CONVERT(varchar(40),SERVERPROPERTY('ProductVersion')) AS EngineVersion;
