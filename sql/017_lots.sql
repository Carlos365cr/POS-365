IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=17)
BEGIN
 -- Lotes: each purchase line may carry a lot (entries of the lot), and lot movements (transfer,
 -- adjust, copy) are kept apart; neither changes the general stock, as in the original.
 ALTER TABLE dbo.POS365_PurchaseLine ADD Lot nvarchar(100) NOT NULL CONSTRAINT DF_POS365_PurchaseLine_Lot DEFAULT N'';
 CREATE TABLE dbo.POS365_LotMovement(
  MovementId nvarchar(100) NOT NULL PRIMARY KEY,
  Kind varchar(10) NOT NULL CHECK(Kind IN('transfer','adjust','copy')),
  ProductKey nvarchar(200) NOT NULL, Code nvarchar(200) NOT NULL, Name nvarchar(1000) NOT NULL,
  Warehouse nvarchar(100) NOT NULL, Source nvarchar(100) NOT NULL, Target nvarchar(100) NOT NULL,
  Quantity decimal(28,6) NOT NULL, Reason nvarchar(500) NOT NULL,
  Author nvarchar(256) NOT NULL, CreatedAt datetime2 NOT NULL
 );
 CREATE INDEX IX_POS365_LotMovement_Created ON dbo.POS365_LotMovement(CreatedAt);
 CREATE TABLE dbo.POS365_LotMovementEntry(
  MovementId nvarchar(100) NOT NULL REFERENCES dbo.POS365_LotMovement(MovementId),
  EntryNumber int NOT NULL,
  ProductKey nvarchar(200) NOT NULL, Code nvarchar(200) NOT NULL, Name nvarchar(1000) NOT NULL,
  Warehouse nvarchar(100) NOT NULL, Lot nvarchar(100) NOT NULL, Delta decimal(28,6) NOT NULL,
  PRIMARY KEY(MovementId,EntryNumber)
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(17);
END;
COMMIT;
