using System.Data;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

// Screen documents in SQL Server (schema 19) that the original kept in its cloud snapshot:
// Encuestas (questions, totals and answers), Configuracion (cost, billing, prices, themes) and the
// Encabezado de empresa. GET returns the document and its revision; PUT replaces it only when the
// revision sent is the current one (409 otherwise, so the screen reloads instead of overwriting).
internal static class AppStateApi
{
    internal sealed record Change(int Revision,JsonNode? Value);
    static readonly Dictionary<string,int> Keys=new(StringComparer.Ordinal){["surveys"]=20_000_000,["configuration"]=200_000,["companyHeader"]=8_000_000};
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/app-state").RequireAuthorization();
        group.MapGet("/{key}",async Task<IResult> (string key,CancellationToken ct)=>{
            if(!Keys.ContainsKey(key))return Results.NotFound(new {error="Documento no migrado."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var cmd=new SqlCommand("SELECT Json,Revision FROM dbo.POS365_AppState WHERE StateKey=@key",db);
                cmd.Parameters.Add("@key",SqlDbType.VarChar,50).Value=key;
                await using var rd=await cmd.ExecuteReaderAsync(ct);
                if(!await rd.ReadAsync(ct))return Results.Ok(new {key,value=(JsonNode?)null,revision=0});
                return Results.Ok(new {key,value=JsonNode.Parse(rd.GetString(0)),revision=rd.GetInt32(1)});
            }catch(SqlException ex){app.Logger.LogWarning("AppState GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo consultar SQL Server. Inicialice el esquema 19."},statusCode:503);}
        });
        group.MapPut("/{key}",async Task<IResult> (string key,Change change,HttpContext context,CancellationToken ct)=>{
            if(!Keys.TryGetValue(key,out var max))return Results.NotFound(new {error="Documento no migrado."});
            if(change.Value is not JsonObject value)return Results.BadRequest(new {error="El documento no es válido."});
            var json=value.ToJsonString();
            if(json.Length>max)return Results.BadRequest(new {error="El documento supera el tamaño permitido."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                int? current=null;
                await using(var read=new SqlCommand("SELECT Revision FROM dbo.POS365_AppState WITH (UPDLOCK,HOLDLOCK) WHERE StateKey=@key",db,tx))
                {
                    read.Parameters.Add("@key",SqlDbType.VarChar,50).Value=key;
                    if(await read.ExecuteScalarAsync(ct) is int r)current=r;
                }
                if((current??0)!=change.Revision)
                    return Results.Conflict(new {error="Otro usuario guardó un cambio antes. Se cargó la versión más reciente.",revision=current??0});
                await using(var save=new SqlCommand(current is null
                    ?"INSERT dbo.POS365_AppState(StateKey,Json,Revision,UpdatedAt,UpdatedBy) VALUES(@key,@json,1,SYSUTCDATETIME(),@user)"
                    :"UPDATE dbo.POS365_AppState SET Json=@json,Revision=Revision+1,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user WHERE StateKey=@key",db,tx))
                {
                    save.Parameters.Add("@key",SqlDbType.VarChar,50).Value=key;
                    save.Parameters.Add("@json",SqlDbType.NVarChar,-1).Value=json;
                    save.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=context.User.Identity?.Name??"";
                    await save.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new {key,revision=(current??0)+1});
            }catch(SqlException ex){app.Logger.LogWarning("AppState PUT SQL {Number}",ex.Number);return Results.Json(new {error="No se guardó en SQL Server. Inicialice el esquema 19."},statusCode:503);}
        });
    }
}
