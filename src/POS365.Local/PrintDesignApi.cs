using System.Data;
using System.Text.Json;
using Microsoft.Data.SqlClient;

internal static class PrintDesignApi
{
    internal sealed record SaveRequest(int Version, JsonElement State);
    internal sealed record PreviewRequest(bool Enabled);
    private static readonly HashSet<string> Keys = new(StringComparer.Ordinal)
    {
        "gondola-regular","gondola-scanner","gondola-scale",
        "carta-regular","carta-scanner","carta-scale",
        "handheld-regular","handheld-scanner","handheld-scale","pos-label"
    };
    static bool Number(JsonElement e,double min,double max) =>
        e.ValueKind==JsonValueKind.Number && e.TryGetDouble(out var n) && double.IsFinite(n) && n>=min && n<=max;
    static bool StringLimit(JsonElement e,int max) => e.ValueKind==JsonValueKind.String && e.GetString()!.Length<=max;
    static bool Template(JsonElement t)
    {
        if(t.ValueKind!=JsonValueKind.Object || !t.TryGetProperty("dimensions",out var dim) || dim.ValueKind!=JsonValueKind.Object ||
           !dim.TryGetProperty("width",out var w) || !Number(w,0.001,1000) ||
           !dim.TryGetProperty("height",out var h) || !Number(h,0.001,1000) ||
           !t.TryGetProperty("items",out var items) || items.ValueKind!=JsonValueKind.Array || items.GetArrayLength()>40) return false;
        var ids=new HashSet<long>();
        foreach(var item in items.EnumerateArray())
        {
            if(item.ValueKind!=JsonValueKind.Object || !item.TryGetProperty("id",out var id) || id.ValueKind!=JsonValueKind.Number ||
               !id.TryGetInt64(out var n) || !ids.Add(n) ||
               !item.TryGetProperty("key",out var key) || !StringLimit(key,100) ||
               !item.TryGetProperty("text",out var text) || !StringLimit(text,2000)) return false;
            foreach(var field in new[]{"x","y","size"})
                if(!item.TryGetProperty(field,out var value) || !Number(value,0,10000)) return false;
            foreach(var field in new[]{"color","fillColor","strokeColor"})
                if(item.TryGetProperty(field,out var color) && (!StringLimit(color,7) || !System.Text.RegularExpressions.Regex.IsMatch(color.GetString()!,"^#[0-9a-fA-F]{6}$"))) return false;
            if(item.TryGetProperty("image",out var image) && image.ValueKind!=JsonValueKind.Null)
            {
                if(image.ValueKind!=JsonValueKind.Object || !image.TryGetProperty("dataUrl",out var url) ||
                   url.ValueKind!=JsonValueKind.String || !(url.GetString()!.StartsWith("data:image/png;base64,",StringComparison.Ordinal) ||
                   url.GetString()!.StartsWith("data:image/jpeg;base64,",StringComparison.Ordinal) ||
                   url.GetString()!.StartsWith("data:image/webp;base64,",StringComparison.Ordinal))) return false;
            }
        }
        return true;
    }
    static bool Valid(JsonElement state)
    {
        if(state.ValueKind!=JsonValueKind.Object || !state.TryGetProperty("version",out var version) ||
           !Number(version,1,1) || !state.TryGetProperty("designs",out var designs) || designs.ValueKind!=JsonValueKind.Object ||
           !state.TryGetProperty("printModels",out var models) || models.ValueKind!=JsonValueKind.Object) return false;
        foreach(var p in designs.EnumerateObject()) if(!Keys.Contains(p.Name)||!Template(p.Value)) return false;
        foreach(var p in models.EnumerateObject())
        {
            var m=p.Value;
            if(!Keys.Contains(p.Name)||m.ValueKind!=JsonValueKind.Object||!m.TryGetProperty("feature",out var f) ||
               f.ValueKind!=JsonValueKind.String || f.GetString()!=(p.Name=="pos-label"?"facturacion-pos":"consulta-precios-f12") ||
               !m.TryGetProperty("template",out var t)||!Template(t)) return false;
        }
        return true;
    }
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/designs").RequireAuthorization();
        // Consulta de precios F12 -> Vista previa: any user keeps it, as 1.97 saved it with the snapshot. It is
        // part of the saved state but not a design, so the version (used for the designs) does not change.
        group.MapGet("/preview", async Task<IResult> (CancellationToken ct) =>
        {
            try {
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var cmd=new SqlCommand("SELECT StateJson FROM dbo.POS365_PrintDesignState WHERE Id=1",db);
                var enabled=true;
                if(await cmd.ExecuteScalarAsync(ct) is string json&&System.Text.Json.Nodes.JsonNode.Parse(json)?["previewEnabled"] is System.Text.Json.Nodes.JsonValue v&&v.GetValueKind()==JsonValueKind.False)enabled=false;
                return Results.Ok(new {enabled});
            } catch(SqlException ex) {
                app.Logger.LogWarning("Lectura de vista previa SQL: {Number}",ex.Number);
                return Results.Json(new {error="No se pudo consultar la vista previa. Verifique el esquema 11."},statusCode:503);
            }
        });
        group.MapPut("/preview", async Task<IResult> (PreviewRequest request,CancellationToken ct) =>
        {
            try {
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                string? json;
                await using(var read=new SqlCommand("SELECT StateJson FROM dbo.POS365_PrintDesignState WITH(UPDLOCK,HOLDLOCK) WHERE Id=1",db,tx))
                    json=await read.ExecuteScalarAsync(ct) as string;
                if(json is null||System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject state)
                    return Results.Conflict(new {error="Abra Diseños y guarde los diseños una vez antes de cambiar la vista previa."});
                state["previewEnabled"]=request.Enabled;
                await using(var write=new SqlCommand("UPDATE dbo.POS365_PrintDesignState SET StateJson=@json,UpdatedAt=SYSUTCDATETIME() WHERE Id=1",db,tx))
                {
                    write.Parameters.Add("@json",SqlDbType.NVarChar,-1).Value=state.ToJsonString();
                    await write.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new {enabled=request.Enabled});
            } catch(SqlException ex) {
                app.Logger.LogWarning("Guardado de vista previa SQL: {Number}",ex.Number);
                return Results.Json(new {error="No se guardó la vista previa. Verifique el esquema SQL."},statusCode:503);
            }
        });
        group.MapGet("", async Task<IResult> (CancellationToken ct) =>
        {
            try {
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var cmd=new SqlCommand("SELECT Version,StateJson FROM dbo.POS365_PrintDesignState WHERE Id=1",db);
                await using var rd=await cmd.ExecuteReaderAsync(ct);
                if(!await rd.ReadAsync(ct))return Results.Json(new {error="Esquema de diseños no inicializado."},statusCode:503);
                JsonElement? state=rd.IsDBNull(1)?null:JsonSerializer.Deserialize<JsonElement>(rd.GetString(1));
                return Results.Ok(new {version=rd.GetInt32(0),state});
            } catch(SqlException ex) {
                app.Logger.LogWarning("Lectura de diseños SQL: {Number}",ex.Number);
                return Results.Json(new {error="No se pudo consultar diseños SQL. Verifique el esquema 11."},statusCode:503);
            }
        });
        group.MapPut("", async Task<IResult> (SaveRequest request,CancellationToken ct) =>
        {
            if(request.Version<0 || !Valid(request.State))return Results.BadRequest(new {error="Estructura de diseños inválida."});
            string json=request.State.GetRawText();
            if(json.Length>8*1024*1024)return Results.BadRequest(new {error="Los diseños superan el límite de 8 Mi caracteres."});
            try {
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var cmd=new SqlCommand("UPDATE dbo.POS365_PrintDesignState SET StateJson=@json,Version=Version+1,UpdatedAt=SYSUTCDATETIME() OUTPUT INSERTED.Version WHERE Id=1 AND Version=@version",db);
                cmd.Parameters.Add("@json",SqlDbType.NVarChar,-1).Value=json;
                cmd.Parameters.Add("@version",SqlDbType.Int).Value=request.Version;
                var next=await cmd.ExecuteScalarAsync(ct);
                if(next is not int v)return Results.Conflict(new {error="Otro usuario modificó los diseños. Recargue la página antes de continuar."});
                return Results.Ok(new {version=v});
            } catch(SqlException ex) {
                app.Logger.LogWarning("Guardado de diseños SQL: {Number}",ex.Number);
                return Results.Json(new {error="No se guardaron los diseños. Verifique el esquema SQL."},statusCode:503);
            }
        }).RequireAuthorization(p=>p.RequireRole("Admin"));
    }
}
