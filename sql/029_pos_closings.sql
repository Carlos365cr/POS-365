IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=29)
BEGIN
 -- Cierre de cajas: each closing of a day's POS sales and returns for one user (and a warehouse and box or
 -- all of them), with the cash count. Payload keeps the request, the closed documents, the totals, the
 -- expected cash and the difference, as the original report reads them. Each sale or return can belong to
 -- one closing only (primary key of the items table).
 CREATE TABLE dbo.POS365_PosClosing(
  ClosingId uniqueidentifier NOT NULL PRIMARY KEY,
  Day date NOT NULL,
  UserKey nvarchar(256) NOT NULL,
  Warehouse nvarchar(200) NOT NULL,
  Box nvarchar(20) NOT NULL,
  Author nvarchar(256) NOT NULL,
  CreatedAt datetime2 NOT NULL,
  Payload nvarchar(max) NOT NULL
 );
 CREATE INDEX IX_POS365_PosClosing_Created ON dbo.POS365_PosClosing(CreatedAt);
 CREATE TABLE dbo.POS365_PosClosingItem(
  Kind varchar(6) NOT NULL CHECK(Kind IN('sale','return')),
  RecordId uniqueidentifier NOT NULL,
  ClosingId uniqueidentifier NOT NULL REFERENCES dbo.POS365_PosClosing(ClosingId),
  PRIMARY KEY(Kind,RecordId)
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(29);
END;
COMMIT;
