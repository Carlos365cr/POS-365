using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

// Bitácora (schema 55, Propuesta: Usuarios y permisos, Etapa 1A). Every sensitive action writes one row:
// who, with which profile, from which address, the module and action, the document, what it was before and
// after, who authorized it and whether it was allowed. The table only takes new rows (a trigger refuses UPDATE
// and DELETE). Changes of users and profiles write it inside their own transaction; entering the system writes it
// on its own connection so a problem with the log never stops anyone from entering (it goes to the server log).
// GET /api/audit lists it for the administrators, with filters, newest first.
internal static class AuditLog
{
    internal const string UsersModule="Usuarios y permisos";
    internal sealed class Entry
    {
        public required string Module{get;init;}
        public required string Action{get;init;}
        public string Result{get;init;}="ok";
        public string? Username{get;init;}
        public Guid? UserId{get;init;}
        public string? Ip{get;init;}
        public string? Document{get;init;}
        public string? Detail{get;init;}
        public string? Before{get;init;}
        public string? After{get;init;}
        public string? AuthorizedBy{get;init;}
    }
    static string? Cut(string? s,int max)=>s is null?null:s.Length<=max?s:s[..max];
    internal static string? Ip(HttpContext? c)=>c?.Connection.RemoteIpAddress?.ToString();
    // The person acting in this request.
    internal static Entry By(HttpContext ctx,string module,string action,string result="ok",string? document=null,string? detail=null,string? before=null,string? after=null)=>new()
    {
        Module=module,Action=action,Result=result,Username=ctx.User.Identity?.Name,
        UserId=Guid.TryParse(ctx.User.FindFirstValue(ClaimTypes.NameIdentifier),out var g)?g:null,Ip=Ip(ctx),
        Document=document,Detail=detail,Before=before,After=after
    };

    internal static async Task Write(SqlConnection db,SqlTransaction? tx,Entry e,CancellationToken ct=default)
    {
        await using var c=new SqlCommand("""
            INSERT dbo.POS365_AuditLog(Username,UserId,ProfileName,Ip,Module,Action,Document,Detail,BeforeJson,AfterJson,AuthorizedBy,Result)
            SELECT @u,@uid,(SELECT TOP(1) COALESCE(p.Name,CASE WHEN x.IsAdmin=1 THEN N'Administrador' WHEN x.CashierBox IS NOT NULL THEN N'Caja' END)
                            FROM dbo.POS365_User x LEFT JOIN dbo.POS365_Profile p ON p.ProfileId=x.ProfileId
                            WHERE x.UserId=@uid OR (@uid IS NULL AND x.Username=@u)),
                   @ip,@m,@a,@doc,@det,@b,@af,@auth,@r
            """,db,tx);
        c.Parameters.Add("@u",SqlDbType.NVarChar,64).Value=(object?)Cut(e.Username,64)??DBNull.Value;
        c.Parameters.Add("@uid",SqlDbType.UniqueIdentifier).Value=(object?)e.UserId??DBNull.Value;
        c.Parameters.Add("@ip",SqlDbType.NVarChar,64).Value=(object?)Cut(e.Ip,64)??DBNull.Value;
        c.Parameters.Add("@m",SqlDbType.NVarChar,60).Value=Cut(e.Module,60)!;
        c.Parameters.Add("@a",SqlDbType.NVarChar,80).Value=Cut(e.Action,80)!;
        c.Parameters.Add("@doc",SqlDbType.NVarChar,100).Value=(object?)Cut(e.Document,100)??DBNull.Value;
        c.Parameters.Add("@det",SqlDbType.NVarChar,1000).Value=(object?)Cut(e.Detail,1000)??DBNull.Value;
        c.Parameters.Add("@b",SqlDbType.NVarChar,-1).Value=(object?)e.Before??DBNull.Value;
        c.Parameters.Add("@af",SqlDbType.NVarChar,-1).Value=(object?)e.After??DBNull.Value;
        c.Parameters.Add("@auth",SqlDbType.NVarChar,64).Value=(object?)Cut(e.AuthorizedBy,64)??DBNull.Value;
        c.Parameters.Add("@r",SqlDbType.NVarChar,10).Value=e.Result;
        await c.ExecuteNonQueryAsync(ct);
    }
    internal static async Task TryWrite(string cs,Entry e,ILogger log)
    {
        try{await using var db=new SqlConnection(cs);await db.OpenAsync();await Write(db,null,e);}
        catch(SqlException ex){log.LogWarning("Bitácora sin escribir ({Action}) SQL {Number}",e.Action,ex.Number);}
    }

