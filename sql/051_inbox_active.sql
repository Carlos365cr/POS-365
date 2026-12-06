IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=51)
BEGIN
 -- Cargas XML · Desactivar / Activar: an inactive XML stays in the list (grey, Estado SQL Inactivo) but is left out of
 -- Productos de los XML and cannot be entered as a purchase until it is activated again. Who and when, for the record.
 ALTER TABLE dbo.POS365_PurchaseInbox ADD IsActive bit NOT NULL CONSTRAINT DF_POS365_PurchaseInbox_IsActive DEFAULT(1),
  ActiveChangedAt datetime2 NULL,ActiveChangedBy nvarchar(256) NULL;
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(51);
END;
COMMIT;
