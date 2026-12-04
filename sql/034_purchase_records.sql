IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=34)
BEGIN
 -- Compras with the 1.97 screen: the complete document as that screen keeps it (boxes, discounts 1 and 2,
 -- other charges, VAT, lots, received date, comment...) next to the SQL purchase that moves stock and CXP.
 -- Sequence is the consecutive of the screen: C-00001 for purchases (D- for returns, later).
 CREATE TABLE dbo.POS365_PurchaseRecord(
  PurchaseId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.POS365_Purchase(PurchaseId),
  Kind varchar(10) NOT NULL CHECK(Kind IN('purchase','return')),
  [Sequence] varchar(20) NOT NULL,
  Payload nvarchar(max) NOT NULL,
  CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  CreatedBy nvarchar(256) NOT NULL,
  CONSTRAINT UX_POS365_PurchaseRecord_Sequence UNIQUE(Kind,[Sequence])
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(34);
END;
COMMIT;
