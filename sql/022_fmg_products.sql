IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=22)
BEGIN
 -- FMG: the products whose purchases are reported (the original kept this list in its snapshot).
 CREATE TABLE dbo.POS365_FmgProduct(
  ProductId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.POS365_Product(ProductId),
  AddedAt datetime2 NOT NULL, AddedBy nvarchar(256) NOT NULL
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(22);
END;
COMMIT;
