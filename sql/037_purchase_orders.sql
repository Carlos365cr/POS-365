IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=37)
BEGIN
 -- Compras 1.97 -> Proceso: Orden de compra (OC-00001). The order keeps the screen draft; it does not move stock.
 -- A purchase can be made from it once (Buscar órdenes); the order then shows an X.
 CREATE TABLE dbo.POS365_PurchaseOrder(
  [Sequence] varchar(8) NOT NULL PRIMARY KEY CHECK([Sequence] LIKE 'OC-[0-9][0-9][0-9][0-9][0-9]'),
  Draft nvarchar(max) NOT NULL,
  Invoice nvarchar(200) NOT NULL,
  Supplier nvarchar(250) NOT NULL,
  Warehouse nvarchar(100) NOT NULL,
  Currency nvarchar(20) NOT NULL,
  TotalCents bigint NOT NULL,
  CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  CreatedBy nvarchar(256) NOT NULL
 );
 ALTER TABLE dbo.POS365_PurchaseRecord ADD OrderSequence varchar(8) NULL
  CONSTRAINT FK_POS365_PurchaseRecord_Order REFERENCES dbo.POS365_PurchaseOrder([Sequence]);
 -- Run apart: the new column does not exist yet when this batch is compiled.
 EXEC(N'CREATE UNIQUE INDEX UX_POS365_PurchaseRecord_Order ON dbo.POS365_PurchaseRecord(OrderSequence) WHERE OrderSequence IS NOT NULL;');
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(37);
END;
COMMIT;
