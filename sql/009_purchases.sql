IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=9)
BEGIN
 CREATE TABLE dbo.POS365_Purchase(
 PurchaseId uniqueidentifier NOT NULL PRIMARY KEY DEFAULT NEWSEQUENTIALID(),
 DocumentKey char(50) NULL REFERENCES dbo.POS365_PurchaseInbox(DocumentKey),
 SupplierId nvarchar(50) NOT NULL,
 SupplierName nvarchar(250) NOT NULL,
 Reference nvarchar(100) NOT NULL,
 IssuedAt datetimeoffset NOT NULL,
 Currency char(3) NOT NULL,
 PaymentType nvarchar(20) NOT NULL CHECK(PaymentType IN(N'Cash',N'Credit')),
 Total decimal(19,5) NOT NULL CHECK(Total>=0),
 CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
 CreatedBy nvarchar(256) NOT NULL
 );
 CREATE UNIQUE INDEX UX_POS365_Purchase_Document ON dbo.POS365_Purchase(DocumentKey) WHERE DocumentKey IS NOT NULL;
 CREATE UNIQUE INDEX UX_POS365_Purchase_Reference ON dbo.POS365_Purchase(SupplierId,Reference);
 CREATE TABLE dbo.POS365_PurchaseLine(
 PurchaseId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Purchase(PurchaseId),
 LineNumber int NOT NULL CHECK(LineNumber>0),
 ProductId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Product(ProductId),
 Quantity decimal(19,5) NOT NULL CHECK(Quantity>0),
 UnitCost decimal(19,5) NOT NULL CHECK(UnitCost>=0),
 Discount decimal(19,5) NOT NULL CHECK(Discount>=0),
 Tax decimal(19,5) NOT NULL CHECK(Tax>=0),
 Total decimal(19,5) NOT NULL CHECK(Total>=0),
 PRIMARY KEY(PurchaseId,LineNumber)
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(9);
END;
COMMIT;
