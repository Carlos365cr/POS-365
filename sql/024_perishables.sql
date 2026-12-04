IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=24)
BEGIN
 -- Análisis perecederos: the products of each list (origen vegetal / origen animal) and the opening and
 -- closing inventory typed for each closed month. The original kept both in its snapshot.
 CREATE TABLE dbo.POS365_PerishableProduct(
  Kind varchar(10) NOT NULL CHECK(Kind IN ('vegetal','animal')),
  ProductId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Product(ProductId),
  AddedAt datetime2 NOT NULL, AddedBy nvarchar(256) NOT NULL,
  PRIMARY KEY(Kind,ProductId)
 );
 CREATE TABLE dbo.POS365_PerishableInventory(
  Kind varchar(10) NOT NULL CHECK(Kind IN ('vegetal','animal')),
  Period char(7) NOT NULL CHECK(Period LIKE '[12][0-9][0-9][0-9]-[01][0-9]'),
  OpeningCents bigint NOT NULL CHECK(OpeningCents>=0),
  ClosingCents bigint NOT NULL CHECK(ClosingCents>=0),
  UpdatedAt datetime2 NOT NULL, UpdatedBy nvarchar(256) NOT NULL,
  PRIMARY KEY(Kind,Period)
 );
 -- The values a month had before each change, as the original kept in its history list.
 CREATE TABLE dbo.POS365_PerishableInventoryHistory(
  HistoryId bigint IDENTITY PRIMARY KEY,
  Kind varchar(10) NOT NULL, Period char(7) NOT NULL,
  OpeningCents bigint NOT NULL, ClosingCents bigint NOT NULL,
  ChangedAt datetime2 NOT NULL, ChangedBy nvarchar(256) NOT NULL
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(24);
END;
COMMIT;
