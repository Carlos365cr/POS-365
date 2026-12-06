using System.Data;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

// Riesgo de hurto in SQL Server (schema 23). GET returns the SQL catalog the screen searches
// (codes, name, supplier code) with each product's classification; POST saves classifications or
// annuls the follow-up of several products at once and writes one history row per product.
internal static class TheftRiskApi
{
    internal sealed record Update(Guid ProductId,string? Level,string? Note,bool Active);
    internal sealed record Request(Update[]? Updates);
    internal sealed record Status(bool Suspended);
    static readonly string[] Levels=["low","medium","high"];
    // An administrator can suspend the module for a while; the switch is kept in POS365_AppState.
    const string StatusKey="theftRiskStatus";
    static async Task<bool> Suspended(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("SELECT Json FROM dbo.POS365_AppState WHERE StateKey=@key",db,tx);
        cmd.Parameters.Add("@key",SqlDbType.VarChar,50).Value=StatusKey;
        return await cmd.ExecuteScalarAsync(ct) is string json&&JsonNode.Parse(json)?["suspended"]?.GetValue<bool>()==true;
    }
    static string Iso(DateTime d)=>DateTime.SpecifyKind(d,DateTimeKind.Utc).ToString("O");
    static JsonObject Risk(SqlDataReader r,int i)=>new(){["level"]=r.GetString(i),["note"]=r.GetString(i+1),["reviewedAt"]=Iso(r.GetDateTime(i+2)),["active"]=r.GetBoolean(i+3),
        ["annulledAt"]=r.IsDBNull(i+4)?null:Iso(r.GetDateTime(i+4))};
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/theft-risk").RequireAuthorization();
        group.MapGet("",async Task<IResult> (HttpContext context,CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var codes=new Dictionary<Guid,JsonArray>();
                await using(var cmd=new SqlCommand("SELECT i.ProductId,i.Identifier FROM dbo.POS365_ProductIdentifier i JOIN dbo.POS365_Product p ON p.ProductId=i.ProductId WHERE i.Identifier COLLATE DATABASE_DEFAULT<>p.Code COLLATE DATABASE_DEFAULT AND i.Identifier COLLATE DATABASE_DEFAULT<>p.Barcode COLLATE DATABASE_DEFAULT",db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct)){var id=rd.GetGuid(0);if(!codes.TryGetValue(id,out var list))codes[id]=list=new JsonArray();list.Add(rd.GetString(1));}
                var references=new Dictionary<Guid,string>();
                await using(var cmd=new SqlCommand("SELECT ProductId,LTRIM(RTRIM(FieldValue)) FROM dbo.POS365_ProductField WHERE Section=N'General' AND FieldName=N'referencia' ORDER BY ProductId,FieldIndex",db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))references.TryAdd(rd.GetGuid(0),rd.GetString(1));
                var products=new JsonArray();
                await using(var cmd=new SqlCommand("""
                    SELECT p.ProductId,p.Code,p.Barcode,p.Name,r.[Level],r.Note,r.ReviewedAt,r.Active,r.AnnulledAt
                    FROM dbo.POS365_Product p LEFT JOIN dbo.POS365_TheftRisk r ON r.ProductId=p.ProductId
                    WHERE p.DeletedAt IS NULL
                    ORDER BY p.Name
                    """,db){CommandTimeout=120})
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        var id=rd.GetGuid(0);
                        products.Add(new JsonArray(id.ToString(),rd.GetString(1),rd.GetString(2),rd.GetString(3),codes.TryGetValue(id,out var c)?c:new JsonArray(),
                            references.TryGetValue(id,out var reference)?reference:"",rd.IsDBNull(4)?null:Risk(rd,4)));
                    }
                var suspended=await Suspended(db,null,ct);
                return Results.Text(new JsonObject{["products"]=products,["suspended"]=suspended,["canToggle"]=context.User.IsInRole("Admin")}.ToJsonString(),"application/json");
            }catch(SqlException ex){app.Logger.LogWarning("TheftRisk GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo consultar Riesgo de hurto. Inicialice el esquema 23."},statusCode:503);}
        });
        // Active=true saves Alto, Medio or Bajo with a new review date. Active=false annuls the follow-up
        // and keeps the last level, note and review date (a product never classified stays Sin clasificar).
        group.MapPost("",async Task<IResult> (Request req,HttpContext context,CancellationToken ct)=>{
            var updates=req.Updates??[];
            if(updates.Length is 0 or >20000||updates.Select(u=>u.ProductId).Distinct().Count()!=updates.Length)return Results.BadRequest(new {error="Elegí al menos un artículo, sin repetirlo."});
            foreach(var u in updates)
                if(u.Active&&(!Levels.Contains(u.Level)||(u.Note??"").Trim().Length>600))
                    return Results.BadRequest(new {error="Elegí Alto, Medio o Bajo para cada artículo pendiente (motivo de 600 caracteres como máximo)."});
            var user=context.User.Identity?.Name??"";
            if(user.Length is <1 or >256)return Results.Forbid();
            var rows=new DataTable();
            rows.Columns.Add("ProductId",typeof(Guid));rows.Columns.Add("Level",typeof(string));rows.Columns.Add("Note",typeof(string));rows.Columns.Add("Active",typeof(bool));
            foreach(var u in updates)rows.Rows.Add(u.ProductId,u.Active?u.Level:"",u.Active?(u.Note??"").Trim():"",u.Active);
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(ct);
                await using(var lk=new SqlCommand("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.TheftRisk',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @r;",db,tx))
                    if(Convert.ToInt32(await lk.ExecuteScalarAsync(ct))<0)return Results.Conflict(new {error="Otra clasificación se está guardando. Reintente."});
                if(await Suspended(db,tx,ct))return Results.Conflict(new {error="Riesgo de hurto está suspendido. Un administrador debe activarlo."});
                await using(var create=new SqlCommand("CREATE TABLE #u(ProductId uniqueidentifier NOT NULL PRIMARY KEY,[Level] varchar(12) NOT NULL,Note nvarchar(600) NOT NULL,Active bit NOT NULL);",db,tx))
                    await create.ExecuteNonQueryAsync(ct);
                using(var bulk=new SqlBulkCopy(db,SqlBulkCopyOptions.Default,tx){DestinationTableName="#u"})
                    await bulk.WriteToServerAsync(rows,ct);
                await using var cmd=new SqlCommand("""
                    IF EXISTS(SELECT 1 FROM #u u WHERE NOT EXISTS(SELECT 1 FROM dbo.POS365_Product p WHERE p.ProductId=u.ProductId AND p.DeletedAt IS NULL)) THROW 51023,'Producto inexistente',1;
                    DECLARE @now datetime2=SYSUTCDATETIME();
                    UPDATE r SET [Level]=CASE WHEN u.Active=1 THEN u.[Level] ELSE r.[Level] END,Note=CASE WHEN u.Active=1 THEN u.Note ELSE r.Note END,
                           ReviewedAt=CASE WHEN u.Active=1 THEN @now ELSE r.ReviewedAt END,Active=u.Active,AnnulledAt=CASE WHEN u.Active=1 THEN NULL ELSE @now END,
                           UpdatedAt=@now,UpdatedBy=@user
                    FROM dbo.POS365_TheftRisk r JOIN #u u ON u.ProductId=r.ProductId;
                    INSERT dbo.POS365_TheftRisk(ProductId,[Level],Note,ReviewedAt,Active,AnnulledAt,UpdatedAt,UpdatedBy)
                    SELECT u.ProductId,CASE WHEN u.Active=1 THEN u.[Level] ELSE 'unclassified' END,u.Note,@now,u.Active,CASE WHEN u.Active=1 THEN NULL ELSE @now END,@now,@user
                    FROM #u u WHERE NOT EXISTS(SELECT 1 FROM dbo.POS365_TheftRisk r WHERE r.ProductId=u.ProductId);
                    INSERT dbo.POS365_TheftRiskHistory(ProductId,[Level],Note,Active,ChangedAt,ChangedBy)
                    SELECT r.ProductId,r.[Level],r.Note,r.Active,@now,@user FROM dbo.POS365_TheftRisk r JOIN #u u ON u.ProductId=r.ProductId;
                    SELECT r.ProductId,r.[Level],r.Note,r.ReviewedAt,r.Active,r.AnnulledAt FROM dbo.POS365_TheftRisk r JOIN #u u ON u.ProductId=r.ProductId;
                    """,db,tx);
                cmd.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=user;
                var saved=new JsonArray();
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))saved.Add(new JsonObject{["productId"]=rd.GetGuid(0).ToString(),["risk"]=Risk(rd,1)});
                await tx.CommitAsync(ct);
                return Results.Text(new JsonObject{["saved"]=saved}.ToJsonString(),"application/json");
            }catch(SqlException ex) when(ex.Number==51023){return Results.Conflict(new {error="Un artículo ya no existe. Actualice la lista."});}
            catch(SqlException ex){app.Logger.LogWarning("TheftRisk POST SQL {Number}",ex.Number);return Results.Json(new {error="No se guardó la clasificación en SQL. Inicialice el esquema 23."},statusCode:503);}
        });
        // Suspend or activate the module. Takes the same lock as saving, so no save slips past a suspension.
        group.MapPost("/status",async Task<IResult> (Status req,HttpContext context,CancellationToken ct)=>{
            var user=context.User.Identity?.Name??"";
            if(user.Length is <1 or >256)return Results.Forbid();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(ct);
                await using(var lk=new SqlCommand("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.TheftRisk',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @r;",db,tx))
                    if(Convert.ToInt32(await lk.ExecuteScalarAsync(ct))<0)return Results.Conflict(new {error="Otra clasificación se está guardando. Reintente."});
                await using(var cmd=new SqlCommand("""
                    IF EXISTS(SELECT 1 FROM dbo.POS365_AppState WHERE StateKey=@key)
                     UPDATE dbo.POS365_AppState SET Json=@json,Revision=Revision+1,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user WHERE StateKey=@key;
                    ELSE
                     INSERT dbo.POS365_AppState(StateKey,Json,Revision,UpdatedAt,UpdatedBy) VALUES(@key,@json,1,SYSUTCDATETIME(),@user);
                    """,db,tx))
                {
                    cmd.Parameters.Add("@key",SqlDbType.VarChar,50).Value=StatusKey;
                    cmd.Parameters.Add("@json",SqlDbType.NVarChar,-1).Value=new JsonObject{["suspended"]=req.Suspended}.ToJsonString();
                    cmd.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=user;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new {suspended=req.Suspended});
            }catch(SqlException ex){app.Logger.LogWarning("TheftRisk status SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo cambiar el estado de Riesgo de hurto en SQL."},statusCode:503);}
        }).RequireAuthorization(p=>p.RequireRole("Admin"));
    }
}
