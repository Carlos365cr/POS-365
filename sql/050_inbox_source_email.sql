IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=50)
BEGIN
 -- Cargas XML: the mail account each XML came from (manual load or automatic sync), shown in the table.
 -- XML saved before this version have none until they are loaded again from their mail.
 ALTER TABLE dbo.POS365_PurchaseInbox ADD SourceEmail nvarchar(254) NULL;
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(50);
END;
COMMIT;
