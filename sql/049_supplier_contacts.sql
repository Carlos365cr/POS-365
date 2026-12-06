IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=49)
BEGIN
 -- One list of suppliers and manufacturers: Contactos. Suppliers that exist only in POS365_PurchaseSupplier
 -- (the old catalog import and early purchases) showed as raw ids in Propiedad artículo and other screens.
 -- One with the same name as a single saved supplier contact is merged into it (its articles point to the
 -- contact); every other one becomes a supplier contact with the same id, so purchases and articles keep it.
 DECLARE @legacy TABLE(SupplierId nvarchar(100) NOT NULL PRIMARY KEY,Name nvarchar(500) NOT NULL,ContactId nvarchar(200) NULL,Code nvarchar(100) NULL);
 INSERT @legacy(SupplierId,Name)
 SELECT s.SupplierId,LTRIM(RTRIM(s.SupplierName)) FROM dbo.POS365_PurchaseSupplier s
 WHERE LTRIM(RTRIM(s.SupplierName))<>N'' AND NOT EXISTS(SELECT 1 FROM dbo.POS365_Contact c WHERE c.ContactId=s.SupplierId);
 UPDATE l SET ContactId=(SELECT MIN(c.ContactId) FROM dbo.POS365_Contact c WHERE c.Status='saved' AND c.IsSupplier=1 AND LTRIM(RTRIM(c.Name))=l.Name)
 FROM @legacy l
 WHERE (SELECT COUNT(*) FROM dbo.POS365_Contact c WHERE c.Status='saved' AND c.IsSupplier=1 AND LTRIM(RTRIM(c.Name))=l.Name)=1;
 -- Merged suppliers: articles move to the contact (GeneralJson copy, the field, and a new article version).
 UPDATE e SET GeneralJson=REPLACE(e.GeneralJson COLLATE Latin1_General_BIN2,N'["proveedor","'+l.SupplierId+N'",',N'["proveedor","'+l.ContactId+N'",'),UpdatedAt=SYSUTCDATETIME()
 FROM dbo.POS365_ProductExtended e
 JOIN dbo.POS365_ProductField f ON f.ProductId=e.ProductId AND f.Section=N'General' AND f.FieldName=N'proveedor'
 JOIN @legacy l ON l.SupplierId=f.FieldValue
 WHERE l.ContactId IS NOT NULL;
 UPDATE p SET UpdatedAt=SYSUTCDATETIME()
 FROM dbo.POS365_Product p
 JOIN dbo.POS365_ProductField f ON f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'proveedor'
 JOIN @legacy l ON l.SupplierId=f.FieldValue
 WHERE l.ContactId IS NOT NULL;
 UPDATE f SET FieldValue=l.ContactId
 FROM dbo.POS365_ProductField f JOIN @legacy l ON l.SupplierId=f.FieldValue
 WHERE f.Section=N'General' AND f.FieldName=N'proveedor' AND l.ContactId IS NOT NULL;
 -- The rest become supplier contacts with the next five-digit codes.
 DECLARE @next int=ISNULL((SELECT MAX(CONVERT(int,Code)) FROM dbo.POS365_Contact WHERE Code LIKE N'[0-9][0-9][0-9][0-9][0-9]'),0);
 WITH n AS (SELECT SupplierId,ROW_NUMBER() OVER(ORDER BY Name,SupplierId) r FROM @legacy WHERE ContactId IS NULL)
 UPDATE l SET Code=RIGHT(N'00000'+CONVERT(nvarchar(10),@next+n.r),5) FROM @legacy l JOIN n ON n.SupplierId=l.SupplierId;
 INSERT dbo.POS365_Contact(ContactId,Code,Name,Cedula,IsClient,IsSupplier,IsManufacturer,IsActive,Status,Revision,RecordJson,CreatedAt,UpdatedAt,CreatedBy,UpdatedBy)
 SELECT l.SupplierId,l.Code,l.Name,N'',0,1,0,1,'saved',1,
  N'{"id":"'+j.Id+N'","code":"'+l.Code+N'","name":"'+j.Name+N'","client":false,"manufacturer":false,"active":true,"status":"saved","attachments":[],'+
  N'"location":{"province":"","canton":"","district":"","other":""},"fields":[["codigo","'+l.Code+N'",null],["nombre","'+j.Name+N'",null],'+
  N'["esCliente","on",false],["esClienteInterno","on",false],["esFabricante","on",false],["activo","on",true],["tipoProveedor","Compra",null],'+
  N'["cedula","",null],["esProveedor","on",true]],"cedula":"","supplier":true,"sqlRevision":1}',
  SYSUTCDATETIME(),SYSUTCDATETIME(),N'Esquema 49',N'Esquema 49'
 FROM @legacy l
 CROSS APPLY(SELECT REPLACE(REPLACE(l.SupplierId,N'\',N'\\'),N'"',N'\"') AS Id,REPLACE(REPLACE(l.Name,N'\',N'\\'),N'"',N'\"') AS Name) j
 WHERE l.ContactId IS NULL;
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(49);
END;
COMMIT;
