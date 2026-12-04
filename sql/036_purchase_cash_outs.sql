IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=36)
BEGIN
 -- Compras 1.97: each purchase "Contado" has its Control de salidas entry (FC - Facturas Contado), created by
 -- the purchase or a manual entry linked to it. The entry follows the purchase: it is changed or annulled from Compras.
 CREATE TABLE dbo.POS365_PurchaseCashOut(
  PurchaseId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.POS365_Purchase(PurchaseId),
  CashOutId uniqueidentifier NOT NULL CONSTRAINT UX_POS365_PurchaseCashOut_CashOut UNIQUE REFERENCES dbo.POS365_CashOut(Id)
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(36);
END;
COMMIT;
