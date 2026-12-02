IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=12)
BEGIN
 CREATE TABLE dbo.POS365_CashOut(
  Id uniqueidentifier NOT NULL PRIMARY KEY, [Sequence] varchar(12) NOT NULL UNIQUE,
  SystemDate date NOT NULL, PaymentDate date NOT NULL,
  ContactName nvarchar(500) NOT NULL, Identification nvarchar(200) NOT NULL,
  Reference nvarchar(200) NOT NULL, Rubro nvarchar(100) NOT NULL,
  ExitType nvarchar(200) NOT NULL, Comment nvarchar(4000) NOT NULL,
  AmountCents bigint NOT NULL CHECK(AmountCents>0 AND AmountCents<=9007199254740991),
  Status varchar(10) NOT NULL CHECK(Status IN('active','annulled')),
  Revision int NOT NULL CHECK(Revision>0),
  CreatedAt datetime2 NOT NULL, UpdatedAt datetime2 NOT NULL, AnnulledAt datetime2 NULL,
  CreatedBy nvarchar(256) NOT NULL, UpdatedBy nvarchar(256) NOT NULL,
  HistoryJson nvarchar(max) NOT NULL
 );
 CREATE INDEX IX_POS365_CashOut_PaymentDate ON dbo.POS365_CashOut(PaymentDate);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(12);
END;
COMMIT;
