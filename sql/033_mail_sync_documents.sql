IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=33)
BEGIN
 -- Cargas XML -> Sincronizar cada N minutos (as in version 1.97). One row: 0 means turned off.
 CREATE TABLE dbo.POS365_MailSyncPlan(
  Id tinyint NOT NULL PRIMARY KEY CHECK(Id=1),
  Minutes int NOT NULL CHECK(Minutes IN(0,5,10,15,20,30,60,120,180,720,1440)),
  UpdatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  UpdatedBy nvarchar(256) NOT NULL
 );
 -- Where the automatic reading of each Gmail account goes: the last mail (UID) read, the day it started,
 -- when it runs next, who holds it now (lease) and the last completed round with its count of new XML.
 CREATE TABLE dbo.POS365_MailSyncProgress(
  AccountId uniqueidentifier NOT NULL PRIMARY KEY REFERENCES dbo.POS365_MailAccount(AccountId) ON DELETE CASCADE,
  UidValidity bigint NOT NULL,
  LastUid bigint NOT NULL CHECK(LastUid>=0),
  SinceDay date NOT NULL,
  Due datetime2 NOT NULL,
  Lease uniqueidentifier NULL,
  LeaseUntil datetime2 NULL,
  Notice nvarchar(500) NOT NULL DEFAULT N'',
  RoundCount int NOT NULL DEFAULT 0,
  CompletedAt datetime2 NULL,
  XmlCount int NULL
 );
 -- Envio de documentos por Gmail: the account used to send and whether sending is turned on.
 CREATE TABLE dbo.POS365_DocumentMailSetting(
  Id tinyint NOT NULL PRIMARY KEY CHECK(Id=1),
  AccountId uniqueidentifier NULL REFERENCES dbo.POS365_MailAccount(AccountId) ON DELETE SET NULL,
  Enabled bit NOT NULL,
  UpdatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  UpdatedBy nvarchar(256) NOT NULL
 );
 -- One row per document version and recipients (or per resend). It keeps Gmail from getting the same copy twice.
 CREATE TABLE dbo.POS365_DocumentMailOutbox(
  Id char(64) NOT NULL PRIMARY KEY,
  Kind varchar(30) NOT NULL,
  Document nvarchar(200) NOT NULL,
  DocVersion nvarchar(100) NOT NULL,
  Recipients nvarchar(3000) NOT NULL,
  AccountId uniqueidentifier NULL,
  State varchar(20) NOT NULL CHECK(State IN('pending','sending','sent','failed','uncertain')),
  Attempt uniqueidentifier NULL,
  Attempts int NOT NULL DEFAULT 0,
  CreatedAt datetime2 NOT NULL,
  UpdatedAt datetime2 NOT NULL,
  Error nvarchar(500) NULL,
  Author nvarchar(256) NOT NULL
 );
 CREATE INDEX IX_POS365_DocumentMailOutbox_Updated ON dbo.POS365_DocumentMailOutbox(UpdatedAt DESC);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(33);
END;
COMMIT;
