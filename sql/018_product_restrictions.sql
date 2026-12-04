IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=18)
BEGIN
 -- Productos restringidos: products an internal client (Contactos) may not buy, with history.
 -- Same structure as the original cloud tables: a revision per client, the current state,
 -- the history and the operations (a retried save with the same operation id applies once).
 CREATE TABLE dbo.POS365_RestrictionHead(
  Client nvarchar(200) NOT NULL PRIMARY KEY,
  Revision nvarchar(36) NOT NULL
 );
 CREATE TABLE dbo.POS365_ProductRestriction(
  Client nvarchar(200) NOT NULL, Product nvarchar(200) NOT NULL,
  Blocked bit NOT NULL, Code nvarchar(200) NOT NULL, Name nvarchar(1000) NOT NULL,
  Changed datetime2 NOT NULL, Author nvarchar(256) NOT NULL,
  PRIMARY KEY(Client,Product)
 );
 CREATE TABLE dbo.POS365_ProductRestrictionHistory(
  HistoryId int IDENTITY(1,1) NOT NULL PRIMARY KEY,
  Operation nvarchar(36) NOT NULL, Client nvarchar(200) NOT NULL, Product nvarchar(200) NOT NULL,
  Code nvarchar(200) NOT NULL, Name nvarchar(1000) NOT NULL, Blocked bit NOT NULL,
  Changed datetime2 NOT NULL, Author nvarchar(256) NOT NULL
 );
 CREATE INDEX IX_POS365_ProductRestrictionHistory_Client ON dbo.POS365_ProductRestrictionHistory(Client,HistoryId);
 CREATE TABLE dbo.POS365_RestrictionOperation(
  OperationId nvarchar(36) NOT NULL PRIMARY KEY,
  Client nvarchar(200) NOT NULL, Request nvarchar(max) NOT NULL, Author nvarchar(256) NOT NULL
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(18);
END;
COMMIT;
