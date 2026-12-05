using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

// Bodegas of the original screen in SQL Server (schema 15): the fixed warehouse list with its
// editable display name and active flag. Revision guards concurrent edits. Code (schema 43) is the fixed
// ID shown on screen (BOG01 = Bodega principal); it never changes.
internal static class WarehousesApi
{
    internal sealed record Change(string? Name,bool Active,int Revision);
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/warehouses").RequireAuthorization();
        async Task<List<object>> All(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
        {
            var items=new List<object>();
            await using var cmd=new SqlCommand("SELECT WarehouseId,[Key],DefaultName,Name,IsActive,Revision,Code FROM dbo.POS365_Warehouse ORDER BY Code",db,tx);
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
                items.Add(new {id=rd.GetString(0),key=rd.GetString(1),defaultName=rd.GetString(2),name=rd.GetString(3),active=rd.GetBoolean(4),revision=rd.GetInt32(5),code=rd.GetString(6)});
            return items;
        }
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                return Results.Ok(new {items=await All(db,null,ct)});
            }catch(SqlException ex){app.Logger.LogWarning("Warehouses GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar las bodegas. Inicialice el esquema 15."},statusCode:503);}
        });
        group.MapPut("/{id}",async Task<IResult> (string id,Change change,HttpContext context,CancellationToken ct)=>{
            var name=change.Name?.Trim()??"";
            if(name.Length is <1 or >60)return Results.BadRequest(new {error="Ingrese un nombre único para la bodega."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var names=new List<(string Id,string Name,int Revision)>();
                await using(var read=new SqlCommand("SELECT WarehouseId,Name,Revision FROM dbo.POS365_Warehouse WITH (UPDLOCK,HOLDLOCK)",db,tx))
                await using(var rd=await read.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))names.Add((rd.GetString(0),rd.GetString(1),rd.GetInt32(2)));
                var current=names.FirstOrDefault(w=>w.Id==id);
                if(current.Id is null)return Results.NotFound(new {error="Bodega no encontrada."});
                if(current.Revision!=change.Revision)return Results.Conflict(new {error="Otro usuario cambió esta bodega. Actualice la pantalla."});
                // Same rule as the original: names are unique ignoring case and accents.
                var compare=CultureInfo.GetCultureInfo("es-CR").CompareInfo;
                if(names.Any(w=>w.Id!=id&&compare.Compare(w.Name,name,CompareOptions.IgnoreCase|CompareOptions.IgnoreNonSpace)==0))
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
