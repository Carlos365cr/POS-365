IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=30)
BEGIN
 -- Aviso automatico de fin de Dinamicas: when it is on, each scanner or scale promotion of the catalog is
 -- scheduled for 1:00 p. m. (Costa Rica) of its last day. At that time one notice per day with all the
 -- products that end that day goes to every active cashier, with a receipt per cashier (shown and Entendido),
 -- like the manual Avisos. Settings is a single row; Revision remembers the catalog state already scheduled.
 CREATE TABLE dbo.POS365_DynamicNoticeSetting(
  Id tinyint NOT NULL PRIMARY KEY CHECK(Id=1),
  Enabled bit NOT NULL,
  SinceDay date NULL,
  Revision nvarchar(200) NULL,
  UpdatedAt datetime2 NULL,
  UpdatedBy nvarchar(256) NULL
 );
 INSERT dbo.POS365_DynamicNoticeSetting(Id,Enabled) VALUES(1,0);
 CREATE TABLE dbo.POS365_DynamicNoticeSchedule(
  ScheduleId nvarchar(300) NOT NULL PRIMARY KEY,
  Day date NOT NULL,
  Due datetime2 NOT NULL,
  Payload nvarchar(max) NOT NULL,
  Delivered bit NOT NULL DEFAULT 0
 );
 CREATE INDEX IX_POS365_DynamicNoticeSchedule_Due ON dbo.POS365_DynamicNoticeSchedule(Delivered,Due);
 CREATE TABLE dbo.POS365_DynamicNotice(
  NoticeId varchar(80) NOT NULL PRIMARY KEY,
  Day date NOT NULL,
  Message nvarchar(max) NOT NULL,
  RecipientsKey nvarchar(max) NOT NULL,
  CreatedAt datetime2 NOT NULL
 );
 CREATE INDEX IX_POS365_DynamicNotice_Day ON dbo.POS365_DynamicNotice(Day,CreatedAt);
 CREATE TABLE dbo.POS365_DynamicNoticeReceipt(
  NoticeId varchar(80) NOT NULL REFERENCES dbo.POS365_DynamicNotice(NoticeId),
  RecipientId uniqueidentifier NOT NULL REFERENCES dbo.POS365_User(UserId),
  RecipientName nvarchar(150) NOT NULL,
  ShownAt datetime2 NULL,
  AckAt datetime2 NULL,
  PRIMARY KEY(NoticeId,RecipientId)
 );
 CREATE INDEX IX_POS365_DynamicNoticeReceipt_Pending ON dbo.POS365_DynamicNoticeReceipt(RecipientId,AckAt);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(30);
END;
COMMIT;
