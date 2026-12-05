IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=45)
BEGIN
 -- Cargas XML → Cuentas: an account is Gmail (app password) or Hotmail/Outlook (Microsoft sign-in with a code;
 -- ProtectedPassword keeps the protected refresh token). The ID of the application registered in Azure for
 -- Microsoft sign-in is saved once here; it is not a secret.
 ALTER TABLE dbo.POS365_MailAccount ADD Provider varchar(10) NOT NULL
  CONSTRAINT DF_POS365_MailAccount_Provider DEFAULT('gmail')
  CONSTRAINT CK_POS365_MailAccount_Provider CHECK(Provider IN('gmail','outlook'));
 CREATE TABLE dbo.POS365_MailMicrosoftApp(
  Id tinyint NOT NULL PRIMARY KEY CONSTRAINT CK_POS365_MailMicrosoftApp_One CHECK(Id=1),
  ClientId varchar(36) NOT NULL,
  UpdatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  UpdatedBy nvarchar(256) NOT NULL
 );
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(45);
END;
COMMIT;
