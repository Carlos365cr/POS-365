using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

// Bodegas of the original screen in SQL Server (schema 15): the fixed warehouse list with its
// editable display name and active flag. Revision guards concurrent edits. Code (schema 43) is the fixed
// ID shown on screen (BOG01 = Bodega principal); it never changes. Schema 44: new warehouses take the next
// consecutive ID and a 0-unit stock row for every article, and a warehouse with no stock can be removed: its row stays in SQL (DeletedAt) for the history.
internal static class WarehousesApi
{
    internal sealed record Change(string? Name,bool Active,int Revision);
    internal sealed record NewWarehouse(string? Name);
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/warehouses").RequireAuthorization();
        async Task<List<object>> All(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
        {
            var items=new List<object>();
            await using var cmd=new SqlCommand("SELECT WarehouseId,[Key],DefaultName,Name,IsActive,Revision,Code,CAST(CASE WHEN DeletedAt IS NULL THEN 0 ELSE 1 END AS bit) FROM dbo.POS365_Warehouse ORDER BY Code",db,tx);
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
                items.Add(new {id=rd.GetString(0),key=rd.GetString(1),defaultName=rd.GetString(2),name=rd.GetString(3),active=rd.GetBoolean(4),revision=rd.GetInt32(5),code=rd.GetString(6),deleted=rd.GetBoolean(7)});
            return items;
        }
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                return Results.Ok(new {items=await All(db,null,ct)});
            }catch(SqlException ex){app.Logger.LogWarning("Warehouses GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar las bodegas. Inicialice el esquema 15."},statusCode:503);}
        });
        static bool SameName(string a,string b)=>CultureInfo.GetCultureInfo("es-CR").CompareInfo.Compare(a,b,CompareOptions.IgnoreCase|CompareOptions.IgnoreNonSpace)==0;
        // Agregar bodega: the next consecutive ID (BOG05, BOG06...), counting removed ones so an ID is never reused.
        group.MapPost("",async Task<IResult> (NewWarehouse body,HttpContext context,CancellationToken ct)=>{
            var name=body.Name?.Trim()??"";
            if(name.Length is <1 or >60)return Results.BadRequest(new {error="Ingrese un nombre único para la bodega."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var rows=new List<(string Id,string Name,string Code,int Sort,bool Deleted)>();
                await using(var read=new SqlCommand("SELECT WarehouseId,Name,Code,SortOrder,CAST(CASE WHEN DeletedAt IS NULL THEN 0 ELSE 1 END AS bit) FROM dbo.POS365_Warehouse WITH (UPDLOCK,HOLDLOCK)",db,tx))
                await using(var rd=await read.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))rows.Add((rd.GetString(0),rd.GetString(1),rd.GetString(2),rd.GetInt32(3),rd.GetBoolean(4)));
                if(rows.Any(w=>!w.Deleted&&SameName(w.Name,name)))return Results.Conflict(new {error="Ingrese un nombre único para la bodega."});
                var next=rows.Select(w=>int.Parse(w.Code[3..],CultureInfo.InvariantCulture)).DefaultIfEmpty(0).Max()+1;
                if(next>99)return Results.Conflict(new {error="Ya se usaron todos los ID de bodega (hasta BOG99)."});
                var number=rows.Select(w=>int.TryParse(w.Id.Replace("ID-BODEGA-",""),NumberStyles.None,CultureInfo.InvariantCulture,out var n)?n:0).DefaultIfEmpty(0).Max()+1;
                var code="BOG"+next.ToString("00",CultureInfo.InvariantCulture);
                await using(var add=new SqlCommand("INSERT dbo.POS365_Warehouse(WarehouseId,[Key],DefaultName,Name,IsActive,SortOrder,Revision,UpdatedAt,UpdatedBy,Code) VALUES(@id,@code,@name,@name,1,@sort,1,SYSUTCDATETIME(),@user,@code)",db,tx))
                {
                    add.Parameters.Add("@id",SqlDbType.VarChar,30).Value="ID-BODEGA-"+number.ToString("000",CultureInfo.InvariantCulture);
                    add.Parameters.Add("@code",SqlDbType.VarChar,5).Value=code;
                    add.Parameters.Add("@name",SqlDbType.NVarChar,60).Value=name;
                    add.Parameters.Add("@sort",SqlDbType.Int).Value=rows.Select(w=>w.Sort).DefaultIfEmpty(0).Max()+1;
                    add.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=context.User.Identity?.Name??"";
                    await add.ExecuteNonQueryAsync(ct);
                }
                // The new warehouse starts with its inventory: one row with 0 units for every article.
                int rows0;
                await using(var stock=new SqlCommand("INSERT dbo.POS365_ProductStock(ProductId,Warehouse,Quantity) SELECT p.ProductId,@code,0 FROM dbo.POS365_Product p WHERE p.DeletedAt IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.POS365_ProductStock s WHERE s.ProductId=p.ProductId AND s.Warehouse=@code)",db,tx){CommandTimeout=120})
                {
                    stock.Parameters.Add("@code",SqlDbType.NVarChar,200).Value=code;
                    rows0=await stock.ExecuteNonQueryAsync(ct);
                }
                var items=await All(db,tx,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {items,code,articles=rows0});
            }catch(SqlException ex){app.Logger.LogWarning("Warehouses POST SQL {Number}",ex.Number);return Results.Json(new {error="No se agregó la bodega en SQL. Inicialice el esquema 44."},statusCode:503);}
        });
        // Eliminar bodega: only when every product has 0 units in it, never the Bodega principal nor the POS
        // billing warehouse. The row is kept (DeletedAt) so purchases, sales and stock history still name it.
        group.MapPost("/{id}/delete",async Task<IResult> (string id,Change change,HttpContext context,CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                string? key=null;int revision=0;bool deleted=false;
                await using(var read=new SqlCommand("SELECT [Key],Revision,CAST(CASE WHEN DeletedAt IS NULL THEN 0 ELSE 1 END AS bit) FROM dbo.POS365_Warehouse WITH (UPDLOCK,HOLDLOCK) WHERE WarehouseId=@id",db,tx))
                {
                    read.Parameters.Add("@id",SqlDbType.VarChar,30).Value=id;
                    await using var rd=await read.ExecuteReaderAsync(ct);
                    if(await rd.ReadAsync(ct)){key=rd.GetString(0);revision=rd.GetInt32(1);deleted=rd.GetBoolean(2);}
                }
                if(key is null||deleted)return Results.NotFound(new {error="Bodega no encontrada."});
                if(revision!=change.Revision)return Results.Conflict(new {error="Otro usuario cambió esta bodega. Actualice la pantalla."});
                if(id=="ID-BODEGA-002")return Results.Conflict(new {error="La bodega principal no se puede eliminar."});
                await using(var cfg=new SqlCommand("SELECT Json FROM dbo.POS365_AppState WHERE StateKey='configuration'",db,tx))
                    if(await cfg.ExecuteScalarAsync(ct) is string json)
                    {
                        string billing="";
                        try{billing=System.Text.Json.Nodes.JsonNode.Parse(json)?["posWarehouse"]?.GetValue<string>()??"";}catch(Exception e) when (e is System.Text.Json.JsonException or InvalidOperationException){}
                        if(billing==key)return Results.Conflict(new {error="Es la bodega de facturación POS. Cambie primero la bodega en Configuración → Facturación."});
                    }
                int withStock;
                await using(var stock=new SqlCommand("SELECT COUNT(*) FROM dbo.POS365_ProductStock WITH (UPDLOCK,HOLDLOCK) WHERE Warehouse=@key AND Quantity<>0",db,tx))
                {
                    stock.Parameters.Add("@key",SqlDbType.NVarChar,120).Value=key;
                    withStock=(int)(await stock.ExecuteScalarAsync(ct))!;
                }
                if(withStock>0)return Results.Conflict(new {error=$"No se puede eliminar: {withStock} artículo(s) tienen existencia en esta bodega. Debe quedar en 0."});
                await using(var save=new SqlCommand("UPDATE dbo.POS365_Warehouse SET IsActive=0,DeletedAt=SYSUTCDATETIME(),DeletedBy=@user,Revision=Revision+1,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user WHERE WarehouseId=@id",db,tx))
                {
                    save.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=context.User.Identity?.Name??"";
                    save.Parameters.Add("@id",SqlDbType.VarChar,30).Value=id;
                    await save.ExecuteNonQueryAsync(ct);
                }
                var items=await All(db,tx,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {items});
            }catch(SqlException ex){app.Logger.LogWarning("Warehouses DELETE SQL {Number}",ex.Number);return Results.Json(new {error="No se eliminó la bodega en SQL. Inicialice el esquema 44."},statusCode:503);}
        });
        group.MapPut("/{id}",async Task<IResult> (string id,Change change,HttpContext context,CancellationToken ct)=>{
            var name=change.Name?.Trim()??"";
            if(name.Length is <1 or >60)return Results.BadRequest(new {error="Ingrese un nombre único para la bodega."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var names=new List<(string Id,string Name,int Revision)>();
                // Removed warehouses keep their row but no longer count here, and cannot be edited.
                await using(var read=new SqlCommand("SELECT WarehouseId,Name,Revision FROM dbo.POS365_Warehouse WITH (UPDLOCK,HOLDLOCK) WHERE DeletedAt IS NULL",db,tx))
                await using(var rd=await read.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))names.Add((rd.GetString(0),rd.GetString(1),rd.GetInt32(2)));
                var current=names.FirstOrDefault(w=>w.Id==id);
                if(current.Id is null)return Results.NotFound(new {error="Bodega no encontrada."});
                if(current.Revision!=change.Revision)return Results.Conflict(new {error="Otro usuario cambió esta bodega. Actualice la pantalla."});
                // Same rule as the original: names are unique ignoring case and accents.
                if(names.Any(w=>w.Id!=id&&SameName(w.Name,name)))
                    return Results.Conflict(new {error="Ingrese un nombre único para la bodega."});
                await using(var save=new SqlCommand("UPDATE dbo.POS365_Warehouse SET Name=@name,IsActive=@active,Revision=Revision+1,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user WHERE WarehouseId=@id",db,tx))
                {
                    save.Parameters.Add("@name",SqlDbType.NVarChar,60).Value=name;
                    save.Parameters.Add("@active",SqlDbType.Bit).Value=change.Active;
                    save.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=context.User.Identity?.Name??"";
                    save.Parameters.Add("@id",SqlDbType.VarChar,30).Value=id;
                    await save.ExecuteNonQueryAsync(ct);
                }
                var items=await All(db,tx,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {items});
            }catch(SqlException ex){app.Logger.LogWarning("Warehouses PUT SQL {Number}",ex.Number);return Results.Json(new {error="No se guardó la bodega en SQL. Inicialice el esquema 15."},statusCode:503);}
        });
    }
}
