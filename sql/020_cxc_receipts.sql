IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=20)
BEGIN
 -- CXC receipts (Recibos): same structure as the original cloud tables. A receipt is numbered
 -- R-0000001..R-9999999, every version is kept in the history, and a retried request with the
 -- same operation id returns the saved answer instead of creating a second receipt.
 CREATE TABLE dbo.POS365_CxcReceipt(
  Seq int NOT NULL PRIMARY KEY CHECK(Seq BETWEEN 1 AND 9999999),
  Id varchar(9) NOT NULL UNIQUE,
  Version int NOT NULL,
  Payload nvarchar(max) NOT NULL,
  LastOperation varchar(36) NOT NULL UNIQUE
 );
 CREATE TABLE dbo.POS365_CxcReceiptHistory(
  Id varchar(9) NOT NULL, Version int NOT NULL, Payload nvarchar(max) NOT NULL,
  PRIMARY KEY(Id,Version)
 );
 CREATE TABLE dbo.POS365_CxcReceiptOperation(
  OperationId varchar(36) NOT NULL PRIMARY KEY,
  Author nvarchar(256) NOT NULL, Request nvarchar(max) NOT NULL, Response nvarchar(max) NOT NULL
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(20);
END;
COMMIT;
