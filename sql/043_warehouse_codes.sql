IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=43)
BEGIN
 -- Bodegas: a fixed ID per warehouse (BOG01, BOG02...) that never changes, even when the warehouse is
 -- renamed. The Bodega principal is BOG01; the others follow their order. A future warehouse takes the next
 -- consecutive number. The trigger refuses any change of an existing ID.
 ALTER TABLE dbo.POS365_Warehouse ADD Code varchar(5) NULL;
 EXEC(N'
  UPDATE w SET Code=''BOG''+RIGHT(''0''+CAST(n AS varchar(2)),2)
  FROM dbo.POS365_Warehouse w
  JOIN (SELECT WarehouseId,ROW_NUMBER() OVER(ORDER BY CASE WHEN WarehouseId=''ID-BODEGA-002'' THEN 0 ELSE 1 END,SortOrder) n FROM dbo.POS365_Warehouse) x ON x.WarehouseId=w.WarehouseId;
  ALTER TABLE dbo.POS365_Warehouse ALTER COLUMN Code varchar(5) NOT NULL;
  ALTER TABLE dbo.POS365_Warehouse ADD CONSTRAINT UX_POS365_Warehouse_Code UNIQUE(Code),CONSTRAINT CK_POS365_Warehouse_Code CHECK(Code LIKE ''BOG[0-9][0-9]'');');
 EXEC(N'CREATE TRIGGER dbo.TR_POS365_Warehouse_CodeFixed ON dbo.POS365_Warehouse AFTER UPDATE AS
  BEGIN
   SET NOCOUNT ON;
   IF UPDATE(Code) AND EXISTS(SELECT 1 FROM inserted i JOIN deleted d ON d.WarehouseId=i.WarehouseId WHERE i.Code<>d.Code)
    THROW 51000,''El ID de una bodega no se puede cambiar.'',1;
  END');
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(43);
END;
COMMIT;
