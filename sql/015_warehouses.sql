IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=15)
BEGIN
 -- Bodegas of the original screen: a fixed list (id and key never change); only the displayed
 -- name and the active flag are edited.
 CREATE TABLE dbo.POS365_Warehouse(
  WarehouseId varchar(30) NOT NULL PRIMARY KEY,
  [Key] nvarchar(60) NOT NULL UNIQUE,
  DefaultName nvarchar(60) NOT NULL,
  Name nvarchar(60) NOT NULL,
  IsActive bit NOT NULL,
  SortOrder int NOT NULL,
  Revision int NOT NULL CHECK(Revision>0),
  UpdatedAt datetime2 NOT NULL, UpdatedBy nvarchar(256) NOT NULL
 );
 INSERT dbo.POS365_Warehouse(WarehouseId,[Key],DefaultName,Name,IsActive,SortOrder,Revision,UpdatedAt,UpdatedBy) VALUES
  ('ID-BODEGA-001',N'Cartago',N'Cartago',N'Cartago',1,1,1,SYSUTCDATETIME(),N'migracion'),
  ('ID-BODEGA-002',N'Desamparados',N'Principal',N'Principal',1,2,1,SYSUTCDATETIME(),N'migracion'),
  ('ID-BODEGA-003',N'Liquidaciones',N'Liquidaciones',N'Liquidaciones',1,3,1,SYSUTCDATETIME(),N'migracion'),
  ('ID-BODEGA-004',N'Belén',N'Belén',N'Belén',1,4,1,SYSUTCDATETIME(),N'migracion');
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(15);
END;
COMMIT;
