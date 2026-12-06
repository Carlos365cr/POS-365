IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=54)
BEGIN
 -- Compras: the files chosen in "Seleccione un archivo" (photos, PDF, Excel, Word, anything) are kept with the
 -- purchase or return, can be downloaded in Consulta and go with the purchase mail (not WhatsApp). A file is
 -- uploaded before Procesar and waits with no document (DocumentId NULL) until the purchase is saved; then it keeps
 -- the document's id, its type (purchase / return) and its number (C-00003, D-00001). Leftovers go after two days.
 CREATE TABLE dbo.POS365_PurchaseAttachment(
  AttachmentId uniqueidentifier NOT NULL CONSTRAINT PK_POS365_PurchaseAttachment PRIMARY KEY,
  DocumentId uniqueidentifier NULL,
  DocumentKind nvarchar(20) NULL CONSTRAINT CK_POS365_PurchaseAttachment_Kind CHECK(DocumentKind IN(N'purchase',N'return')),
  DocumentNumber nvarchar(40) NULL,
  FileName nvarchar(260) NOT NULL,
  ContentType nvarchar(150) NOT NULL,
  Size int NOT NULL CONSTRAINT CK_POS365_PurchaseAttachment_Size CHECK(Size>0),
  Content varbinary(max) NOT NULL,
  SortOrder int NOT NULL CONSTRAINT DF_POS365_PurchaseAttachment_Sort DEFAULT 0,
  CreatedAt datetime2(3) NOT NULL CONSTRAINT DF_POS365_PurchaseAttachment_Created DEFAULT SYSUTCDATETIME(),
  CreatedBy nvarchar(256) NOT NULL,
  CONSTRAINT CK_POS365_PurchaseAttachment_Document CHECK((DocumentId IS NULL AND DocumentKind IS NULL AND DocumentNumber IS NULL) OR (DocumentId IS NOT NULL AND DocumentKind IS NOT NULL AND DocumentNumber IS NOT NULL)));
 CREATE INDEX IX_POS365_PurchaseAttachment_Document ON dbo.POS365_PurchaseAttachment(DocumentId,SortOrder);
 CREATE INDEX IX_POS365_PurchaseAttachment_Number ON dbo.POS365_PurchaseAttachment(DocumentKind,DocumentNumber);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(54);
END;
COMMIT;
