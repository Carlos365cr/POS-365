IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=27)
BEGIN
 -- Facturación POS: each completed sale of the original screen, with its internal invoice number per box
 -- (box + 10-digit consecutive, e.g. 010000000001) given by the server. Payload keeps the receipt exactly
 -- as the screen reads it; the lines table repeats product, quantity and line total for reports. As in the
 -- original, a sale does not move stock. Amounts are integer cents.
 CREATE TABLE dbo.POS365_PosSale(
  SaleId uniqueidentifier NOT NULL PRIMARY KEY,
  Box char(2) NOT NULL,
  Seq bigint NOT NULL CHECK(Seq BETWEEN 1 AND 9999999999),
  InvoiceNumber char(12) NOT NULL UNIQUE,
  SaleDay date NOT NULL,
  Warehouse nvarchar(200) NOT NULL,
  Method nvarchar(60) NOT NULL,
  TotalCents bigint NOT NULL CHECK(TotalCents>=0),
  Status varchar(10) NOT NULL DEFAULT 'completed' CHECK(Status IN('completed','annulled')),
  Payload nvarchar(max) NOT NULL,
  CreatedAt datetime2 NOT NULL,
  CreatedBy nvarchar(256) NOT NULL,
  CONSTRAINT UQ_POS365_PosSale_Seq UNIQUE(Box,Seq)
 );
 CREATE INDEX IX_POS365_PosSale_Day ON dbo.POS365_PosSale(SaleDay);
 CREATE TABLE dbo.POS365_PosSaleLine(
  SaleId uniqueidentifier NOT NULL REFERENCES dbo.POS365_PosSale(SaleId),
  LineNumber int NOT NULL CHECK(LineNumber>0),
  ProductId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Product(ProductId),
  Code nvarchar(100) NOT NULL,
  Quantity decimal(19,6) NOT NULL CHECK(Quantity>0),
  TotalCents bigint NOT NULL CHECK(TotalCents>=0),
  PRIMARY KEY(SaleId,LineNumber)
 );
 CREATE INDEX IX_POS365_PosSaleLine_Product ON dbo.POS365_PosSaleLine(ProductId);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(27);
END;
COMMIT;
