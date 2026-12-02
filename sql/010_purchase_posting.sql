IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=10)
BEGIN
 ALTER TABLE dbo.POS365_Purchase ADD Warehouse nvarchar(100) NOT NULL DEFAULT N'', ExchangeRate decimal(19,6) NOT NULL DEFAULT 1, OtherCharges decimal(19,5) NOT NULL DEFAULT 0, CreditDays int NOT NULL DEFAULT 0;
 ALTER TABLE dbo.POS365_PurchaseLine ADD InvoiceQuantity decimal(19,5) NULL, ConversionFactor decimal(19,5) NULL, NetAmount decimal(19,5) NULL, GrossAmount decimal(19,5) NULL;
 CREATE TABLE dbo.POS365_PurchaseSupplier(SupplierId nvarchar(50) NOT NULL PRIMARY KEY,SupplierName nvarchar(250) NOT NULL);
 CREATE TABLE dbo.POS365_ProductStock(ProductId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Product(ProductId),Warehouse nvarchar(100) NOT NULL,Quantity decimal(19,5) NOT NULL,PRIMARY KEY(ProductId,Warehouse));
 CREATE TABLE dbo.POS365_PurchaseStockMovement(PurchaseId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Purchase(PurchaseId),ProductId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Product(ProductId),Warehouse nvarchar(100) NOT NULL,Quantity decimal(19,5) NOT NULL CHECK(Quantity>0),NetCostCRC decimal(19,5) NOT NULL,TaxedCostCRC decimal(19,5) NOT NULL,PRIMARY KEY(PurchaseId,ProductId));
 CREATE TABLE dbo.POS365_PurchasePayable(PurchaseId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.POS365_Purchase(PurchaseId),SupplierId nvarchar(50) NOT NULL REFERENCES dbo.POS365_PurchaseSupplier(SupplierId),Currency char(3) NOT NULL,OriginalAmount decimal(19,5) NOT NULL CHECK(OriginalAmount>=0),Balance decimal(19,5) NOT NULL,DueDate date NOT NULL,CONSTRAINT CK_POS365_PurchasePayable_Balance CHECK(Balance>=0 AND Balance<=OriginalAmount));
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(10);
END;
COMMIT;
