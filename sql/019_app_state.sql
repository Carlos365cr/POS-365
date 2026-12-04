IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=19)
BEGIN
 -- Screen settings that the original kept inside its cloud snapshot (Encuestas, Configuracion,
 -- Encabezado). One JSON document per key; Revision refuses a save based on an older copy.
 CREATE TABLE dbo.POS365_AppState(
  StateKey varchar(50) NOT NULL PRIMARY KEY,
  Json nvarchar(max) NOT NULL,
  Revision int NOT NULL,
  UpdatedAt datetime2 NOT NULL,
  UpdatedBy nvarchar(256) NOT NULL
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(19);
END;
COMMIT;
