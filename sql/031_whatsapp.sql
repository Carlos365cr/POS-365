IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=31)
BEGIN
 -- Envio por WhatsApp: a copy of each confirmed document (when its type is turned on) is queued as an event;
 -- each event becomes one job per mobile number of the contact. The sender program on this PC (servicio-whatsapp)
 -- claims jobs with its own key and reports what WhatsApp confirmed. The queue never changes any document.
 CREATE TABLE dbo.POS365_WhatsappSetting(
  Id tinyint NOT NULL PRIMARY KEY CHECK(Id=1),
  Enabled bit NOT NULL,
  Paused bit NOT NULL,
  Types nvarchar(2000) NOT NULL,
  Version int NOT NULL,
  UpdatedBy nvarchar(256) NOT NULL
 );
 INSERT dbo.POS365_WhatsappSetting(Id,Enabled,Paused,Types,Version,UpdatedBy) VALUES(1,0,0,N'{}',0,N'');
 CREATE TABLE dbo.POS365_WhatsappEvent(
  EventId varchar(200) NOT NULL PRIMARY KEY,
  Kind varchar(40) NOT NULL,
  Document nvarchar(200) NOT NULL,
  DocVersion varchar(100) NOT NULL,
  Payload nvarchar(max) NOT NULL,
  State varchar(12) NOT NULL CHECK(State IN('ready','expanded','cancelled')),
  Author nvarchar(256) NOT NULL,
  CreatedAt datetime2 NOT NULL,
  CONSTRAINT UX_POS365_WhatsappEvent_Version UNIQUE(Kind,Document,DocVersion)
 );
 CREATE INDEX IX_POS365_WhatsappEvent_State ON dbo.POS365_WhatsappEvent(State,CreatedAt);
 CREATE TABLE dbo.POS365_WhatsappJob(
  Seq bigint IDENTITY(1,1) NOT NULL UNIQUE,
  JobId char(64) NOT NULL PRIMARY KEY,
  EventId varchar(200) NOT NULL REFERENCES dbo.POS365_WhatsappEvent(EventId),
  ToPhone varchar(20) NOT NULL,
  State varchar(12) NOT NULL,
  Attempt uniqueidentifier NULL,
  Attempts int NOT NULL DEFAULT 0,
  Due datetime2 NULL,
  ProviderId nvarchar(250) NULL,
  Device varchar(36) NULL,
  LeaseUntil datetime2 NULL,
  UpdatedAt datetime2 NOT NULL,
  CreatedAt datetime2 NOT NULL,
  Error nvarchar(500) NOT NULL DEFAULT N'',
  CONSTRAINT UX_POS365_WhatsappJob_Phone UNIQUE(EventId,ToPhone)
 );
 CREATE INDEX IX_POS365_WhatsappJob_State ON dbo.POS365_WhatsappJob(State,CreatedAt);
 CREATE TABLE dbo.POS365_WhatsappDevice(
  Id tinyint NOT NULL PRIMARY KEY CHECK(Id=1),
  TokenHash char(64) NOT NULL,
  Name nvarchar(80) NOT NULL,
  Installation varchar(36) NULL,
  LastSeen datetime2 NULL,
  State varchar(20) NOT NULL,
  Qr varchar(max) NULL,
  QrExpires datetime2 NULL
 );
 CREATE TABLE dbo.POS365_WhatsappAudit(
  Seq bigint IDENTITY(1,1) NOT NULL PRIMARY KEY,
  Job varchar(200) NOT NULL,
  Action nvarchar(200) NOT NULL,
  Author nvarchar(256) NOT NULL,
  CreatedAt datetime2 NOT NULL
 );
 CREATE INDEX IX_POS365_WhatsappAudit_Job ON dbo.POS365_WhatsappAudit(Job,Seq);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(31);
END;
COMMIT;
