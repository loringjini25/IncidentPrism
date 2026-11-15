-- Run as the database owner on the explicit target after migration.
-- Add an independently provisioned runtime database user to this role.
IF DB_NAME() IN ('master','model','msdb','tempdb') THROW 51000,'Select the OpsPilot database.',1;
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name=N'OpsPilotRuntime')
    CREATE ROLE OpsPilotRuntime;
DECLARE @tables table (Name sysname, CanDelete bit);
INSERT @tables VALUES
 ('Applications',0),('Environments',0),('ApplicationEnvironments',0),('Users',0),
 ('UserRoles',0),('ApplicationAccessGrants',1),('ServiceRegistrations',0),
 ('Incidents',0),('IncidentEvents',0),('IncidentStatusHistory',0),('IncidentEvidenceReferences',0),
 ('DetectionProgress',0),('DetectionRuleOverrides',0),('AiInvestigationRuns',0),('AiRunEvidence',0),
 ('InvestigationToolCalls',0),('KnowledgeDocuments',0),('DocumentVersions',0),('DocumentChunks',0),
 ('KnowledgeEmbeddings',0),('KnowledgeIndexes',0),('SqlLogSources',0),('ProcessedSqlLogs',0);
DECLARE @name sysname, @delete bit;
DECLARE permissions CURSOR LOCAL FAST_FORWARD FOR SELECT Name,CanDelete FROM @tables;
OPEN permissions;
FETCH NEXT FROM permissions INTO @name,@delete;
WHILE @@FETCH_STATUS=0
BEGIN
    IF OBJECT_ID(N'dbo.'+@name,'U') IS NULL THROW 51001,'Expected runtime table is missing.',1;
    DECLARE @grant nvarchar(512)=N'GRANT SELECT, INSERT, UPDATE' +
        CASE WHEN @delete=1 THEN N', DELETE' ELSE N'' END + N' ON dbo.'+QUOTENAME(@name)+N' TO OpsPilotRuntime;';
    EXEC sp_executesql @grant;
    FETCH NEXT FROM permissions INTO @name,@delete;
END;
CLOSE permissions;
DEALLOCATE permissions;
GRANT SELECT ON dbo.Roles TO OpsPilotRuntime;
GRANT SELECT, INSERT ON dbo.AuditRecords TO OpsPilotRuntime;
