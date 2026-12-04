IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=32)
BEGIN
 -- Peso y Unidad of the article (Artículos -> Especificaciones) as their own columns of the product.
 -- Weight is the amount (e.g. 420) and WeightUnit the unit written as GR, KG, MG, L, ML, M3, UND or HOJAS.
 ALTER TABLE dbo.POS365_Product ADD
   Weight decimal(18,4) NULL CONSTRAINT CK_POS365_Product_Weight CHECK(Weight>=0),
   WeightUnit nvarchar(10) NULL CONSTRAINT CK_POS365_Product_WeightUnit CHECK(WeightUnit IN(N'GR',N'KG',N'MG',N'L',N'ML',N'M3',N'UND',N'HOJAS'));
 -- Articles already saved from the screen keep what they had in the old Volumen / Unidad fields.
 EXEC(N'
 UPDATE p SET Weight=CASE WHEN TRY_CONVERT(decimal(18,4),v.FieldValue)>=0 THEN TRY_CONVERT(decimal(18,4),v.FieldValue) END,
   WeightUnit=CASE LOWER(LTRIM(RTRIM(u.FieldValue))) WHEN N''g'' THEN N''GR'' WHEN N''kg'' THEN N''KG'' WHEN N''mg'' THEN N''MG''
     WHEN N''l'' THEN N''L'' WHEN N''ml'' THEN N''ML'' WHEN N''m3'' THEN N''M3'' WHEN N''und'' THEN N''UND'' WHEN N''hojas'' THEN N''HOJAS'' END
 FROM dbo.POS365_Product p
 OUTER APPLY(SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N''General'' AND f.FieldName=N''volumen'' ORDER BY f.FieldIndex) v
 OUTER APPLY(SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N''General'' AND f.FieldName=N''unidadVolumen'' ORDER BY f.FieldIndex) u
 WHERE NULLIF(LTRIM(RTRIM(v.FieldValue)),N'''') IS NOT NULL OR NULLIF(LTRIM(RTRIM(u.FieldValue)),N'''') IS NOT NULL;');
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(32);
END;
COMMIT;
