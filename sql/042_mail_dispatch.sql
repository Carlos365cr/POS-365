IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=42)
BEGIN
 -- Administración → Envío por correo: fixed mailboxes that get a PDF copy of each confirmed document of the
 -- types switched on for them (Compras, Control de salidas, CXC, CXP, notas comerciales, cierre diario).
 -- Off until an administrator turns it on. Recipients is the JSON list [{email,active,types:{...}}].
 CREATE TABLE dbo.POS365_MailDispatchSetting(
  Id tinyint NOT NULL CONSTRAINT PK_POS365_MailDispatchSetting PRIMARY KEY CONSTRAINT CK_POS365_MailDispatchSetting_Id CHECK(Id=1),
  Enabled bit NOT NULL CONSTRAINT DF_POS365_MailDispatchSetting_Enabled DEFAULT(0),
  AccountId uniqueidentifier NULL,
  Recipients nvarchar(max) NOT NULL CONSTRAINT DF_POS365_MailDispatchSetting_Recipients DEFAULT(N'[]'),
  Version int NOT NULL CONSTRAINT DF_POS365_MailDispatchSetting_Version DEFAULT(1),
  UpdatedAt datetime2(3) NOT NULL CONSTRAINT DF_POS365_MailDispatchSetting_Updated DEFAULT SYSUTCDATETIME(),
  UpdatedBy nvarchar(64) NOT NULL CONSTRAINT DF_POS365_MailDispatchSetting_By DEFAULT(N'')
 );
 INSERT dbo.POS365_MailDispatchSetting(Id,Enabled) VALUES(1,0);
 -- The durable queue: one row per document version, written in the same transaction as the document. The sender
 -- of the server claims one row at a time; without internet a row waits (NextAttemptAt) and nothing is lost.
 -- State: waiting, sending, sent, failed (needs Reintentar), uncertain (Gmail may have it), cancelled.
 CREATE TABLE dbo.POS365_MailDispatchJob(
  JobId bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_POS365_MailDispatchJob PRIMARY KEY,
  Kind varchar(40) NOT NULL,
  Document nvarchar(200) NOT NULL,
  DocVersion nvarchar(100) NOT NULL,
  Payload nvarchar(max) NOT NULL,
  State varchar(12) NOT NULL CONSTRAINT DF_POS365_MailDispatchJob_State DEFAULT('waiting'),
  Attempts int NOT NULL CONSTRAINT DF_POS365_MailDispatchJob_Attempts DEFAULT(0),
  Attempt uniqueidentifier NULL,
  NextAttemptAt datetime2(3) NOT NULL CONSTRAINT DF_POS365_MailDispatchJob_Next DEFAULT SYSUTCDATETIME(),
  Subject nvarchar(400) NULL,
  Recipients nvarchar(max) NULL,
  Error nvarchar(400) NULL,
  Author nvarchar(64) NOT NULL,
  CreatedAt datetime2(3) NOT NULL CONSTRAINT DF_POS365_MailDispatchJob_Created DEFAULT SYSUTCDATETIME(),
  UpdatedAt datetime2(3) NOT NULL CONSTRAINT DF_POS365_MailDispatchJob_Updated DEFAULT SYSUTCDATETIME(),
  SentAt datetime2(3) NULL,
  CONSTRAINT UX_POS365_MailDispatchJob_Document UNIQUE(Kind,Document,DocVersion),
  CONSTRAINT CK_POS365_MailDispatchJob_State CHECK(State IN('waiting','sending','sent','failed','uncertain','cancelled'))
 );
 CREATE INDEX IX_POS365_MailDispatchJob_Due ON dbo.POS365_MailDispatchJob(State,NextAttemptAt);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(42);
END;
COMMIT;
