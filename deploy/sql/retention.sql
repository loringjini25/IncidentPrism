-- Invoke through Invoke-Maintenance.ps1 with an explicit target and Sqlcmd parameters.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET LOCK_TIMEOUT 5000;
IF DB_NAME() <> N'$(Target)' OR DB_NAME() IN (N'master',N'model',N'msdb',N'tempdb')
    THROW 51000, 'Unexpected OpsPilot database.', 1;
DECLARE @now datetime2 = SYSUTCDATETIME(), @batch int = $(Batch), @execute bit = $(Apply);
DECLARE @resolved datetime2 = DATEADD(day,-$(IncidentDays),@now);
DECLARE @audit datetime2 = DATEADD(day,-$(AuditDays),@now);
DECLARE @ai datetimeoffset = TODATETIMEOFFSET(DATEADD(day,-$(AiDays),@now),'+00:00');
IF @batch NOT BETWEEN 1 AND 100 OR $(IncidentDays) NOT BETWEEN 1 AND 3650 OR
   $(AuditDays) NOT BETWEEN 1 AND 3650 OR $(AiDays) NOT BETWEEN 1 AND 3650
    THROW 51001, 'Invalid retention bounds.', 1;

DECLARE @runs table (Id bigint PRIMARY KEY);
DECLARE @incidents table (Id bigint PRIMARY KEY);
DECLARE @audits table (Id bigint PRIMARY KEY);
BEGIN TRY
    SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
    BEGIN TRANSACTION;
    DECLARE @result int;
    EXEC @result=sp_getapplock @Resource='OpsPilot.Retention', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=0;
    IF @result<0 THROW 51002, 'Another retention batch is active.', 1;
    -- Coordinate with the application queue while selecting and removing terminal records.
    EXEC @result=sp_getapplock @Resource='OpsPilot.Analysis.Queue', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=3000;
    IF @result<0 THROW 51003, 'Analysis queue is busy.', 1;
    INSERT @runs SELECT TOP (@batch) r.Id FROM dbo.AiInvestigationRuns r
        WHERE r.Status IN (2,3,4) AND r.FinishedUtc < @ai
        AND NOT EXISTS (SELECT 1 FROM dbo.RetentionHolds h WHERE h.IncidentId=r.IncidentId)
        ORDER BY r.FinishedUtc,r.Id;
    INSERT @incidents SELECT TOP (@batch) i.Id FROM dbo.Incidents i
        WHERE i.Status=3 AND i.ResolvedUtc < @resolved
        AND NOT EXISTS (SELECT 1 FROM dbo.RetentionHolds h WHERE h.IncidentId=i.Id)
        AND NOT EXISTS (SELECT 1 FROM dbo.KnowledgeDocuments d WHERE d.IncidentId=i.Id)
        AND NOT EXISTS (SELECT 1 FROM dbo.AiInvestigationRuns r WHERE r.IncidentId=i.Id)
        AND NOT EXISTS (SELECT 1 FROM dbo.AiRunEvidence e WHERE e.HistoricalIncidentId=i.Id)
        -- Protect same-scope historical candidates while a diagnostic job is active.
        AND NOT EXISTS (SELECT 1 FROM dbo.AiInvestigationRuns r JOIN dbo.Incidents currentIncident ON currentIncident.Id=r.IncidentId
            WHERE currentIncident.ScopeId=i.ScopeId AND r.Status IN (0,1))
        ORDER BY i.ResolvedUtc,i.Id;
    INSERT @audits SELECT TOP (@batch) a.AuditId FROM dbo.AuditRecords a
        WHERE a.OccurredUtc < @audit AND NOT EXISTS (
            SELECT 1 FROM dbo.RetentionHolds h WHERE (a.ResourceType='Incident' AND a.ResourceId=h.IncidentId) OR
                (a.ResourceType='AiInvestigationRun' AND EXISTS (
                    SELECT 1 FROM dbo.AiInvestigationRuns r WHERE r.IncidentId=h.IncidentId AND r.Id=a.ResourceId)))
        ORDER BY a.OccurredUtc,a.AuditId;
    IF @execute=1
    BEGIN
        DELETE e FROM dbo.AiRunEvidence e JOIN @runs r ON r.Id=e.RunId;
        DELETE t FROM dbo.InvestigationToolCalls t JOIN @runs r ON r.Id=t.RunId;
        DELETE r FROM dbo.AiInvestigationRuns r JOIN @runs x ON x.Id=r.Id;
        DELETE r FROM dbo.IncidentEvidenceReferences r JOIN @incidents i ON i.Id=r.IncidentId;
        DELETE h FROM dbo.IncidentStatusHistory h JOIN dbo.IncidentEvents e ON e.Id=h.IncidentEventId JOIN @incidents i ON i.Id=e.IncidentId;
        DELETE e FROM dbo.IncidentEvents e JOIN @incidents i ON i.Id=e.IncidentId;
        DELETE r FROM dbo.Incidents r JOIN @incidents i ON i.Id=r.Id;
        DELETE a FROM dbo.AuditRecords a JOIN @audits i ON i.Id=a.AuditId;
        INSERT dbo.AuditRecords ([Action],ResourceType,ResourceId,Outcome,OccurredUtc)
        VALUES ('RetentionCompleted','Retention',0,'Succeeded',@now);
    END;
    COMMIT;
    SELECT @execute AS Applied, (SELECT COUNT(*) FROM @runs) AS Runs,
        (SELECT COUNT(*) FROM @incidents) AS Incidents, (SELECT COUNT(*) FROM @audits) AS AuditRecords;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT>0 ROLLBACK;
    IF @execute=1 AND ERROR_NUMBER() NOT IN (51002,51003)
        INSERT dbo.AuditRecords ([Action],ResourceType,ResourceId,Outcome,OccurredUtc)
        VALUES ('RetentionFailed','Retention',0,'Failed',SYSUTCDATETIME());
    THROW;
END CATCH;
