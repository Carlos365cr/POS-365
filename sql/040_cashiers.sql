IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=40)
BEGIN
 -- Usuarios y permisos 1.97 -> Cajeros: each box CAJA01..CAJA99 is a login of its own (user name cajaNN)
 -- with the name of the cashier; it starts inactive and without a clave. The first 15 boxes exist from the
 -- start, as in 1.97. SessionVersion changes when a clave changes or a login is turned off, so the open
 -- sessions of that login end.
 ALTER TABLE dbo.POS365_User ADD
  CashierBox char(2) NULL,
  SessionVersion int NOT NULL CONSTRAINT DF_POS365_User_SessionVersion DEFAULT(0),
  RowVer rowversion;
 EXEC(N'
  CREATE UNIQUE INDEX UX_POS365_User_CashierBox ON dbo.POS365_User(CashierBox) WHERE CashierBox IS NOT NULL;
  WITH n AS (SELECT TOP(15) ROW_NUMBER() OVER(ORDER BY object_id) AS N FROM sys.all_objects)
  INSERT dbo.POS365_User(UserId,Username,DisplayName,IsAdmin,IsActive,CashierBox)
  SELECT NEWID(),N''caja''+RIGHT(''0''+CAST(N AS varchar(2)),2),N'''',0,0,RIGHT(''0''+CAST(N AS varchar(2)),2)
  FROM n WHERE NOT EXISTS(SELECT 1 FROM dbo.POS365_User u WHERE u.Username=N''caja''+RIGHT(''0''+CAST(n.N AS varchar(2)),2));
 ');
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(40);
END;
COMMIT;
