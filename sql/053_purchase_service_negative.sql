IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=53)
BEGIN
 -- Compras: an article marked Servicio (FMG, FMV, D, NC…) may go with a negative quantity, and then its
 -- discount, tax and total are negative too. Every other line stays positive; the purchase total is unchanged.
 -- The old unnamed checks (Quantity>0, Discount>=0, Tax>=0, Total>=0) are replaced by one named rule.
 DECLARE @sql nvarchar(max)=N'';
 SELECT @sql+=N'ALTER TABLE dbo.POS365_PurchaseLine DROP CONSTRAINT '+QUOTENAME(c.name)+N';'
 FROM sys.check_constraints c
 WHERE c.parent_object_id=OBJECT_ID(N'dbo.POS365_PurchaseLine')
   AND c.definition IN (N'([Quantity]>(0))',N'([Discount]>=(0))',N'([Tax]>=(0))',N'([Total]>=(0))');
 EXEC sys.sp_executesql @sql;
 ALTER TABLE dbo.POS365_PurchaseLine ADD CONSTRAINT CK_POS365_PurchaseLine_Sign CHECK(
  (Quantity>0 AND Discount>=0 AND Tax>=0 AND Total>=0) OR (Quantity<0 AND Discount<=0 AND Tax<=0 AND Total<=0));
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(53);
END;
COMMIT;
