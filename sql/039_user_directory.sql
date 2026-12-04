IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=39)
BEGIN
 -- Usuarios y permisos 1.97 -> Usuarios: profiles, and the directory data of each user (name, last name,
 -- profile, e-mail, phone). A user may exist without a login (no Usuario de acceso or no clave yet);
 -- Bloquear and Eliminar turn the login off. PermissionsJson keeps Permisos (part 2).
 CREATE TABLE dbo.POS365_Profile(
  ProfileId uniqueidentifier NOT NULL CONSTRAINT PK_POS365_Profile PRIMARY KEY,
  Number int NOT NULL CONSTRAINT UX_POS365_Profile_Number UNIQUE,
  Name nvarchar(100) NOT NULL CONSTRAINT UX_POS365_Profile_Name UNIQUE,
  IsDeleted bit NOT NULL CONSTRAINT DF_POS365_Profile_Deleted DEFAULT(0),
  PermissionsJson nvarchar(max) NULL,
  CreatedUtc datetime2(0) NOT NULL CONSTRAINT DF_POS365_Profile_Created DEFAULT SYSUTCDATETIME(),
  UpdatedUtc datetime2(0) NOT NULL CONSTRAINT DF_POS365_Profile_Updated DEFAULT SYSUTCDATETIME(),
  UpdatedBy nvarchar(64) NULL
 );
 DROP INDEX UX_POS365_User_Username ON dbo.POS365_User;
 ALTER TABLE dbo.POS365_User ALTER COLUMN Username nvarchar(64) NULL;
 ALTER TABLE dbo.POS365_User ALTER COLUMN PasswordSalt varbinary(32) NULL;
 ALTER TABLE dbo.POS365_User ALTER COLUMN PasswordHash varbinary(32) NULL;
 CREATE UNIQUE INDEX UX_POS365_User_Username ON dbo.POS365_User(Username) WHERE Username IS NOT NULL;
 ALTER TABLE dbo.POS365_User ADD
  Number int NULL,
  FirstName nvarchar(100) NULL,
  LastName nvarchar(100) NULL,
  Email nvarchar(254) NULL,
  Phone nvarchar(50) NULL,
  ProfileId uniqueidentifier NULL CONSTRAINT FK_POS365_User_Profile REFERENCES dbo.POS365_Profile(ProfileId),
  IsDeleted bit NOT NULL CONSTRAINT DF_POS365_User_Deleted DEFAULT(0),
  PermissionsJson nvarchar(max) NULL;
 -- The users that already exist get their number in the order they were created, and their visible name
 -- split in Nombre (first word) and Apellido (the rest).
 EXEC(N'
  WITH n AS (SELECT Number,ROW_NUMBER() OVER(ORDER BY CreatedUtc,UserId) AS R FROM dbo.POS365_User)
  UPDATE n SET Number=R;
  UPDATE dbo.POS365_User SET
   FirstName=LEFT(CASE WHEN CHARINDEX(N'' '',LTRIM(RTRIM(DisplayName)))>0 THEN LEFT(LTRIM(RTRIM(DisplayName)),CHARINDEX(N'' '',LTRIM(RTRIM(DisplayName)))-1) ELSE LTRIM(RTRIM(DisplayName)) END,100),
   LastName=LEFT(CASE WHEN CHARINDEX(N'' '',LTRIM(RTRIM(DisplayName)))>0 THEN LTRIM(SUBSTRING(LTRIM(RTRIM(DisplayName)),CHARINDEX(N'' '',LTRIM(RTRIM(DisplayName)))+1,150)) ELSE N'''' END,100);
  CREATE UNIQUE INDEX UX_POS365_User_Number ON dbo.POS365_User(Number) WHERE Number IS NOT NULL;
  CREATE UNIQUE INDEX UX_POS365_User_Email ON dbo.POS365_User(Email) WHERE Email IS NOT NULL;
 ');
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(39);
END;
COMMIT;
