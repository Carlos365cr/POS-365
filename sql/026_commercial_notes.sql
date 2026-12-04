IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=26)
BEGIN
 -- Notas Comercial Internos: credit and debit notes for clients (CXC) and suppliers (CXP). Each note has a
 -- consecutive per series (NC-C, ND-C, NC-P, ND-P), every version is kept in the history, the ledger row
 -- moves the CXC or CXP balance (0 when annulled), and each save is idempotent by its operation id.
 -- Amounts are integer cents.
 CREATE TABLE dbo.POS365_CommercialNote(
  Id varchar(20) NOT NULL PRIMARY KEY,
  Series char(4) NOT NULL CHECK(Series IN('NC-C','ND-C','NC-P','ND-P')),
  Seq bigint NOT NULL CHECK(Seq BETWEEN 1 AND 9999999999),
  Version int NOT NULL,
  Payload nvarchar(max) NOT NULL,
  LastOperation char(36) NOT NULL UNIQUE,
  CONSTRAINT UQ_POS365_CommercialNote_Seq UNIQUE(Series,Seq)
 );
 CREATE TABLE dbo.POS365_CommercialNoteOperation(
  Id char(36) NOT NULL PRIMARY KEY,
  Author nvarchar(256) NOT NULL,
  Request nvarchar(max) NOT NULL,
  Response nvarchar(max) NOT NULL,
  CreatedAt datetime2 NOT NULL
 );
 CREATE TABLE dbo.POS365_CommercialNoteHistory(
  HistoryId bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
  Note varchar(20) NOT NULL REFERENCES dbo.POS365_CommercialNote(Id),
  Version int NOT NULL,
  Payload nvarchar(max) NOT NULL,
  CONSTRAINT UQ_POS365_CommercialNoteHistory UNIQUE(Note,Version)
 );
 CREATE TABLE dbo.POS365_CommercialNoteLedger(
  Note varchar(20) NOT NULL PRIMARY KEY REFERENCES dbo.POS365_CommercialNote(Id),
  Account char(3) NOT NULL CHECK(Account IN('CXC','CXP')),
  Party nvarchar(200) NOT NULL,
  Currency char(3) NOT NULL CHECK(Currency IN('CRC','USD')),
  Invoice nvarchar(200) NULL,
  Amount bigint NOT NULL,
  Version int NOT NULL
 );
 CREATE INDEX IX_POS365_CommercialNoteLedger_Party ON dbo.POS365_CommercialNoteLedger(Account,Party,Currency);
 CREATE TABLE dbo.POS365_CommercialNoteDesign(
  Kind varchar(10) NOT NULL PRIMARY KEY CHECK(Kind IN('cliente','proveedor')),
  Version int NOT NULL,
  Payload nvarchar(max) NOT NULL,
  Author nvarchar(256) NOT NULL
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(26);
END;
COMMIT;
