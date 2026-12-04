IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=35)
BEGIN
 -- Compras 1.97, part 2: Exclusión (annul) keeps the purchase for consulting with a red X.
 ALTER TABLE dbo.POS365_Purchase ADD
  Status varchar(10) NOT NULL CONSTRAINT DF_POS365_Purchase_Status DEFAULT 'active'
   CONSTRAINT CK_POS365_Purchase_Status CHECK(Status IN('active','annulled')),
  AnnulledAt datetime2 NULL,
  AnnulledBy nvarchar(256) NULL;
 -- The replacement cost the article had before each purchase, so annulling or modifying it can put it back.
 -- PreviousKnown is NULL for movements saved before this version (their earlier cost was not kept).
 ALTER TABLE dbo.POS365_PurchaseStockMovement ADD
  PreviousKnown bit NULL,
  PreviousNetCostCRC decimal(19,5) NULL,
  PreviousTaxedCostCRC decimal(19,5) NULL;
 -- Devoluciones a proveedor (D-00001): they take stock out of the warehouse and do not change costs.
 CREATE TABLE dbo.POS365_PurchaseReturn(
  ReturnId uniqueidentifier NOT NULL PRIMARY KEY,
  [Sequence] varchar(20) NOT NULL CONSTRAINT UX_POS365_PurchaseReturn_Sequence UNIQUE,
  SupplierId nvarchar(50) NOT NULL,
  Reference nvarchar(100) NOT NULL,
  Warehouse nvarchar(100) NOT NULL,
  Total decimal(19,5) NOT NULL CHECK(Total>=0),
  Status varchar(10) NOT NULL DEFAULT 'active' CHECK(Status IN('active','annulled')),
  Payload nvarchar(max) NOT NULL,
  CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  CreatedBy nvarchar(256) NOT NULL,
  ModifiedAt datetime2 NULL,
  AnnulledAt datetime2 NULL,
  AnnulledBy nvarchar(256) NULL,
  CONSTRAINT UX_POS365_PurchaseReturn_Reference UNIQUE(SupplierId,Reference)
 );
 CREATE TABLE dbo.POS365_PurchaseReturnStock(
  ReturnId uniqueidentifier NOT NULL REFERENCES dbo.POS365_PurchaseReturn(ReturnId),
  ProductId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Product(ProductId),
  Warehouse nvarchar(100) NOT NULL,
  Quantity decimal(19,5) NOT NULL CHECK(Quantity>0),
  PRIMARY KEY(ReturnId,ProductId)
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(35);
END;
COMMIT;
