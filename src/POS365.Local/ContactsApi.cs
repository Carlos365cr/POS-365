using System.Data;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

// Contactos of the original screen in SQL Server. The record is stored as the original builds it
// (RecordJson) plus its searchable columns; sqlRevision inside the record guards concurrent edits.
internal static class ContactsApi
{
    static string Text(JsonObject o,string name)=>o[name] is JsonValue v && v.TryGetValue<string>(out var s)?s.Trim():"";
    static bool Flag(JsonObject o,string name)=>o[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    static void P(SqlCommand c,string name,SqlDbType type,object? value,int size=0)
    {
        var p=size==0?c.Parameters.Add(name,type):c.Parameters.Add(name,type,size);p.Value=value??DBNull.Value;
    }
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/contacts").RequireAuthorization();
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var cmd=new SqlCommand("SELECT RecordJson FROM dbo.POS365_Contact ORDER BY Code",db);
                await using var rd=await cmd.ExecuteReaderAsync(ct);
                var records=new List<JsonNode?>();
                while(await rd.ReadAsync(ct))records.Add(JsonNode.Parse(rd.GetString(0)));
                return Results.Ok(new {records});
            }catch(SqlException ex){app.Logger.LogWarning("Contacts GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar los contactos. Inicialice el esquema 13."},statusCode:503);}
        });
        group.MapPut("/{id}",async Task<IResult> (string id,JsonElement body,HttpContext context,CancellationToken ct)=>{
            if(body.ValueKind!=JsonValueKind.Object)return Results.BadRequest(new {error="Contacto inválido."});
            var raw=body.GetRawText();
            if(raw.Length>2000000)return Results.BadRequest(new {error="El contacto supera el tamaño permitido."});
            var record=JsonNode.Parse(raw)!.AsObject();
            string code=Text(record,"code"),name=Text(record,"name"),cedula=Text(record,"cedula"),status=Text(record,"status");
            if(Text(record,"id")!=id||id.Length is <1 or >100)return Results.BadRequest(new {error="Identificador de contacto incorrecto."});
            if(code.Length is <1 or >50)return Results.BadRequest(new {error="Código de contacto inválido."});
            if(name.Length is <1 or >500)return Results.BadRequest(new {error="Falta el nombre o razón social."});
            if(cedula.Length>100)return Results.BadRequest(new {error="Cédula demasiado larga."});
            if(status is not ("saved" or "annulled"))return Results.BadRequest(new {error="Estado de contacto inválido."});
            if(record["fields"] is not JsonArray)return Results.BadRequest(new {error="Campos del contacto inválidos."});
            if(status=="saved"&&!Flag(record,"client")&&!Flag(record,"supplier")&&!Flag(record,"manufacturer"))
                return Results.BadRequest(new {error="Marcá Cliente, Proveedor o Fabricante en General."});
            int expected=record["sqlRevision"] is JsonValue rv && rv.TryGetValue<int>(out var n)?n:0;
            string user=context.User.Identity?.Name??"";
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                int current=0;
                await using(var read=new SqlCommand("SELECT Revision FROM dbo.POS365_Contact WITH (UPDLOCK,HOLDLOCK) WHERE ContactId=@id",db,tx))
                {
                    P(read,"@id",SqlDbType.NVarChar,id,100);
                    if(await read.ExecuteScalarAsync(ct) is int r)current=r;
                }
                if(current!=expected)
                    return Results.Conflict(new {error=current==0?"El contacto ya no existe en SQL. Actualice la pantalla.":"Otro usuario modificó este contacto. Actualice la pantalla antes de guardar."});
                await using(var dup=new SqlCommand("""
                    SELECT TOP(1) CASE WHEN Code=@code THEN 1 ELSE 2 END,Code,Name FROM dbo.POS365_Contact WITH (UPDLOCK,HOLDLOCK)
                    WHERE ContactId<>@id AND (Code=@code OR (@cedula<>N'' AND Cedula=@cedula)) ORDER BY 1
                    """,db,tx))
                {
                    P(dup,"@id",SqlDbType.NVarChar,id,100);P(dup,"@code",SqlDbType.NVarChar,code,50);P(dup,"@cedula",SqlDbType.NVarChar,cedula,100);
                    await using var rd=await dup.ExecuteReaderAsync(ct);
                    if(await rd.ReadAsync(ct))
                        return Results.Conflict(new {error=rd.GetInt32(0)==1?"El código ya existe ("+rd.GetString(1)+" · "+rd.GetString(2)+").":
                            "La cédula ya existe en "+rd.GetString(1)+" · "+rd.GetString(2)+". Usá el mismo contacto para Cliente, Proveedor y Fabricante."});
                }
                var revision=current+1;
                record["sqlRevision"]=revision;
                var json=record.ToJsonString();
                var sql=current==0
                    ?"INSERT dbo.POS365_Contact(ContactId,Code,Name,Cedula,IsClient,IsSupplier,IsManufacturer,IsActive,Status,Revision,RecordJson,CreatedAt,UpdatedAt,CreatedBy,UpdatedBy) VALUES(@id,@code,@name,@cedula,@client,@supplier,@manufacturer,@active,@status,@revision,@json,SYSUTCDATETIME(),SYSUTCDATETIME(),@user,@user)"
                    :"UPDATE dbo.POS365_Contact SET Code=@code,Name=@name,Cedula=@cedula,IsClient=@client,IsSupplier=@supplier,IsManufacturer=@manufacturer,IsActive=@active,Status=@status,Revision=@revision,RecordJson=@json,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user WHERE ContactId=@id";
                await using(var save=new SqlCommand(sql,db,tx))
                {
                    P(save,"@id",SqlDbType.NVarChar,id,100);P(save,"@code",SqlDbType.NVarChar,code,50);P(save,"@name",SqlDbType.NVarChar,name,500);
                    P(save,"@cedula",SqlDbType.NVarChar,cedula,100);P(save,"@client",SqlDbType.Bit,Flag(record,"client"));
                    P(save,"@supplier",SqlDbType.Bit,Flag(record,"supplier"));P(save,"@manufacturer",SqlDbType.Bit,Flag(record,"manufacturer"));
                    P(save,"@active",SqlDbType.Bit,Flag(record,"active"));P(save,"@status",SqlDbType.VarChar,status,10);
                    P(save,"@revision",SqlDbType.Int,revision);P(save,"@json",SqlDbType.NVarChar,json,-1);P(save,"@user",SqlDbType.NVarChar,user,256);
                    await save.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new {record});
            }catch(SqlException ex) when(ex.Number is 2601 or 2627 or 1205){
                return Results.Conflict(new {error="Código ya registrado o conflicto simultáneo. Intente de nuevo."});
            }catch(SqlException ex){app.Logger.LogWarning("Contacts PUT SQL {Number}",ex.Number);return Results.Json(new {error="No se guardó el contacto en SQL. Inicialice el esquema 13."},statusCode:503);}
        });
    }
}
