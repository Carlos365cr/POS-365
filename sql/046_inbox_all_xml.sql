IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=46)
BEGIN
 -- Cargas XML: the name of the receiver is shown next to its cédula, and the Hacienda answers (MensajeHacienda)
 -- found in the mails are kept by key, whether they arrive before or after their invoice.
 ALTER TABLE dbo.POS365_PurchaseInbox ADD ReceiverName nvarchar(250) NULL;
 EXEC(N'UPDATE dbo.POS365_PurchaseInbox SET ReceiverName=TRY_CAST(XmlContent AS xml).value(''(/*/*[local-name()="Receptor"]/*[local-name()="Nombre"])[1]'',''nvarchar(250)'') WHERE ReceiverName IS NULL');
 CREATE TABLE dbo.POS365_PurchaseInboxResponse(
  DocumentKey char(50) NOT NULL PRIMARY KEY,
  Status nvarchar(30) NOT NULL,
  Detail nvarchar(2000) NOT NULL,
  ReceiverId nvarchar(50) NOT NULL,
  XmlContent nvarchar(max) NOT NULL,
  ContentHash binary(32) NOT NULL,
  ReceivedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(46);
END;
COMMIT;
