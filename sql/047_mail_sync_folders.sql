IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=47)
BEGIN
 -- Cargas XML: the automatic reading goes through every folder with received mail (Spam included), each with
 -- its own last mail (UID). A folder without a row starts from SinceDay; the inbox keeps the columns of
 -- POS365_MailSyncProgress as its starting point.
 CREATE TABLE dbo.POS365_MailSyncFolder(
  AccountId uniqueidentifier NOT NULL REFERENCES dbo.POS365_MailAccount(AccountId) ON DELETE CASCADE,
  Folder nvarchar(400) NOT NULL,
  UidValidity bigint NOT NULL,
  LastUid bigint NOT NULL CHECK(LastUid>=0),
  CONSTRAINT PK_POS365_MailSyncFolder PRIMARY KEY(AccountId,Folder)
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(47);
END;
COMMIT;
