IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=48)
BEGIN
 -- Artículos › Exclusión: an article with no stock leaves the system. Its full record (every row of
 -- POS365_Product and its tables) is kept here as JSON. Without sales, purchases or other movements its rows
 -- are deleted; with them, the POS365_Product row stays for that history with DeletedAt set, a placeholder
 -- Code and no codes, so every screen leaves it out and its codes can be used again by a new article.
 ALTER TABLE dbo.POS365_Product ADD DeletedAt datetime2 NULL;
 CREATE TABLE dbo.POS365_ProductDeleted(
  DeletionId uniqueidentifier NOT NULL CONSTRAINT PK_POS365_ProductDeleted PRIMARY KEY,
  ProductId uniqueidentifier NOT NULL,
  Code nvarchar(200) NOT NULL,
  Barcode nvarchar(200) NOT NULL,
  Name nvarchar(500) NOT NULL,
  SnapshotJson nvarchar(max) NOT NULL,
  KeptForHistory bit NOT NULL,
  DeletedBy nvarchar(200) NOT NULL,
  DeletedAt datetime2 NOT NULL CONSTRAINT DF_POS365_ProductDeleted_DeletedAt DEFAULT SYSUTCDATETIME()
 );
 CREATE INDEX IX_POS365_ProductDeleted_Product ON dbo.POS365_ProductDeleted(ProductId);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(48);
END;
COMMIT;
