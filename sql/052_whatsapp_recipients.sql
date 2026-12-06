IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=52)
BEGIN
 -- Envío por WhatsApp: who receives each document type. JSON {kind:{to:"contact"|"admin"|"both",phones:"8888-8888; ..."}}.
 -- contact = Celular of the client or supplier in Contactos; admin = the mobiles of administración written for that type.
 -- NULL or a missing type uses the default: client documents to the contact, internal ones to administración.
 ALTER TABLE dbo.POS365_WhatsappSetting ADD Recipients nvarchar(max) NULL;
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(52);
END;
COMMIT;
