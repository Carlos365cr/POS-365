IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=14)
BEGIN
 -- Categorías of the original screen (areas Artículos and Contabilidad, levels 1 to 4).
 -- Products keep the category NAME in General categoria1..4, as the original does.
 CREATE TABLE dbo.POS365_Category(
  CategoryId uniqueidentifier NOT NULL PRIMARY KEY,
  Area nvarchar(30) NOT NULL CHECK(Area IN(N'Artículos',N'Contabilidad')),
  [Level] tinyint NOT NULL CHECK([Level] BETWEEN 1 AND 4),
  Code nvarchar(50) NOT NULL,
  Name nvarchar(200) NOT NULL,
  Description nvarchar(1000) NOT NULL,
  [Type] nvarchar(200) NOT NULL,
  Cash nvarchar(30) NOT NULL, Card nvarchar(30) NOT NULL, Number nvarchar(30) NOT NULL,
  Menu bit NOT NULL,
  Photo nvarchar(max) NULL,
  Revision int NOT NULL CHECK(Revision>0),
  CreatedAt datetime2 NOT NULL, UpdatedAt datetime2 NOT NULL,
  CreatedBy nvarchar(256) NOT NULL, UpdatedBy nvarchar(256) NOT NULL
 );
 CREATE UNIQUE INDEX UX_POS365_Category_Code ON dbo.POS365_Category(Area,Code);
 CREATE INDEX IX_POS365_Category_Level ON dbo.POS365_Category(Area,[Level],Name);
 -- Seed like the original's first load: the default names plus every category the products use.
 ;WITH used AS (
  SELECT [Level]=CAST(RIGHT(f.FieldName,1) AS tinyint),Name=LTRIM(RTRIM(f.FieldValue))
  FROM dbo.POS365_ProductField f
  WHERE f.Section=N'General' AND f.FieldName IN(N'categoria1',N'categoria2',N'categoria3',N'categoria4')
  UNION SELECT 1,N'Nacional' UNION SELECT 1,N'Importado' UNION SELECT 2,N'Costa Rica'
 ), names AS (
  SELECT [Level],Name=MIN(Name) FROM used
  WHERE Name<>N'' AND Name<>N'Sin asignar' AND LEN(Name)<=200
  GROUP BY [Level],Name
 )
 INSERT dbo.POS365_Category(CategoryId,Area,[Level],Code,Name,Description,[Type],Cash,Card,Number,Menu,Photo,Revision,CreatedAt,UpdatedAt,CreatedBy,UpdatedBy)
 SELECT NEWID(),N'Artículos',[Level],CAST(ROW_NUMBER() OVER(ORDER BY [Level],Name) AS nvarchar(50)),Name,N'',N'',N'0',N'0',N'0',0,NULL,1,
        SYSUTCDATETIME(),SYSUTCDATETIME(),N'migracion',N'migracion'
 FROM names;
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(14);
END;
COMMIT;
