IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=21)
BEGIN
 -- CXP payments (Abonos): a payment to a supplier spread over credit purchases. Each one lowers
 -- POS365_PurchasePayable.Balance and has its own Control de salidas entry (AB - ABONO A FACTURA),
 -- as in the original. Numbered per year: 2026-0000001.
 CREATE TABLE dbo.POS365_CxpPayment(
  PaymentId varchar(12) NOT NULL PRIMARY KEY,
  SupplierId nvarchar(50) NOT NULL, SupplierName nvarchar(250) NOT NULL,
  Document nvarchar(80) NOT NULL, PaymentDate date NOT NULL, Comment nvarchar(300) NOT NULL,
  CashCents bigint NOT NULL CHECK(CashCents>0),
  Status varchar(10) NOT NULL CHECK(Status IN('active','annulled')),
  CashOutId uniqueidentifier NOT NULL UNIQUE REFERENCES dbo.POS365_CashOut(Id),
  Revision int NOT NULL CHECK(Revision>0),
  CreatedAt datetime2 NOT NULL, CreatedBy nvarchar(256) NOT NULL,
  UpdatedAt datetime2 NOT NULL, UpdatedBy nvarchar(256) NOT NULL
 );
 CREATE TABLE dbo.POS365_CxpPaymentAllocation(
  PaymentId varchar(12) NOT NULL REFERENCES dbo.POS365_CxpPayment(PaymentId),
  PurchaseId uniqueidentifier NOT NULL REFERENCES dbo.POS365_PurchasePayable(PurchaseId),
  AmountCents bigint NOT NULL CHECK(AmountCents>0),
  PRIMARY KEY(PaymentId,PurchaseId)
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(21);
END;
COMMIT;
