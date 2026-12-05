IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=44)
BEGIN
 -- Bodegas: a warehouse can be removed from the screens (only with no stock), but its row stays in SQL
 -- for the history: DeletedAt/DeletedBy mark it. A removed warehouse cannot come back, and no row of this
 -- table can be deleted for real. Its ID (BOG nn) is never given to another warehouse.
 ALTER TABLE dbo.POS365_Warehouse ADD DeletedAt datetime2 NULL,DeletedBy nvarchar(256) NULL;
 EXEC(N'CREATE TRIGGER dbo.TR_POS365_Warehouse_KeepDeleted ON dbo.POS365_Warehouse AFTER UPDATE AS
  BEGIN
   SET NOCOUNT ON;
   IF EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.WarehouseId=i.WarehouseId WHERE d.DeletedAt IS NOT NULL AND (i.DeletedAt IS NULL OR i.IsActive=1))
    THROW 51000,''Una bodega eliminada no se puede recuperar.'',1;
  END');
 EXEC(N'CREATE TRIGGER dbo.TR_POS365_Warehouse_NoDelete ON dbo.POS365_Warehouse INSTEAD OF DELETE AS
  BEGIN
   SET NOCOUNT ON;
   IF EXISTS(SELECT 1 FROM deleted) THROW 51000,''Las bodegas no se borran de SQL; se marcan como eliminadas.'',1;
  END');
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(44);
END;
COMMIT;
