using System.Data;
using System.Security.Claims;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

// Usuarios y permisos 1.97 -> Usuarios (schema 39). The screen keeps its two lists (users and profiles) and,
// on each change, sends the records that changed; the server checks them as 1.97 does and answers with both
// lists from SQL. The login stays in POS365_User: Usuario de acceso is the login name and Bloquear/Eliminar
// turn the login off. The clave is still set with /api/auth/users/{id}/password.
internal static class UserDirectoryApi
{
    sealed class Rejected(string message):Exception(message);
    static string Text(JsonObject o,string name)=>o[name] is JsonValue v && v.TryGetValue<string>(out var s)?s.Trim():"";
    static bool Flag(JsonObject o,string name)=>o[name] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
    static Guid Id(JsonObject o,string name,string what)=>Guid.TryParse(Text(o,name),out var g)&&g!=Guid.Empty?g:throw new Rejected(what+" con identificador inválido.");
    static SqlCommand Cmd(SqlConnection db,SqlTransaction tx,string sql,params (string Name,SqlDbType Type,object? Value)[] ps)
    {
        var c=new SqlCommand(sql,db,tx);
        foreach(var (n,t,v) in ps)c.Parameters.Add(n,t).Value=v??DBNull.Value;
        return c;
    }
    static readonly Regex Login=new(@"^[a-z0-9._-]{3,64}$");
    static readonly Regex Mail=new(@"^[^\s@]+@[^\s@]+\.[^\s@]+$");

