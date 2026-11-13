-- Run in SSMS against the verified, migrated OpsPilot database as a deployment operator.
-- Copy the exact issuer and subject from the trusted IdP after the intended user signs in.
SET XACT_ABORT ON;
DECLARE @Issuer nvarchar(256) = N'';
DECLARE @Subject nvarchar(256) = N'';
IF @Issuer = N'' OR @Subject = N''
    THROW 50001, 'Provide the verified issuer and subject.', 1;

BEGIN TRANSACTION;
DECLARE @UserId bigint = (
    SELECT UserId FROM dbo.Users WITH (UPDLOCK, HOLDLOCK)
    WHERE Issuer = @Issuer AND Subject = @Subject AND DisabledUtc IS NULL
);
IF @UserId IS NULL
    THROW 50002, 'The verified identity has not signed in or is disabled.', 1;

IF EXISTS (SELECT 1 FROM dbo.UserRoles WITH (UPDLOCK, HOLDLOCK) WHERE RoleId = 1)
    THROW 50003, 'An administrator already exists. Use the approved operator process.', 1;

INSERT INTO dbo.UserRoles (UserId, RoleId) VALUES (@UserId, 1);
INSERT INTO dbo.AuditRecords (Action, ResourceType, ResourceId, RoleId, Outcome, OccurredUtc)
VALUES ('FirstAdminGrantedByOperator', 'User', @UserId, 1, 'Succeeded', SYSUTCDATETIME());
COMMIT TRANSACTION;
