IF DB_NAME() <> N'POS365_DEV' THROW 51000,'Base no autorizada',1;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'POS365.Schema',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51000,'No se pudo bloquear migracion',1;
IF NOT EXISTS(SELECT 1 FROM dbo.POS365_SchemaVersion WHERE Version=55)
BEGIN
 -- Usuarios y permisos, Etapa 1A (Propuesta: Usuarios y permisos de POS365): the catalog of permissions with fixed
 -- codes, the permissions and limits of each profile, the exceptions of a person (allow / deny, with reason and
 -- expiry), the warehouses a person works in, the supervisor PIN, the temporary clave, the one-use supervisor
 -- authorizations and the audit log. The audit log only takes new rows: a trigger refuses any UPDATE or DELETE.
 -- Nothing that exists is removed; PermissionsJson stays as it was.
 CREATE TABLE dbo.POS365_Permission(
  Code nvarchar(64) NOT NULL CONSTRAINT PK_POS365_Permission PRIMARY KEY,
  Module nvarchar(60) NOT NULL,
  GroupName nvarchar(60) NOT NULL,
  Name nvarchar(200) NOT NULL,
  Risk nvarchar(10) NOT NULL CONSTRAINT CK_POS365_Permission_Risk CHECK(Risk IN(N'Bajo',N'Medio',N'Alto')),
  LimitKind char(2) NULL CONSTRAINT CK_POS365_Permission_Limit CHECK(LimitKind IN('L1','L2','L3','L4')),
  Authorizable bit NOT NULL CONSTRAINT DF_POS365_Permission_Authorizable DEFAULT(0),
  SortOrder int NOT NULL
 );
 CREATE TABLE dbo.POS365_ProfilePermission(
  ProfileId uniqueidentifier NOT NULL CONSTRAINT FK_POS365_ProfilePermission_Profile REFERENCES dbo.POS365_Profile(ProfileId),
  Code nvarchar(64) NOT NULL CONSTRAINT FK_POS365_ProfilePermission_Permission REFERENCES dbo.POS365_Permission(Code),
  LimitValue decimal(18,2) NULL CONSTRAINT CK_POS365_ProfilePermission_Limit CHECK(LimitValue IS NULL OR LimitValue>=0),
  UpdatedUtc datetime2(0) NOT NULL CONSTRAINT DF_POS365_ProfilePermission_Updated DEFAULT SYSUTCDATETIME(),
  UpdatedBy nvarchar(64) NULL,
  CONSTRAINT PK_POS365_ProfilePermission PRIMARY KEY(ProfileId,Code)
 );
 CREATE TABLE dbo.POS365_UserPermissionOverride(
  OverrideId uniqueidentifier NOT NULL CONSTRAINT PK_POS365_UserPermissionOverride PRIMARY KEY,
  UserId uniqueidentifier NOT NULL CONSTRAINT FK_POS365_UserPermissionOverride_User REFERENCES dbo.POS365_User(UserId),
  Code nvarchar(64) NOT NULL CONSTRAINT FK_POS365_UserPermissionOverride_Permission REFERENCES dbo.POS365_Permission(Code),
  Effect nvarchar(5) NOT NULL CONSTRAINT CK_POS365_UserPermissionOverride_Effect CHECK(Effect IN(N'allow',N'deny')),
  LimitValue decimal(18,2) NULL CONSTRAINT CK_POS365_UserPermissionOverride_Limit CHECK(LimitValue IS NULL OR LimitValue>=0),
  Reason nvarchar(300) NOT NULL,
  ExpiresUtc datetime2(0) NULL,
  GrantedBy nvarchar(64) NOT NULL,
  CreatedUtc datetime2(0) NOT NULL CONSTRAINT DF_POS365_UserPermissionOverride_Created DEFAULT SYSUTCDATETIME(),
  RevokedUtc datetime2(0) NULL,
  RevokedBy nvarchar(64) NULL
 );
 CREATE INDEX IX_POS365_UserPermissionOverride_User ON dbo.POS365_UserPermissionOverride(UserId,Code);
 CREATE TABLE dbo.POS365_UserWarehouse(
  UserId uniqueidentifier NOT NULL CONSTRAINT FK_POS365_UserWarehouse_User REFERENCES dbo.POS365_User(UserId),
  WarehouseId varchar(30) NOT NULL CONSTRAINT FK_POS365_UserWarehouse_Warehouse REFERENCES dbo.POS365_Warehouse(WarehouseId),
  CONSTRAINT PK_POS365_UserWarehouse PRIMARY KEY(UserId,WarehouseId)
 );
 ALTER TABLE dbo.POS365_User ADD
  Cedula nvarchar(30) NULL,
  HireDate date NULL,
  LastLoginUtc datetime2(0) NULL,
  MustChangePassword bit NOT NULL CONSTRAINT DF_POS365_User_MustChange DEFAULT(0),
  PinSalt varbinary(32) NULL,
  PinHash varbinary(32) NULL,
  PinFailedAttempts int NOT NULL CONSTRAINT DF_POS365_User_PinFailed DEFAULT(0),
  PinLockedUntil datetime2(0) NULL;
 CREATE TABLE dbo.POS365_Authorization(
  AuthorizationId uniqueidentifier NOT NULL CONSTRAINT PK_POS365_Authorization PRIMARY KEY,
  RequestedBy nvarchar(64) NOT NULL,
  AuthorizedBy nvarchar(64) NOT NULL,
  Code nvarchar(64) NOT NULL CONSTRAINT FK_POS365_Authorization_Permission REFERENCES dbo.POS365_Permission(Code),
  DocumentRef nvarchar(100) NULL,
  Detail nvarchar(1000) NULL,
  CreatedUtc datetime2(0) NOT NULL CONSTRAINT DF_POS365_Authorization_Created DEFAULT SYSUTCDATETIME(),
  ExpiresUtc datetime2(0) NOT NULL,
  UsedUtc datetime2(0) NULL,
  CONSTRAINT CK_POS365_Authorization_People CHECK(RequestedBy<>AuthorizedBy)
 );
 CREATE TABLE dbo.POS365_AuditLog(
  AuditId bigint IDENTITY(1,1) NOT NULL CONSTRAINT PK_POS365_AuditLog PRIMARY KEY,
  AtUtc datetime2(3) NOT NULL CONSTRAINT DF_POS365_AuditLog_At DEFAULT SYSUTCDATETIME(),
  Username nvarchar(64) NULL,
  UserId uniqueidentifier NULL,
  ProfileName nvarchar(100) NULL,
  Ip nvarchar(64) NULL,
  Module nvarchar(60) NOT NULL,
  Action nvarchar(80) NOT NULL,
  Document nvarchar(100) NULL,
  Detail nvarchar(1000) NULL,
  BeforeJson nvarchar(max) NULL,
  AfterJson nvarchar(max) NULL,
  AuthorizedBy nvarchar(64) NULL,
  Result nvarchar(10) NOT NULL CONSTRAINT CK_POS365_AuditLog_Result CHECK(Result IN(N'ok',N'denied',N'failed'))
 );
 CREATE INDEX IX_POS365_AuditLog_At ON dbo.POS365_AuditLog(AtUtc);
 CREATE INDEX IX_POS365_AuditLog_User ON dbo.POS365_AuditLog(Username,AtUtc);
 CREATE INDEX IX_POS365_AuditLog_Module ON dbo.POS365_AuditLog(Module,Action,AtUtc);
 EXEC(N'CREATE TRIGGER dbo.TR_POS365_AuditLog_AppendOnly ON dbo.POS365_AuditLog INSTEAD OF UPDATE, DELETE AS
  BEGIN
   SET NOCOUNT ON;
   THROW 51010, N''La bitácora solo admite filas nuevas: no se puede modificar ni borrar.'', 1;
  END');
 -- The 31 permissions of Facturación interna and the 3 of Usuarios y permisos (codes of the proposal).
 INSERT dbo.POS365_Permission(Code,Module,GroupName,Name,Risk,LimitKind,Authorizable,SortOrder) VALUES
  (N'fi.ver',N'Facturación interna',N'Acceso',N'Abrir Facturación interna',N'Bajo',NULL,0,1),
  (N'fi.historial',N'Facturación interna',N'Acceso',N'Consultar documentos anteriores e historial de movimientos',N'Bajo',NULL,0,2),
  (N'fi.factura.incluir',N'Facturación interna',N'Facturas',N'Crear y guardar facturas',N'Medio',NULL,0,3),
  (N'fi.factura.contado',N'Facturación interna',N'Facturas',N'Facturar de contado',N'Medio',NULL,0,4),
  (N'fi.factura.credito',N'Facturación interna',N'Facturas',N'Facturar a crédito',N'Alto',NULL,0,5),
  (N'fi.credito.sobre_limite',N'Facturación interna',N'Facturas',N'Crédito por encima del límite del cliente',N'Alto',NULL,1,6),
  (N'fi.credito.vencidas',N'Facturación interna',N'Facturas',N'Crédito a cliente con facturas vencidas',N'Alto',NULL,1,7),
  (N'fi.factura.modificar',N'Facturación interna',N'Facturas',N'Modificar una factura guardada',N'Alto',NULL,0,8),
  (N'fi.factura.anular',N'Facturación interna',N'Facturas',N'Anular una factura (Exclusión)',N'Alto','L4',1,9),
  (N'fi.factura.reenviar',N'Facturación interna',N'Facturas',N'Reimprimir y reenviar por correo o WhatsApp',N'Bajo',NULL,0,10),
  (N'fi.devolucion.incluir',N'Facturación interna',N'Devoluciones',N'Crear devoluciones',N'Alto','L4',1,11),
  (N'fi.devolucion.anular',N'Facturación interna',N'Devoluciones',N'Anular una devolución',N'Alto','L4',1,12),
  (N'fi.precio.lista',N'Facturación interna',N'Precios y descuentos',N'Usar otra lista de precios (Precio 2 a 10)',N'Medio',NULL,0,13),
  (N'fi.precio.modificar',N'Facturación interna',N'Precios y descuentos',N'Cambiar el precio de una línea',N'Alto','L3',1,14),
  (N'fi.precio.bajo_costo',N'Facturación interna',N'Precios y descuentos',N'Vender por debajo del costo',N'Alto',NULL,1,15),
  (N'fi.precio.cero',N'Facturación interna',N'Precios y descuentos',N'Facturar artículos con precio cero',N'Alto',NULL,0,16),
  (N'fi.descuento.linea',N'Facturación interna',N'Precios y descuentos',N'Descuento por línea',N'Alto','L1',1,17),
  (N'fi.descuento.adicional',N'Facturación interna',N'Precios y descuentos',N'Descuento adicional del documento (F9)',N'Alto','L2',1,18),
  (N'fi.existencia.negativa',N'Facturación interna',N'Artículos y existencias',N'Facturar sin existencia (inventario negativo)',N'Alto',NULL,0,19),
  (N'fi.linea.quitar',N'Facturación interna',N'Artículos y existencias',N'Quitar líneas ya agregadas',N'Medio',NULL,1,20),
  (N'fi.articulo.descripcion',N'Facturación interna',N'Artículos y existencias',N'Cambiar la descripción del artículo en la línea',N'Medio',NULL,0,21),
  (N'fi.articulo.inactivo',N'Facturación interna',N'Artículos y existencias',N'Facturar artículos inactivos',N'Medio',NULL,0,22),
  (N'fi.excel.cargar',N'Facturación interna',N'Artículos y existencias',N'Cargar líneas desde archivo Excel',N'Medio',NULL,0,23),
  (N'fi.compra.extraer',N'Facturación interna',N'Artículos y existencias',N'Extraer las líneas de una compra',N'Medio',NULL,0,24),
  (N'fi.documento.fecha',N'Facturación interna',N'Datos del documento',N'Cambiar fecha y despacho',N'Alto',NULL,0,25),
  (N'fi.documento.bodega',N'Facturación interna',N'Datos del documento',N'Facturar desde una bodega fuera de su alcance',N'Alto',NULL,0,26),
  (N'fi.documento.moneda',N'Facturación interna',N'Datos del documento',N'Cambiar moneda y tipo de cambio',N'Medio',NULL,0,27),
  (N'fi.documento.facturador',N'Facturación interna',N'Datos del documento',N'Poner otro facturador o vendedor',N'Medio',NULL,0,28),
  (N'fi.pago.pendiente',N'Facturación interna',N'Pagos',N'Guardar en Pendiente',N'Medio',NULL,0,29),
  (N'fi.pago.adelanto',N'Facturación interna',N'Pagos',N'Pagar con adelanto o cupón',N'Medio',NULL,0,30),
  (N'fi.autorizar',N'Facturación interna',N'Control',N'Autorizar acciones de otros con PIN',N'Alto',NULL,0,31),
  (N'sys.usuarios',N'Usuarios y permisos',N'Administración',N'Administrar usuarios (alta, cambios, claves, PIN, bajas)',N'Alto',NULL,0,101),
  (N'sys.permisos',N'Usuarios y permisos',N'Administración',N'Administrar perfiles, permisos y excepciones',N'Alto',NULL,0,102),
  (N'sys.bitacora',N'Usuarios y permisos',N'Administración',N'Consultar la bitácora',N'Medio',NULL,0,103);
 INSERT dbo.POS365_SchemaVersion(Version) VALUES(55);
END;
COMMIT;
