IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=11)
BEGIN
 CREATE TABLE dbo.POS365_PrintDesignState(
  Id int NOT NULL PRIMARY KEY CHECK(Id=1),
  Version int NOT NULL CHECK(Version>=0),
  StateJson nvarchar(max) NULL,
  UpdatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
 );
 -- PrintDesignApi validates the JSON structure and size before writing.
 -- SQL Server 2016+ additionally enforces JSON validity in the database.
 -- Dynamic SQL prevents older engines from compiling the unknown ISJSON function.
 IF CONVERT(int, SERVERPROPERTY('ProductMajorVersion')) >= 13
  EXEC(N'ALTER TABLE dbo.POS365_PrintDesignState ADD CONSTRAINT CK_POS365_PrintDesignState_Json CHECK(StateJson IS NULL OR ISJSON(StateJson)=1);');
 INSERT dbo.POS365_PrintDesignState(Id,Version) VALUES(1,0);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(11);
END;
COMMIT;
