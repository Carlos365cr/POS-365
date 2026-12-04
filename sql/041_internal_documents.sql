IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=41)
BEGIN
 -- Facturación interna 1.97: invoices (00000001) and returns (D00000001). A number is reserved for the draft
 -- of each user when the screen opens; Procesar saves the document with its lines and moves the stock of the
 -- warehouse in the same transaction. Kind: F = factura, D = devolución.
 CREATE TABLE dbo.POS365_InternalDocumentNumber(
  Kind char(1) NOT NULL,
  Number int NOT NULL,
  DraftKey nvarchar(200) NOT NULL,
  ReservedAt datetime2(0) NOT NULL CONSTRAINT DF_POS365_InternalDocumentNumber_At DEFAULT SYSUTCDATETIME(),
  CONSTRAINT PK_POS365_InternalDocumentNumber PRIMARY KEY(Kind,Number),
  CONSTRAINT UX_POS365_InternalDocumentNumber_Draft UNIQUE(Kind,DraftKey),
  CONSTRAINT CK_POS365_InternalDocumentNumber CHECK(Kind IN('F','D') AND Number BETWEEN 1 AND 99999999)
 );
 CREATE TABLE dbo.POS365_InternalDocument(
  DocumentId uniqueidentifier NOT NULL CONSTRAINT PK_POS365_InternalDocument PRIMARY KEY,
  Kind char(1) NOT NULL,
  Number int NOT NULL,
  DraftKey nvarchar(200) NOT NULL,
  ClientId nvarchar(100) NOT NULL,
  ClientName nvarchar(500) NOT NULL,
  Warehouse nvarchar(100) NOT NULL,
  IsCredit bit NOT NULL,
  Currency nvarchar(10) NOT NULL,
  GrossCents bigint NOT NULL,
  DiscountCents bigint NOT NULL,
  Status varchar(10) NOT NULL CONSTRAINT DF_POS365_InternalDocument_Status DEFAULT('recorded'),
  Payload nvarchar(max) NOT NULL,
  CreatedAt datetime2(3) NOT NULL CONSTRAINT DF_POS365_InternalDocument_Created DEFAULT SYSUTCDATETIME(),
  CreatedBy nvarchar(64) NOT NULL,
  CONSTRAINT UX_POS365_InternalDocument_Number UNIQUE(Kind,Number),
  CONSTRAINT UX_POS365_InternalDocument_Draft UNIQUE(Kind,DraftKey),
  CONSTRAINT FK_POS365_InternalDocument_Number FOREIGN KEY(Kind,Number) REFERENCES dbo.POS365_InternalDocumentNumber(Kind,Number)
 );
 CREATE INDEX IX_POS365_InternalDocument_Client ON dbo.POS365_InternalDocument(ClientId,Kind);
 CREATE TABLE dbo.POS365_InternalDocumentLine(
  DocumentId uniqueidentifier NOT NULL CONSTRAINT FK_POS365_InternalDocumentLine_Document REFERENCES dbo.POS365_InternalDocument(DocumentId),
  LineNumber int NOT NULL,
  ProductId uniqueidentifier NOT NULL CONSTRAINT FK_POS365_InternalDocumentLine_Product REFERENCES dbo.POS365_Product(ProductId),
  Warehouse nvarchar(100) NOT NULL,
  Lot nvarchar(100) NOT NULL CONSTRAINT DF_POS365_InternalDocumentLine_Lot DEFAULT(N''),
  Units decimal(19,6) NOT NULL,
  Code nvarchar(200) NOT NULL,
  Name nvarchar(500) NOT NULL,
  Price decimal(19,5) NOT NULL,
  CONSTRAINT PK_POS365_InternalDocumentLine PRIMARY KEY(DocumentId,LineNumber)
 );
 CREATE INDEX IX_POS365_InternalDocumentLine_Product ON dbo.POS365_InternalDocumentLine(ProductId,Warehouse,Lot);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(41);
END;
COMMIT;
