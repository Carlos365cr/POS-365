IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=13)
BEGIN
 -- Contactos of the original screen (clients, suppliers, manufacturers). The searchable columns
 -- are kept apart; RecordJson holds the whole record exactly as the original screen builds it.
 CREATE TABLE dbo.POS365_Contact(
  ContactId nvarchar(100) NOT NULL PRIMARY KEY,
  Code nvarchar(50) NOT NULL,
  Name nvarchar(500) NOT NULL,
  Cedula nvarchar(100) NOT NULL,
  IsClient bit NOT NULL, IsSupplier bit NOT NULL, IsManufacturer bit NOT NULL, IsActive bit NOT NULL,
  Status varchar(10) NOT NULL CHECK(Status IN('saved','annulled')),
  Revision int NOT NULL CHECK(Revision>0),
  RecordJson nvarchar(max) NOT NULL,
  CreatedAt datetime2 NOT NULL, UpdatedAt datetime2 NOT NULL,
  CreatedBy nvarchar(256) NOT NULL, UpdatedBy nvarchar(256) NOT NULL
 );
 CREATE UNIQUE INDEX UX_POS365_Contact_Code ON dbo.POS365_Contact(Code);
 CREATE INDEX IX_POS365_Contact_Cedula ON dbo.POS365_Contact(Cedula);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(13);
END;
COMMIT;
