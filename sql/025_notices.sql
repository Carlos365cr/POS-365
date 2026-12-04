IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=25)
BEGIN
 -- Avisos: messages between POS users. Each recipient has a receipt that records when the notice was
 -- shown and when the recipient pressed Entendido. The on/off switch lives in POS365_AppState.
 CREATE TABLE dbo.POS365_Notice(
  NoticeId uniqueidentifier NOT NULL PRIMARY KEY,
  SenderId uniqueidentifier NOT NULL REFERENCES dbo.POS365_User(UserId),
  SenderName nvarchar(150) NOT NULL,
  Message nvarchar(4000) NOT NULL,
  RecipientsKey nvarchar(max) NOT NULL,
  CreatedAt datetime2 NOT NULL
 );
 CREATE INDEX IX_POS365_Notice_Sender ON dbo.POS365_Notice(SenderId,CreatedAt);
 CREATE TABLE dbo.POS365_NoticeReceipt(
  NoticeId uniqueidentifier NOT NULL REFERENCES dbo.POS365_Notice(NoticeId),
  RecipientId uniqueidentifier NOT NULL REFERENCES dbo.POS365_User(UserId),
  RecipientName nvarchar(150) NOT NULL,
  ShownAt datetime2 NULL,
  AckAt datetime2 NULL,
  PRIMARY KEY(NoticeId,RecipientId)
 );
 CREATE INDEX IX_POS365_NoticeReceipt_Pending ON dbo.POS365_NoticeReceipt(RecipientId,AckAt);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(25);
END;
COMMIT;
