using System.Data;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

// Usuarios y permisos 1.97 -> Cajeros (schema 40), port of manageCashiers: list the boxes, add the next one
// (up to CAJA99) and save name, Activa and a new clave. Each box is a POS365_User row with CashierBox and the
// login cajaNN; it is not shown in the Usuarios list. Saving a clave or turning the box off ends its sessions.
internal static partial class CashiersApi
{
    sealed class Rejected(string message,int status=400):Exception(message){public int Status{get;}=status;}
    [GeneratedRegex("^(0[1-9]|[1-9][0-9])$")] private static partial Regex Box();
    static SqlCommand Cmd(SqlConnection db,SqlTransaction tx,string sql,params (string Name,SqlDbType Type,object? Value)[] ps)
    {
        var c=new SqlCommand(sql,db,tx);
        foreach(var (n,t,v) in ps)c.Parameters.Add(n,t).Value=v??DBNull.Value;
        return c;
    }

    internal static async Task<JsonObject> List(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var list=new JsonArray();
        await using var c=new SqlCommand("SELECT CashierBox,DisplayName,IsActive,CONVERT(varchar(20),CAST(RowVer AS bigint)),CAST(CASE WHEN PasswordHash IS NULL THEN 0 ELSE 1 END AS bit) FROM dbo.POS365_User WHERE CashierBox IS NOT NULL ORDER BY CashierBox",db,tx);
        await using var r=await c.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct))
            list.Add(new JsonObject{["box"]=r.GetString(0),["name"]=r.GetString(1),["active"]=r.GetBoolean(2),["version"]=r.GetString(3),["hasPassword"]=r.GetBoolean(4)});
        return new JsonObject{["cashiers"]=list};
    }

    internal static async Task<JsonObject> Change(SqlConnection db,SqlTransaction tx,JsonObject body,CancellationToken ct)
    {
        string S(string n)=>body[n] is JsonValue v&&v.TryGetValue<string>(out var s)?s:"";
        var action=S("action");
        await using(var l=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_User WITH(UPDLOCK,HOLDLOCK) WHERE CashierBox IS NOT NULL"))await l.ExecuteScalarAsync(ct);
        if(action=="add")
        {
            // The next box whose login is free (a user of the directory can't hold cajaNN, but older ones might).
            string? box=null;
            await using(var c=Cmd(db,tx,"SELECT ISNULL(MAX(CAST(CashierBox AS int)),0) FROM dbo.POS365_User WHERE CashierBox IS NOT NULL"))
            {
                var n=Convert.ToInt32(await c.ExecuteScalarAsync(ct))+1;
                for(;n<=99&&box is null;n++)
                {
                    var b=n.ToString("00");
                    await using var used=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_User WHERE Username=@u",("@u",SqlDbType.NVarChar,"caja"+b));
                    if(Convert.ToInt32(await used.ExecuteScalarAsync(ct))==0)box=b;
                }
            }
            if(box is null)throw new Rejected("Se alcanzó el límite de CAJA99.");
            await using(var c=Cmd(db,tx,"INSERT dbo.POS365_User(UserId,Username,DisplayName,IsAdmin,IsActive,CashierBox) VALUES(NEWID(),@u,N'',0,0,@b)",("@u",SqlDbType.NVarChar,"caja"+box),("@b",SqlDbType.Char,box)))
                await c.ExecuteNonQueryAsync(ct);
            return new JsonObject{["ok"]=true,["box"]=box};
        }
        var boxNo=S("box");var name=S("name").Trim();var version=S("version");var password=S("password");
        if(action!="save"||!Box().IsMatch(boxNo)||body["name"] is not JsonValue||name.Length>200||body["active"] is not JsonValue av||!av.TryGetValue<bool>(out var active)
           ||body["version"] is not JsonValue||body["password"] is not JsonValue)
            throw new Rejected("Revise los datos del cajero.");
        Guid id;string current;bool hasPassword;
        await using(var c=Cmd(db,tx,"SELECT UserId,CONVERT(varchar(20),CAST(RowVer AS bigint)),CAST(CASE WHEN PasswordHash IS NULL THEN 0 ELSE 1 END AS bit) FROM dbo.POS365_User WHERE CashierBox=@b",("@b",SqlDbType.Char,boxNo)))
        await using(var r=await c.ExecuteReaderAsync(ct))
        {
            if(!await r.ReadAsync(ct))throw new Rejected("La caja cambió en otra sesión. Recargue la lista.",409);
            id=r.GetGuid(0);current=r.GetString(1);hasPassword=r.GetBoolean(2);
        }
        if(current!=version)throw new Rejected("La caja cambió en otra sesión. Recargue la lista.",409);
        if(password.Length>0&&(password.Length<12||password.Length>128))throw new Rejected("Use una clave de 12 a 128 caracteres.");
        if(active&&(name.Length==0||(!hasPassword&&password.Length==0)))throw new Rejected("Para activar la caja complete nombre y clave.");
        byte[]? salt=null,hash=null;
        if(password.Length>0){salt=RandomNumberGenerator.GetBytes(32);hash=Rfc2898DeriveBytes.Pbkdf2(password,salt,210_000,HashAlgorithmName.SHA256,32);}
        var endSessions=password.Length>0||!active;
        await using(var c=Cmd(db,tx,"""
            UPDATE dbo.POS365_User SET DisplayName=@n,IsActive=@a,
             PasswordSalt=CASE WHEN @h IS NULL THEN PasswordSalt ELSE @s END,PasswordHash=CASE WHEN @h IS NULL THEN PasswordHash ELSE @h END,
             FailedAttempts=CASE WHEN @h IS NULL THEN FailedAttempts ELSE 0 END,LockedUntil=CASE WHEN @h IS NULL THEN LockedUntil END,
             SessionVersion=SessionVersion+@end,UpdatedUtc=SYSUTCDATETIME()
            WHERE UserId=@id
            """,("@id",SqlDbType.UniqueIdentifier,id),("@n",SqlDbType.NVarChar,name),("@a",SqlDbType.Bit,active),("@s",SqlDbType.VarBinary,salt),("@h",SqlDbType.VarBinary,hash),("@end",SqlDbType.Int,endSessions?1:0)))
            await c.ExecuteNonQueryAsync(ct);
        if(endSessions)PosAuth.Forget(id);
        string next;
        await using(var c=Cmd(db,tx,"SELECT CONVERT(varchar(20),CAST(RowVer AS bigint)) FROM dbo.POS365_User WHERE UserId=@id",("@id",SqlDbType.UniqueIdentifier,id)))next=(string)(await c.ExecuteScalarAsync(ct))!;
        return new JsonObject{["ok"]=true,["box"]=boxNo,["version"]=next};
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/cashiers").RequireAuthorization(p=>p.RequireRole("Admin"));
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{await using var db=new SqlConnection(cs);await db.OpenAsync(ct);return Results.Text((await List(db,null,ct)).ToJsonString(),"application/json");}
            catch(SqlException ex){app.Logger.LogWarning("Cashiers GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron cargar los cajeros. Inicialice el esquema 40."},statusCode:503);}
        });
        group.MapPost("",async Task<IResult> (JsonObject body,HttpContext context,CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                // The log keeps each box added and each change of name, Activa or clave (never the clave itself).
                var box=body["box"] is JsonValue bv&&bv.TryGetValue<string>(out var bs)?bs:"";
                Guid? boxUser=null;
                if(Box().IsMatch(box))
                    await using(var c=Cmd(db,tx,"SELECT UserId FROM dbo.POS365_User WHERE CashierBox=@b",("@b",SqlDbType.Char,box)))boxUser=await c.ExecuteScalarAsync(ct) as Guid?;
                var before=boxUser is Guid b0?await AuditLog.UserSnapshot(db,tx,b0,ct):null;
                var result=await Change(db,tx,body,ct);
                if(result["box"] is JsonValue rb&&rb.TryGetValue<string>(out var done))
                {
                    if(boxUser is Guid b1)
                    {
                        var after=await AuditLog.UserSnapshot(db,tx,b1,ct);
                        var newClave=body["password"] is JsonValue pv&&pv.TryGetValue<string>(out var pw)&&pw.Length>0;
                        if(before!=after||newClave)
                            await AuditLog.Write(db,tx,AuditLog.By(context,AuditLog.UsersModule,"Caja modificada",document:"CAJA"+done,detail:newClave?"Clave nueva; cierra las sesiones de la caja.":null,before:before,after:after),ct);
                    }
                    else await AuditLog.Write(db,tx,AuditLog.By(context,AuditLog.UsersModule,"Caja agregada",document:"CAJA"+done),ct);
                }
                await tx.CommitAsync(ct);
                return Results.Text(result.ToJsonString(),"application/json");
            }
            catch(Rejected ex){return Results.Json(new {error=ex.Message},statusCode:ex.Status);}
            catch(SqlException ex) when(ex.Number is 2601 or 2627 or 1205){return Results.Conflict(new {error="La caja cambió en otra sesión. Recargue la lista."});}
            catch(SqlException ex){app.Logger.LogWarning("Cashiers POST SQL {Number}",ex.Number);return Results.Json(new {error="No se confirmó el cambio de cajero. Recargue y verifique antes de repetirlo."},statusCode:503);}
        });
    }
}