    internal static async Task<JsonObject> Read(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var profiles=new JsonArray();var names=new Dictionary<Guid,string>();
        await using(var c=new SqlCommand("SELECT ProfileId,Number,Name,IsDeleted,PermissionsJson FROM dbo.POS365_Profile ORDER BY Number",db,tx))
        await using(var r=await c.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct))
            {
                names[r.GetGuid(0)]=r.GetString(2);
                profiles.Add(new JsonObject{["id"]=r.GetGuid(0).ToString(),["number"]=r.GetInt32(1),["name"]=r.GetString(2),["deleted"]=r.GetBoolean(3),
                    ["approvedPermissions"]=r.IsDBNull(4)?null:JsonNode.Parse(r.GetString(4))});
            }
        var users=new JsonArray();
        await using(var c=new SqlCommand("""
            SELECT UserId,Number,ISNULL(FirstName,N''),ISNULL(LastName,N''),ProfileId,ISNULL(Email,N''),ISNULL(Phone,N''),ISNULL(Username,N''),
                   IsActive,IsDeleted,CAST(CASE WHEN PasswordHash IS NULL THEN 0 ELSE 1 END AS bit),IsAdmin,PermissionsJson
            FROM dbo.POS365_User WHERE CashierBox IS NULL ORDER BY Number
            """,db,tx))
        await using(var r=await c.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct))
            {
                Guid? profile=r.IsDBNull(4)?null:r.GetGuid(4);
                users.Add(new JsonObject{["id"]=r.GetGuid(0).ToString(),["number"]=r.IsDBNull(1)?null:r.GetInt32(1),["firstName"]=r.GetString(2),["lastName"]=r.GetString(3),
                    ["profileId"]=profile?.ToString(),["position"]=profile is Guid p&&names.TryGetValue(p,out var n)?n:"",["email"]=r.GetString(5),["phone"]=r.GetString(6),
                    ["username"]=r.GetString(7),["suspended"]=!r.GetBoolean(8)&&!r.GetBoolean(9),["deleted"]=r.GetBoolean(9),["hasPassword"]=r.GetBoolean(10),["admin"]=r.GetBoolean(11),
                    ["approvedPermissions"]=r.IsDBNull(12)?null:JsonNode.Parse(r.GetString(12))});
            }
        return new JsonObject{["users"]=users,["profiles"]=profiles};
    }

    internal static async Task Save(SqlConnection db,SqlTransaction tx,JsonObject body,Guid actor,string actorName,CancellationToken ct,string? ip=null)
    {
        // Each user or profile that really changed leaves its row in the log, with what it was before and after.
        async Task Log(string action,string? document,string? before,string? after)
        {
            if(before==after)return;
            await AuditLog.Write(db,tx,new(){Module=AuditLog.UsersModule,Action=action,Username=actorName,UserId=actor==Guid.Empty?null:actor,Ip=ip,Document=document,Before=before,After=after},ct);
        }
        static bool SamePermissions(string? before,string? after)=>JsonNode.DeepEquals(before is null?null:JsonNode.Parse(before)?["permisos"],after is null?null:JsonNode.Parse(after)?["permisos"]);
        static string? Without(string? json,string key){if(json is null)return null;var o=JsonNode.Parse(json)!.AsObject();o.Remove(key);return o.ToJsonString();}
        var profiles=body["profiles"] as JsonArray??[];var users=body["users"] as JsonArray??[];
        if(profiles.Count+users.Count==0)throw new Rejected("No hay cambios para guardar.");
        if(profiles.Count>200||users.Count>500)throw new Rejected("Demasiados cambios a la vez.");
        await using(var l=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_Profile WITH(UPDLOCK,HOLDLOCK)"))await l.ExecuteScalarAsync(ct);
        await using(var l=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_User WITH(UPDLOCK,HOLDLOCK)"))await l.ExecuteScalarAsync(ct);
        foreach(var node in profiles)
        {
            if(node is not JsonObject p)throw new Rejected("Perfil inválido.");
            var id=Id(p,"id","Perfil");var name=Text(p,"name");
            if(name.Length is <1 or >100)throw new Rejected("Escriba el nombre del perfil para guardarlo.");
            bool exists,wasDeleted=false;
            await using(var c=Cmd(db,tx,"SELECT IsDeleted FROM dbo.POS365_Profile WHERE ProfileId=@id",("@id",SqlDbType.UniqueIdentifier,id)))
            {var v=await c.ExecuteScalarAsync(ct);exists=v is bool;if(v is bool d)wasDeleted=d;}
            if(wasDeleted)throw new Rejected("El perfil "+name+" ya está eliminado. Actualice la pantalla.");
            await using(var c=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_Profile WHERE ProfileId<>@id AND Name=@n",("@id",SqlDbType.UniqueIdentifier,id),("@n",SqlDbType.NVarChar,name)))
                if(Convert.ToInt32(await c.ExecuteScalarAsync(ct))>0)throw new Rejected("Ya existe un perfil con ese nombre.");
            var deleted=Flag(p,"deleted");
            if(deleted)
                await using(var c=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_User WHERE ProfileId=@id AND IsDeleted=0",("@id",SqlDbType.UniqueIdentifier,id)))
                    if(Convert.ToInt32(await c.ExecuteScalarAsync(ct))>0)throw new Rejected("Perfil en uso");
            var permissions=p["approvedPermissions"] is JsonObject a?a.ToJsonString():null;
            if(permissions?.Length>200000)throw new Rejected("Los permisos del perfil superan el tamaño permitido.");
            var beforeProfile=exists?await AuditLog.ProfileSnapshot(db,tx,id,ct):null;
            var sql=exists
                ?"UPDATE dbo.POS365_Profile SET Name=@n,IsDeleted=@d,PermissionsJson=@j,UpdatedUtc=SYSUTCDATETIME(),UpdatedBy=@u WHERE ProfileId=@id"
                :"INSERT dbo.POS365_Profile(ProfileId,Number,Name,IsDeleted,PermissionsJson,UpdatedBy) SELECT @id,ISNULL(MAX(Number),0)+1,@n,@d,@j,@u FROM dbo.POS365_Profile";
            await using var save=Cmd(db,tx,sql,("@id",SqlDbType.UniqueIdentifier,id),("@n",SqlDbType.NVarChar,name),("@d",SqlDbType.Bit,deleted),("@j",SqlDbType.NVarChar,permissions),("@u",SqlDbType.NVarChar,actorName));
            await save.ExecuteNonQueryAsync(ct);
            var afterProfile=await AuditLog.ProfileSnapshot(db,tx,id,ct);
            await Log(!exists?"Perfil creado":deleted?"Perfil eliminado":Without(beforeProfile,"permisos")==Without(afterProfile,"permisos")?"Permisos del perfil cambiados":"Perfil modificado",
                "Perfil "+name,beforeProfile,afterProfile);
        }
        foreach(var node in users)
        {
            if(node is not JsonObject u)throw new Rejected("Usuario inválido.");
            var id=Id(u,"id","Usuario");
            string first=Text(u,"firstName"),last=Text(u,"lastName"),email=Text(u,"email"),phone=Text(u,"phone"),login=Text(u,"username").ToLowerInvariant();
            bool exists=false,wasActive=true,wasDeleted=false,admin=false;string oldLogin="";
            await using(var c=Cmd(db,tx,"SELECT IsActive,IsDeleted,IsAdmin,ISNULL(Username,N'') FROM dbo.POS365_User WHERE UserId=@id AND CashierBox IS NULL",("@id",SqlDbType.UniqueIdentifier,id)))
            await using(var r=await c.ExecuteReaderAsync(ct))
                if(await r.ReadAsync(ct)){exists=true;wasActive=r.GetBoolean(0);wasDeleted=r.GetBoolean(1);admin=r.GetBoolean(2);oldLogin=r.GetString(3);}
            if(wasDeleted)throw new Rejected("El usuario "+first+" "+last+" ya está eliminado. Actualice la pantalla.");
            bool deleted=Flag(u,"deleted"),suspended=Flag(u,"suspended")||(exists&&!wasActive);
            if(id==actor&&(deleted||suspended))throw new Rejected("No puede bloquear ni eliminar su propio usuario.");
            if(admin&&wasActive&&(deleted||suspended))
                await using(var c=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_User WHERE IsAdmin=1 AND IsActive=1 AND UserId<>@id",("@id",SqlDbType.UniqueIdentifier,id)))
                    if(Convert.ToInt32(await c.ExecuteScalarAsync(ct))==0)throw new Rejected("Debe permanecer al menos un administrador activo.");
            // Bloquear and Eliminar change only the state (as in 1.97), also for users created before schema 39
            // that still have no e-mail or profile.
            var beforeUser=exists?await AuditLog.UserSnapshot(db,tx,id,ct):null;
            var who=(first+" "+last).Trim() is {Length:>0} full?full:oldLogin;
            if(exists&&(deleted||(suspended&&wasActive)))
            {
                await using var state=Cmd(db,tx,"UPDATE dbo.POS365_User SET IsActive=0,IsDeleted=@d,SessionVersion=SessionVersion+1,UpdatedUtc=SYSUTCDATETIME() WHERE UserId=@id",
                    ("@id",SqlDbType.UniqueIdentifier,id),("@d",SqlDbType.Bit,deleted));
                await state.ExecuteNonQueryAsync(ct);
                await Log(deleted?"Usuario eliminado":"Usuario bloqueado",who,beforeUser,await AuditLog.UserSnapshot(db,tx,id,ct));
                PosAuth.Forget(id);continue;
            }
            if(first.Length is <1 or >100||last.Length is <1 or >100||email.Length>254||!Mail.IsMatch(email))
                throw new Rejected("Complete nombre, apellido, perfil y un correo válido para guardar el usuario.");
            if(phone.Length>50)throw new Rejected("Teléfono demasiado largo.");
            if(login.Length>0&&!Login.IsMatch(login))throw new Rejected("Usuario de acceso: use de 3 a 64 letras, números, puntos, guiones o guiones bajos.");
            if(Regex.IsMatch(login,@"^caja\d{2}$"))throw new Rejected("CAJA01 a CAJA99 están reservados para las cajas (pestaña Cajeros).");
            var profile=Id(u,"profileId","Perfil del usuario");
            await using(var c=Cmd(db,tx,"SELECT IsDeleted FROM dbo.POS365_Profile WHERE ProfileId=@id",("@id",SqlDbType.UniqueIdentifier,profile)))
            {var v=await c.ExecuteScalarAsync(ct);if(v is not bool d||(d&&!deleted))throw new Rejected("El perfil del usuario no existe. Actualice la pantalla.");}
            if(login.Length>0)
                await using(var c=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_User WHERE UserId<>@id AND Username=@l",("@id",SqlDbType.UniqueIdentifier,id),("@l",SqlDbType.NVarChar,login)))
                    if(Convert.ToInt32(await c.ExecuteScalarAsync(ct))>0)throw new Rejected("Ya existe ese usuario de acceso.");
            await using(var c=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_User WHERE UserId<>@id AND Email=@e",("@id",SqlDbType.UniqueIdentifier,id),("@e",SqlDbType.NVarChar,email)))
                if(Convert.ToInt32(await c.ExecuteScalarAsync(ct))>0)throw new Rejected("Ya existe un usuario con ese correo.");
            if(id==actor&&login!=oldLogin)throw new Rejected("No puede cambiar su propio usuario de acceso; otro administrador debe hacerlo.");
            var permissions=u["approvedPermissions"] is JsonObject a?a.ToJsonString():null;
            if(permissions?.Length>200000)throw new Rejected("Los permisos del usuario superan el tamaño permitido.");
            var display=(first+" "+last).Trim();if(display.Length>150)display=display[..150];
            // A login name that changes leaves the old clave behind: the new login has none until it is set.
            var sql=exists
                ?"""
                 UPDATE dbo.POS365_User SET FirstName=@f,LastName=@l2,DisplayName=@dn,Email=@e,Phone=@ph,ProfileId=@p,Username=@lg,
                  PasswordSalt=CASE WHEN ISNULL(Username,N'')=ISNULL(@lg,N'') THEN PasswordSalt END,PasswordHash=CASE WHEN ISNULL(Username,N'')=ISNULL(@lg,N'') THEN PasswordHash END,
                  SessionVersion=SessionVersion+CASE WHEN ISNULL(Username,N'')=ISNULL(@lg,N'') THEN 0 ELSE 1 END,
                  IsActive=CASE WHEN @d=1 OR @s=1 THEN 0 ELSE IsActive END,IsDeleted=@d,PermissionsJson=@j,UpdatedUtc=SYSUTCDATETIME() WHERE UserId=@id
                 """
                :"""
                 INSERT dbo.POS365_User(UserId,Number,FirstName,LastName,DisplayName,Email,Phone,ProfileId,Username,IsAdmin,IsActive,IsDeleted,PermissionsJson)
                 SELECT @id,ISNULL(MAX(Number),0)+1,@f,@l2,@dn,@e,@ph,@p,@lg,0,CASE WHEN @d=1 OR @s=1 THEN 0 ELSE 1 END,@d,@j FROM dbo.POS365_User
                 """;
            await using var save=Cmd(db,tx,sql,("@id",SqlDbType.UniqueIdentifier,id),("@f",SqlDbType.NVarChar,first),("@l2",SqlDbType.NVarChar,last),("@dn",SqlDbType.NVarChar,display),
                ("@e",SqlDbType.NVarChar,email),("@ph",SqlDbType.NVarChar,phone.Length==0?null:phone),("@p",SqlDbType.UniqueIdentifier,profile),("@lg",SqlDbType.NVarChar,login.Length==0?null:login),
                ("@d",SqlDbType.Bit,deleted),("@s",SqlDbType.Bit,suspended),("@j",SqlDbType.NVarChar,permissions));
            await save.ExecuteNonQueryAsync(ct);
            var afterUser=await AuditLog.UserSnapshot(db,tx,id,ct);
            await Log(!exists?"Usuario creado":Without(beforeUser,"permisos")==Without(afterUser,"permisos")&&!SamePermissions(beforeUser,afterUser)?"Permisos del usuario cambiados":"Usuario modificado",
                who,beforeUser,afterUser);
            if(login!=oldLogin)PosAuth.Forget(id);
        }
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/user-directory").RequireAuthorization(p=>p.RequireRole("Admin"));
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{await using var db=new SqlConnection(cs);await db.OpenAsync(ct);return Results.Text((await Read(db,null,ct)).ToJsonString(),"application/json");}
            catch(SqlException ex){app.Logger.LogWarning("UserDirectory GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar los usuarios. Inicialice el esquema 39."},statusCode:503);}
        });
        group.MapPost("",async Task<IResult> (JsonObject body,ClaimsPrincipal user,HttpContext context,CancellationToken ct)=>{
            var actor=Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier),out var g)?g:Guid.Empty;
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                await Save(db,tx,body,actor,user.Identity?.Name??"",ct,AuditLog.Ip(context));
                var result=await Read(db,tx,ct);
                await tx.CommitAsync(ct);
                return Results.Text(result.ToJsonString(),"application/json");
            }
            catch(Rejected ex){return Results.BadRequest(new {error=ex.Message});}
            catch(SqlException ex) when(ex.Number is 2601 or 2627 or 1205){return Results.Conflict(new {error="Otro usuario guardó un cambio al mismo tiempo. Intente de nuevo."});}
            catch(SqlException ex){app.Logger.LogWarning("UserDirectory POST SQL {Number}",ex.Number);return Results.Json(new {error="No se guardaron los usuarios en SQL. Inicialice el esquema 39."},statusCode:503);}
        });
    }
}
