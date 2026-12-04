IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=23)
BEGIN
 -- Riesgo de hurto: the manual classification the original kept inside each product of its snapshot.
 -- An annulled product leaves the follow-up list but keeps its last level, note and review date.
 CREATE TABLE dbo.POS365_TheftRisk(
  ProductId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.POS365_Product(ProductId),
  [Level] varchar(12) NOT NULL CHECK([Level] IN ('unclassified','low','medium','high')),
  Note nvarchar(600) NOT NULL,
  ReviewedAt datetime2 NOT NULL,
  Active bit NOT NULL,
  AnnulledAt datetime2 NULL,
  UpdatedAt datetime2 NOT NULL,
  UpdatedBy nvarchar(256) NOT NULL
 );
 -- Every save or annulment, so it is known who classified what and when.
 CREATE TABLE dbo.POS365_TheftRiskHistory(
  HistoryId bigint IDENTITY PRIMARY KEY,
  ProductId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Product(ProductId),
  [Level] varchar(12) NOT NULL,
  Note nvarchar(600) NOT NULL,
  Active bit NOT NULL,
  ChangedAt datetime2 NOT NULL,
  ChangedBy nvarchar(256) NOT NULL
 );
 CREATE INDEX IX_POS365_TheftRiskHistory_Product ON dbo.POS365_TheftRiskHistory(ProductId,ChangedAt);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(23);
END;
COMMIT;
