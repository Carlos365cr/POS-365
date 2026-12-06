IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=56)
BEGIN
 -- An article created from a purchase XML no longer gets an invented Código interno: it is saved with the
 -- Código interno empty and the code of the XML as its Código proveedor, and the person assigns the internal code
 -- later in Artículos. The code stays unique among the articles that have one, so the unique constraint on Code
 -- becomes a unique index that leaves out the empty ones. No row changes.
 DECLARE @constraint sysname=(SELECT name FROM sys.key_constraints
  WHERE parent_object_id=OBJECT_ID(N'dbo.POS365_Product') AND type='UQ'
    AND EXISTS(SELECT 1 FROM sys.index_columns ic JOIN sys.columns c ON c.object_id=ic.object_id AND c.column_id=ic.column_id
               WHERE ic.object_id=parent_object_id AND ic.index_id=unique_index_id AND c.name=N'Code')
    AND (SELECT COUNT(*) FROM sys.index_columns ic WHERE ic.object_id=parent_object_id AND ic.index_id=unique_index_id)=1);
 IF @constraint IS NOT NULL
 BEGIN
  DECLARE @sql nvarchar(400)=N'ALTER TABLE dbo.POS365_Product DROP CONSTRAINT '+QUOTENAME(@constraint);
  EXEC sys.sp_executesql @sql;
 END;
 IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.POS365_Product') AND name=N'UX_POS365_Product_Code')
  CREATE UNIQUE INDEX UX_POS365_Product_Code ON dbo.POS365_Product(Code) WHERE Code<>N'';
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(56);
END;
COMMIT;
