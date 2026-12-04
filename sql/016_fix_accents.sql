IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=16)
BEGIN
 -- Schemas 14 and 15 were applied by a script that read the UTF-8 files as ANSI, so the literal
 -- accents were stored broken (U+00C3 followed by another character). This file is pure ASCII:
 -- accents are built with NCHAR so the repair does not depend on how the file is read.
 DECLARE @articulos nvarchar(30)=N'Art'+NCHAR(237)+N'culos';           -- correct value
 DECLARE @belen nvarchar(60)=N'Bel'+NCHAR(233)+N'n';
 DECLARE @badArticulos nvarchar(30)=N'Art'+NCHAR(195)+NCHAR(173)+N'culos';
 DECLARE @badBelen nvarchar(60)=N'Bel'+NCHAR(195)+NCHAR(169)+N'n';
 DECLARE @check sysname,@sql nvarchar(max);
 SELECT @check=name FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.POS365_Category') AND definition LIKE N'%Contabilidad%';
 IF @check IS NOT NULL
 BEGIN
  SET @sql=N'ALTER TABLE dbo.POS365_Category DROP CONSTRAINT '+QUOTENAME(@check);
  EXEC sys.sp_executesql @sql;
 END;
 UPDATE dbo.POS365_Category SET Area=@articulos WHERE Area COLLATE Latin1_General_BIN2=@badArticulos;
 SET @sql=N'ALTER TABLE dbo.POS365_Category ADD CONSTRAINT CK_POS365_Category_Area CHECK(Area IN(N''Contabilidad'',N'''+@articulos+N'''))';
 EXEC sys.sp_executesql @sql;
 UPDATE dbo.POS365_Warehouse SET [Key]=@belen WHERE [Key] COLLATE Latin1_General_BIN2=@badBelen;
 UPDATE dbo.POS365_Warehouse SET DefaultName=@belen WHERE DefaultName COLLATE Latin1_General_BIN2=@badBelen;
 UPDATE dbo.POS365_Warehouse SET Name=@belen WHERE Name COLLATE Latin1_General_BIN2=@badBelen;
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(16);
END;
COMMIT;
