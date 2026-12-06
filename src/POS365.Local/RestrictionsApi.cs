using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

// Productos restringidos in SQL Server (schema 18), a port of the cloud manageProductRestrictions():
// per internal client (Contactos with "Cliente interno"), which products are blocked, with history.
// GET /products gives the catalog rows the screen filters (the screen's own catalog is not in SQL).
internal static class RestrictionsApi
{
    internal sealed record Change(string? Product,bool Blocked);
    internal sealed record SaveRequest(string? Client,string? Revision,string? Operation,Change[]? Changes);
    static async Task<object> State(SqlConnection db,SqlTransaction? tx,string client,int before,CancellationToken ct)
    {
        string revision="0";
        await using(var head=new SqlCommand("SELECT Revision FROM dbo.POS365_RestrictionHead WHERE Client=@client",db,tx))
        {
            head.Parameters.Add("@client",SqlDbType.NVarChar,200).Value=client;
            if(await head.ExecuteScalarAsync(ct) is string r)revision=r;
        }
        var entries=new List<object>();
        await using(var cmd=new SqlCommand("SELECT Product,Blocked,Code,Name,Changed,Author FROM dbo.POS365_ProductRestriction WHERE Client=@client",db,tx))
        {
            cmd.Parameters.Add("@client",SqlDbType.NVarChar,200).Value=client;
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
                entries.Add(new {product=rd.GetString(0),blocked=rd.GetBoolean(1),code=rd.GetString(2),name=rd.GetString(3),
                    changed=DateTime.SpecifyKind(rd.GetDateTime(4),DateTimeKind.Utc),author=rd.GetString(5)});
        }
        var history=new List<(int Id,object Row)>();
        await using(var cmd=new SqlCommand("""
            SELECT TOP(101) HistoryId,Product,Code,Name,Blocked,Changed,Author FROM dbo.POS365_ProductRestrictionHistory
            WHERE Client=@client AND HistoryId<@before ORDER BY HistoryId DESC
            """,db,tx))
        {
            cmd.Parameters.Add("@client",SqlDbType.NVarChar,200).Value=client;
            cmd.Parameters.Add("@before",SqlDbType.Int).Value=before;
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
                history.Add((rd.GetInt32(0),new {id=rd.GetInt32(0),product=rd.GetString(1),code=rd.GetString(2),name=rd.GetString(3),blocked=rd.GetBoolean(4),
                    changed=DateTime.SpecifyKind(rd.GetDateTime(5),DateTimeKind.Utc),author=rd.GetString(6)}));
        }
        return new {client,revision,entries,history=history.Take(100).Select(h=>h.Row),next=history.Count>100?history[99].Id:(int?)null};
    }
    // An internal client is an active, saved contact whose "esClienteInterno" box is checked.
    internal static async Task<bool> InternalClient(SqlConnection db,SqlTransaction tx,string client,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("SELECT RecordJson FROM dbo.POS365_Contact WHERE ContactId=@id AND IsActive=1 AND Status='saved'",db,tx);
        cmd.Parameters.Add("@id",SqlDbType.NVarChar,100).Value=client;
        if(await cmd.ExecuteScalarAsync(ct) is not string json)return false;
        return JsonNode.Parse(json)?["fields"] is JsonArray fields&&fields.OfType<JsonArray>().Any(f=>f.Count>=3&&f[0]?.ToString()=="esClienteInterno"&&f[2] is JsonValue v&&v.TryGetValue<bool>(out var b)&&b);
    }
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/restrictions").RequireAuthorization();
        group.MapGet("/products",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                // Same labels as purchaseSupplierLabel() / articleManufacturerLabel(): "code · name" of the contact.
                var contacts=new Dictionary<string,string>(StringComparer.Ordinal);
                await using(var cmd=new SqlCommand("SELECT ContactId,Code,Name,Cedula FROM dbo.POS365_Contact",db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        var label=rd.GetString(1)+" · "+rd.GetString(2);
                        foreach(var key in new[]{rd.GetString(0),rd.GetString(1),rd.GetString(2),rd.GetString(3)})if(key.Length>0)contacts.TryAdd(key,label);
                    }
                var items=new List<string[]>();
                await using(var cmd=new SqlCommand("""
                    SELECT p.ProductId,CASE WHEN p.Barcode<>N'' THEN p.Barcode ELSE p.Code END,p.Name,
                           MAX(CASE WHEN f.FieldName=N'proveedor' THEN f.FieldValue END),MAX(CASE WHEN f.FieldName=N'fabricante' THEN f.FieldValue END),
                           MAX(CASE WHEN f.FieldName=N'categoria1' THEN f.FieldValue END),MAX(CASE WHEN f.FieldName=N'categoria2' THEN f.FieldValue END),
                           MAX(CASE WHEN f.FieldName=N'categoria3' THEN f.FieldValue END),MAX(CASE WHEN f.FieldName=N'categoria4' THEN f.FieldValue END)
                    FROM dbo.POS365_Product p
                    LEFT JOIN dbo.POS365_ProductField f ON f.ProductId=p.ProductId AND f.Section=N'General'
                        AND f.FieldName IN(N'proveedor',N'fabricante',N'categoria1',N'categoria2',N'categoria3',N'categoria4')
                    WHERE p.DeletedAt IS NULL
                    GROUP BY p.ProductId,p.Barcode,p.Code,p.Name
                    ORDER BY p.Name
                    """,db){CommandTimeout=120})
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        string F(int i)=>rd.IsDBNull(i)?"":rd.GetString(i).Trim();
                        var supplier=F(3);var manufacturer=F(4);
                        string Category(int i)=>F(i).Length>0?F(i):"Sin asignar";
                        items.Add([rd.GetGuid(0).ToString(),F(1),F(2),
                            contacts.TryGetValue(supplier,out var s)?s:supplier.Length>0?supplier:"Sin asignar",
                            contacts.TryGetValue(manufacturer,out var m)?m:manufacturer.Length>0?manufacturer:"Sin asignar",
                            Category(5),Category(6),Category(7),Category(8)]);
                    }
                return Results.Ok(new {items});
            }catch(SqlException ex){app.Logger.LogWarning("Restrictions products SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo consultar el catálogo de artículos."},statusCode:503);}
        });
        group.MapGet("",async Task<IResult> (string? client,int? before,CancellationToken ct)=>{
            if(string.IsNullOrEmpty(client)||client.Length>200)return Results.BadRequest(new {error="Seleccione un cliente."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                return Results.Ok(await State(db,null,client,before is >0?before.Value:int.MaxValue,ct));
            }catch(SqlException ex){app.Logger.LogWarning("Restrictions GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar las restricciones. Inicialice el esquema 18."},statusCode:503);}
        });
        group.MapPost("",async Task<IResult> (SaveRequest body,HttpContext context,CancellationToken ct)=>{
            if(body.Client is not {Length:>0 and <=200}||body.Revision is not {Length:<=36}||body.Operation is null||!Guid.TryParse(body.Operation,out _)||body.Operation.Length!=36||
               body.Changes is null||body.Changes.Length is 0 or >15000||body.Changes.Any(c=>c is null||c.Product is not {Length:>0 and <=200})||
               body.Changes.Select(c=>c.Product).Distinct().Count()!=body.Changes.Length)
                return Results.BadRequest(new {error="Revise el cliente y los cambios seleccionados."});
            var user=context.User.Identity?.Name??"";
            var payload=JsonSerializer.Serialize(body);
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                await using(var old=new SqlCommand("SELECT Request,Author FROM dbo.POS365_RestrictionOperation WITH (UPDLOCK,HOLDLOCK) WHERE OperationId=@op",db,tx))
                {
                    old.Parameters.Add("@op",SqlDbType.NVarChar,36).Value=body.Operation;
                    await using var rd=await old.ExecuteReaderAsync(ct);
                    if(await rd.ReadAsync(ct))
                    {
                        var same=rd.GetString(0)==payload&&rd.GetString(1)==user;rd.Close();
                        return same?Results.Ok(await State(db,tx,body.Client,int.MaxValue,ct)):Results.Conflict(new {error="Este intento corresponde a otros cambios."});
                    }
                }
                if(!await InternalClient(db,tx,body.Client,ct))return Results.BadRequest(new {error="Seleccione un cliente interno existente y activo."});
                string revision="0";
                await using(var head=new SqlCommand("SELECT Revision FROM dbo.POS365_RestrictionHead WITH (UPDLOCK,HOLDLOCK) WHERE Client=@client",db,tx))
                {
                    head.Parameters.Add("@client",SqlDbType.NVarChar,200).Value=body.Client;
                    if(await head.ExecuteScalarAsync(ct) is string r)revision=r;
                }
                if(revision!=body.Revision)return Results.Conflict(new {error="Otro usuario cambió las restricciones o el catálogo. Recargue y revise antes de guardar."});
                // Every product must still exist; code and name are kept as they are now.
                var products=new Dictionary<string,(string Code,string Name)>();
                foreach(var chunk in body.Changes.Select(c=>c.Product!).Chunk(1000))
                {
                    var ids=chunk.Select(x=>Guid.TryParse(x,out var g)?g:Guid.Empty).Where(g=>g!=Guid.Empty).ToArray();
                    if(ids.Length==0)continue;
                    await using var cmd=new SqlCommand("SELECT ProductId,CASE WHEN Barcode<>N'' THEN Barcode ELSE Code END,Name FROM dbo.POS365_Product WHERE DeletedAt IS NULL AND ProductId IN ("+
                        string.Join(',',ids.Select((_,i)=>"@p"+i))+")",db,tx);
                    for(var i=0;i<ids.Length;i++)cmd.Parameters.Add("@p"+i,SqlDbType.UniqueIdentifier).Value=ids[i];
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))products[rd.GetGuid(0).ToString()]=(rd.GetString(1),rd.GetString(2));
                }
                if(body.Changes.Any(c=>!products.ContainsKey(c.Product!)))return Results.Conflict(new {error="Hay artículos que ya no existen. Actualice el catálogo."});
                var current=new Dictionary<string,bool>();
                await using(var cmd=new SqlCommand("SELECT Product,Blocked FROM dbo.POS365_ProductRestriction WITH (UPDLOCK,HOLDLOCK) WHERE Client=@client",db,tx))
                {
                    cmd.Parameters.Add("@client",SqlDbType.NVarChar,200).Value=body.Client;
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))current[rd.GetString(0)]=rd.GetBoolean(1);
                }
                var now=DateTime.UtcNow;
                foreach(var change in body.Changes)
                {
                    // Like the original, only real changes enter the history and the current state.
                    if((current.TryGetValue(change.Product!,out var was)&&was)==change.Blocked)continue;
                    var (code,name)=products[change.Product!];
                    await using var save=new SqlCommand("""
                        INSERT dbo.POS365_ProductRestrictionHistory(Operation,Client,Product,Code,Name,Blocked,Changed,Author)
                        VALUES(@op,@client,@product,@code,@name,@blocked,@changed,@user);
                        UPDATE dbo.POS365_ProductRestriction SET Blocked=@blocked,Code=@code,Name=@name,Changed=@changed,Author=@user WHERE Client=@client AND Product=@product;
                        IF @@ROWCOUNT=0 INSERT dbo.POS365_ProductRestriction(Client,Product,Blocked,Code,Name,Changed,Author) VALUES(@client,@product,@blocked,@code,@name,@changed,@user);
                        """,db,tx);
                    save.Parameters.Add("@op",SqlDbType.NVarChar,36).Value=body.Operation;save.Parameters.Add("@client",SqlDbType.NVarChar,200).Value=body.Client;
                    save.Parameters.Add("@product",SqlDbType.NVarChar,200).Value=change.Product;save.Parameters.Add("@code",SqlDbType.NVarChar,200).Value=code;
                    save.Parameters.Add("@name",SqlDbType.NVarChar,1000).Value=name;save.Parameters.Add("@blocked",SqlDbType.Bit).Value=change.Blocked;
                    save.Parameters.Add("@changed",SqlDbType.DateTime2).Value=now;save.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=user;
                    await save.ExecuteNonQueryAsync(ct);
                }
                await using(var finish=new SqlCommand("""
                    INSERT dbo.POS365_RestrictionOperation(OperationId,Client,Request,Author) VALUES(@op,@client,@request,@user);
                    UPDATE dbo.POS365_RestrictionHead SET Revision=@op WHERE Client=@client;
                    IF @@ROWCOUNT=0 INSERT dbo.POS365_RestrictionHead(Client,Revision) VALUES(@client,@op);
                    """,db,tx))
                {
                    finish.Parameters.Add("@op",SqlDbType.NVarChar,36).Value=body.Operation;finish.Parameters.Add("@client",SqlDbType.NVarChar,200).Value=body.Client;
                    finish.Parameters.Add("@request",SqlDbType.NVarChar,-1).Value=payload;finish.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=user;
                    await finish.ExecuteNonQueryAsync(ct);
                }
                var state=await State(db,tx,body.Client,int.MaxValue,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(state);
            }catch(SqlException ex){app.Logger.LogWarning("Restrictions POST SQL {Number}",ex.Number);return Results.Json(new {error="No se guardaron las restricciones en SQL. Inicialice el esquema 18."},statusCode:503);}
        });
    }
}
