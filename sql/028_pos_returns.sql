IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=28)
BEGIN
 -- Devoluciones POS: each return of a SQL POS sale, refunded in cash or with a commercial credit note
 -- (voucher). The server recalculates the returned amounts from the original sale and the earlier
 -- returns, so nothing can be returned twice. Line totals are negative cents, as the original stores them.
 CREATE TABLE dbo.POS365_PosReturn(
  ReturnId uniqueidentifier NOT NULL PRIMARY KEY,
  OriginalSaleId uniqueidentifier NOT NULL REFERENCES dbo.POS365_PosSale(SaleId),
  Box varchar(2) NOT NULL,
  ReturnDay date NOT NULL,
  Method nvarchar(60) NOT NULL,
  RefundCents bigint NOT NULL CHECK(RefundCents>0),
  VoucherCode char(26) NULL,
  Status varchar(10) NOT NULL DEFAULT 'recorded' CHECK(Status IN('recorded','annulled')),
  Payload nvarchar(max) NOT NULL,
  CreatedAt datetime2 NOT NULL,
  CreatedBy nvarchar(256) NOT NULL
 );
 CREATE INDEX IX_POS365_PosReturn_Sale ON dbo.POS365_PosReturn(OriginalSaleId);
 CREATE INDEX IX_POS365_PosReturn_Day ON dbo.POS365_PosReturn(ReturnDay);
 CREATE TABLE dbo.POS365_PosReturnLine(
  ReturnId uniqueidentifier NOT NULL REFERENCES dbo.POS365_PosReturn(ReturnId),
  LineNumber int NOT NULL CHECK(LineNumber>0),
  OriginalLine int NOT NULL CHECK(OriginalLine>=0),
  ProductId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Product(ProductId),
  Quantity decimal(19,6) NOT NULL CHECK(Quantity>0),
  TotalCents bigint NOT NULL CHECK(TotalCents<=0),
  PRIMARY KEY(ReturnId,LineNumber)
 );
 CREATE INDEX IX_POS365_PosReturnLine_Product ON dbo.POS365_PosReturnLine(ProductId);
 -- Nota de crédito comercial: single use for its full amount within 12 hours, never gives change.
 CREATE TABLE dbo.POS365_PosVoucher(
  Code char(26) NOT NULL PRIMARY KEY,
  ReturnId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.POS365_PosReturn(ReturnId),
  Cents bigint NOT NULL CHECK(Cents>0),
  IssuedAt datetime2 NOT NULL,
  ExpiresAt datetime2 NOT NULL,
  RedeemedSaleId uniqueidentifier NULL REFERENCES dbo.POS365_PosSale(SaleId),
  RedeemedAt datetime2 NULL
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(28);
END;
COMMIT;
