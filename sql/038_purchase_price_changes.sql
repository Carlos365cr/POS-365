IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=38)
BEGIN
 -- Compras 1.97: Precio 1 typed on a purchase line (or loaded from Excel) changes the article's price.
 -- The price fields before the change are kept so annulling or modifying the purchase can put them back.
 CREATE TABLE dbo.POS365_PurchasePriceChange(
  PurchaseId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Purchase(PurchaseId),
  ProductId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Product(ProductId),
  OldAmount decimal(19,5) NULL,
  NewAmount decimal(19,5) NOT NULL,
  OldPricesJson nvarchar(max) NOT NULL,
  PRIMARY KEY(PurchaseId,ProductId)
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(38);
END;
COMMIT;