    // What a user or profile looked like, to keep before and after in the log (never claves or PIN).
    internal static async Task<string?> UserSnapshot(SqlConnection db,SqlTransaction tx,Guid id,CancellationToken ct)
    {
        await using var c=new SqlCommand("""
            SELECT u.Username,u.FirstName,u.LastName,u.DisplayName,u.Email,u.Phone,p.Name,u.IsAdmin,u.IsActive,u.IsDeleted,u.CashierBox,
                   CAST(CASE WHEN u.PasswordHash IS NULL THEN 0 ELSE 1 END AS bit),CAST(CASE WHEN u.PinHash IS NULL THEN 0 ELSE 1 END AS bit),u.PermissionsJson
            FROM dbo.POS365_User u LEFT JOIN dbo.POS365_Profile p ON p.ProfileId=u.ProfileId WHERE u.UserId=@id
            """,db,tx);
        c.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
        await using var r=await c.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct))return null;
        string? S(int i)=>r.IsDBNull(i)?null:r.GetString(i);
        return new JsonObject{["usuario"]=S(0),["nombre"]=S(1),["apellido"]=S(2),["nombreVisible"]=S(3),["correo"]=S(4),["telefono"]=S(5),["perfil"]=S(6),
            ["administrador"]=r.GetBoolean(7),["activo"]=r.GetBoolean(8),["eliminado"]=r.GetBoolean(9),["caja"]=S(10),["tieneClave"]=r.GetBoolean(11),["tienePin"]=r.GetBoolean(12),
            ["permisos"]=r.IsDBNull(13)?null:JsonNode.Parse(r.GetString(13))}.ToJsonString();
    }
    internal static async Task<string?> ProfileSnapshot(SqlConnection db,SqlTransaction tx,Guid id,CancellationToken ct)
    {
        await using var c=new SqlCommand("SELECT Number,Name,IsDeleted,PermissionsJson FROM dbo.POS365_Profile WHERE ProfileId=@id",db,tx);
        c.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
        await using var r=await c.ExecuteReaderAsync(ct);
        if(!await r.ReadAsync(ct))return null;
        return new JsonObject{["numero"]=r.GetInt32(0),["nombre"]=r.GetString(1),["eliminado"]=r.GetBoolean(2),
            ["permisos"]=r.IsDBNull(3)?null:JsonNode.Parse(r.GetString(3))}.ToJsonString();
    }

    static readonly TimeSpan CostaRica=TimeSpan.FromHours(-6);
    static string Local(DateTime utc)=>new DateTimeOffset(DateTime.SpecifyKind(utc,DateTimeKind.Utc)).ToOffset(CostaRica).ToString("dd/MM/yyyy HH:mm:ss",CultureInfo.InvariantCulture);

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/audit").RequireAuthorization(p=>p.RequireRole("Admin"));
        // Filters: from/to (yyyy-MM-dd, Costa Rica days), user, module, action, result, q (document or detail).
        group.MapGet("",async Task<IResult> (string? from,string? to,string? user,string? module,string? action,string? result,string? q,CancellationToken ct)=>{
            var today=DateTimeOffset.UtcNow.ToOffset(CostaRica).Date;
            var start=DateTime.TryParseExact(from,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var f)?f:today.AddDays(-7);
            var end=DateTime.TryParseExact(to,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var t)?t:today;
            if(end<start)(start,end)=(end,start);
            if((end-start).TotalDays>370)return Results.BadRequest(new{error="Consulte como máximo un año a la vez."});
            try
            {
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var c=new SqlCommand("""
                    SELECT TOP(2001) AuditId,AtUtc,Username,ProfileName,Ip,Module,Action,Document,Detail,BeforeJson,AfterJson,AuthorizedBy,Result
                    FROM dbo.POS365_AuditLog
                    WHERE AtUtc>=@s AND AtUtc<@e
                      AND (@user IS NULL OR Username=@user) AND (@module IS NULL OR Module=@module) AND (@action IS NULL OR Action=@action)
                      AND (@result IS NULL OR Result=@result)
                      AND (@q IS NULL OR Document LIKE @q ESCAPE N'\' OR Detail LIKE @q ESCAPE N'\' OR Username LIKE @q ESCAPE N'\')
                    ORDER BY AuditId DESC
                    """,db);
                // Costa Rica days to UTC: 00:00 local = 06:00 UTC.
                c.Parameters.Add("@s",SqlDbType.DateTime2).Value=start.AddHours(6);
                c.Parameters.Add("@e",SqlDbType.DateTime2).Value=end.AddDays(1).AddHours(6);
                object V(string? s)=>string.IsNullOrWhiteSpace(s)?DBNull.Value:s.Trim();
                c.Parameters.Add("@user",SqlDbType.NVarChar,64).Value=V(user);
                c.Parameters.Add("@module",SqlDbType.NVarChar,60).Value=V(module);
                c.Parameters.Add("@action",SqlDbType.NVarChar,80).Value=V(action);
                c.Parameters.Add("@result",SqlDbType.NVarChar,10).Value=V(result);
                var term=q?.Trim()??"";
                c.Parameters.Add("@q",SqlDbType.NVarChar,210).Value=term.Length==0?DBNull.Value:"%"+term.Replace(@"\",@"\\").Replace("%",@"\%").Replace("_",@"\_").Replace("[",@"\[")+"%";
                var rows=new JsonArray();var more=false;
                await using(var r=await c.ExecuteReaderAsync(ct))
                    while(await r.ReadAsync(ct))
                    {
                        if(rows.Count==2000){more=true;break;}
                        string? S(int i)=>r.IsDBNull(i)?null:r.GetString(i);
                        rows.Add(new JsonObject{["id"]=r.GetInt64(0),["at"]=Local(r.GetDateTime(1)),["user"]=S(2),["profile"]=S(3),["ip"]=S(4),["module"]=S(5),["action"]=S(6),
                            ["document"]=S(7),["detail"]=S(8),["before"]=S(9),["after"]=S(10),["authorizedBy"]=S(11),["result"]=S(12)});
                    }
                // The choices of the filters: every user, module and action the log has.
                var users=new JsonArray();var modules=new JsonArray();var actions=new JsonArray();
                await using(var o=new SqlCommand("SELECT DISTINCT 1,Username FROM dbo.POS365_AuditLog WHERE Username IS NOT NULL UNION ALL SELECT DISTINCT 2,Module FROM dbo.POS365_AuditLog UNION ALL SELECT DISTINCT 3,Action FROM dbo.POS365_AuditLog ORDER BY 1,2",db))
                await using(var r=await o.ExecuteReaderAsync(ct))
                    while(await r.ReadAsync(ct))(r.GetInt32(0) switch{1=>users,2=>modules,_=>actions}).Add(r.GetString(1));
                return Results.Text(new JsonObject{["from"]=start.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),["to"]=end.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                    ["rows"]=rows,["more"]=more,["users"]=users,["modules"]=modules,["actions"]=actions}.ToJsonString(),"application/json");
            }
            catch(SqlException ex){app.Logger.LogWarning("Audit GET SQL {Number}",ex.Number);return Results.Json(new{error="No se pudo consultar la bitácora. Inicialice el esquema 55."},statusCode:503);}
        });
    }
}
