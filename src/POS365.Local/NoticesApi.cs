using System.Data;
using System.Security.Claims;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

// Avisos in SQL Server (schema 25): messages between active POS users with a receipt per recipient
// (shown and Entendido times). Every screen polls its inbox; the sender sees the last 100 notices with
// their receipts. An administrator can turn new sends off; pending notices are still delivered.
// Times go to the screen as milliseconds since 1970 (UTC), as the original received them.
internal static class NoticesApi
{
    internal sealed record Body(string? Action,bool? Enabled,string? Id,string? Message,string[]? Recipients);
    const string SettingsKey="noticesSettings";
    static long? Ms(SqlDataReader r,int i)=>r.IsDBNull(i)?null:new DateTimeOffset(DateTime.SpecifyKind(r.GetDateTime(i),DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    static Guid? Me(HttpContext context)=>Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier),out var id)?id:null;
    static async Task<bool> Enabled(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("SELECT Json FROM dbo.POS365_AppState WHERE StateKey=@key",db,tx);
        cmd.Parameters.Add("@key",SqlDbType.VarChar,50).Value=SettingsKey;
        // Avisos starts enabled, as in the original.
        return await cmd.ExecuteScalarAsync(ct) is not string json||JsonNode.Parse(json)?["enabled"]?.GetValue<bool>()!=false;
    }
    static async Task<List<(Guid Id,string Name)>> Directory(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var users=new List<(Guid,string)>();
        await using var cmd=new SqlCommand("SELECT UserId,CASE WHEN LTRIM(RTRIM(DisplayName))<>N'' THEN LTRIM(RTRIM(DisplayName)) ELSE Username END FROM dbo.POS365_User WHERE IsActive=1 AND Username IS NOT NULL ORDER BY 2",db,tx);
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        while(await rd.ReadAsync(ct))users.Add((rd.GetGuid(0),rd.GetString(1)));
        return users;
    }
    static async Task<bool> Lock(SqlConnection db,SqlTransaction tx,CancellationToken ct)
    {
        await using var lk=new SqlCommand("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.Notices',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @r;",db,tx);
        return Convert.ToInt32(await lk.ExecuteScalarAsync(ct))>=0;
    }
    static IResult Unavailable(WebApplication app,string where,SqlException ex)
    {
        app.Logger.LogWarning("Notices {Where} SQL {Number}",where,ex.Number);
        return Results.Json(new {error="No se confirmó la operación de Avisos en SQL. Puede reintentar. Inicialice el esquema 25."},statusCode:503);
    }
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/notices").RequireAuthorization();
        group.MapGet("/inbox",async Task<IResult> (HttpContext context,CancellationToken ct)=>{
            if(Me(context) is not Guid me)return Results.Forbid();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                // The automatic dynamics notice (schema 30) is delivered here, as the original did on every inbox read.
                // A failure there must not hide the manual notices.
                try{await DynamicNoticesApi.Process(db,ct);}
                catch(Exception ex) when (ex is not OperationCanceledException){app.Logger.LogWarning(ex,"Dynamic notices not processed");}
                await using var cmd=new SqlCommand("""
                    SELECT TOP(20) Id,SenderName,Message,CreatedAt,ShownAt,RecipientName FROM (
                     SELECT LOWER(CAST(n.NoticeId AS varchar(36))) Id,n.SenderName,CAST(n.Message AS nvarchar(max)) Message,n.CreatedAt,r.ShownAt,r.RecipientName
                     FROM dbo.POS365_NoticeReceipt r JOIN dbo.POS365_Notice n ON n.NoticeId=r.NoticeId
                     WHERE r.RecipientId=@me AND r.AckAt IS NULL
                     UNION ALL
                     SELECT d.NoticeId,N'Dinámicas',d.Message,d.CreatedAt,r.ShownAt,r.RecipientName
                     FROM dbo.POS365_DynamicNoticeReceipt r JOIN dbo.POS365_DynamicNotice d ON d.NoticeId=r.NoticeId
                     WHERE r.RecipientId=@me AND r.AckAt IS NULL
                    ) x ORDER BY CreatedAt,Id
                    """,db);
                cmd.Parameters.Add("@me",SqlDbType.UniqueIdentifier).Value=me;
                var pending=new List<object>();
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))pending.Add(new {id=rd.GetString(0),sender_name=rd.GetString(1),message=rd.GetString(2),created_at=Ms(rd,3),shown_at=Ms(rd,4),recipient_name=rd.GetString(5)});
                return Results.Ok(new {pending});
            }catch(SqlException ex){return Unavailable(app,"inbox",ex);}
        });
        group.MapGet("",async Task<IResult> (HttpContext context,CancellationToken ct)=>{
            if(Me(context) is not Guid me)return Results.Forbid();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var directory=await Directory(db,null,ct);
                var notices=new List<(Guid Id,string Message,long? Created,List<object> Receipts)>();
                await using(var cmd=new SqlCommand("SELECT TOP(100) NoticeId,Message,CreatedAt FROM dbo.POS365_Notice WHERE SenderId=@me ORDER BY CreatedAt DESC,NoticeId",db))
                {
                    cmd.Parameters.Add("@me",SqlDbType.UniqueIdentifier).Value=me;
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))notices.Add((rd.GetGuid(0),rd.GetString(1),Ms(rd,2),new List<object>()));
                }
                var byId=notices.ToDictionary(n=>n.Id,n=>n.Receipts);
                await using(var cmd=new SqlCommand("""
                    SELECT r.NoticeId,r.RecipientName,r.ShownAt,r.AckAt FROM dbo.POS365_NoticeReceipt r
                    WHERE r.NoticeId IN (SELECT TOP(100) NoticeId FROM dbo.POS365_Notice WHERE SenderId=@me ORDER BY CreatedAt DESC,NoticeId)
                    ORDER BY r.RecipientName
                    """,db))
                {
                    cmd.Parameters.Add("@me",SqlDbType.UniqueIdentifier).Value=me;
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))if(byId.TryGetValue(rd.GetGuid(0),out var list))list.Add(new {recipient_name=rd.GetString(1),shown_at=Ms(rd,2),ack_at=Ms(rd,3)});
                }
                var sender=directory.FirstOrDefault(u=>u.Id==me).Name??context.User.Identity?.Name??"";
                return Results.Ok(new {enabled=await Enabled(db,null,ct),mayConfigure=context.User.IsInRole("Admin"),sender,
                    recipients=directory.Select(u=>new {id=u.Id.ToString(),name=u.Name}),
                    notices=notices.Select(n=>new {id=n.Id.ToString(),message=n.Message,created_at=n.Created,receipts=n.Receipts})});
            }catch(SqlException ex){return Unavailable(app,"list",ex);}
        });
        group.MapPost("",async Task<IResult> (Body body,HttpContext context,CancellationToken ct)=>{
            if(Me(context) is not Guid me)return Results.Forbid();
            var user=context.User.Identity?.Name??"";
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                if(body.Action=="settings")
                {
                    if(!context.User.IsInRole("Admin"))return Results.Json(new {error="Solo un administrador puede activar o desactivar Avisos."},statusCode:403);
                    if(body.Enabled is not bool enabled)return Results.BadRequest(new {error="Estado inválido."});
                    await using var tx=(SqlTransaction)await db.BeginTransactionAsync(ct);
                    if(!await Lock(db,tx,ct))return Results.Conflict(new {error="Otro aviso se está guardando. Reintente."});
                    await using(var cmd=new SqlCommand("""
                        IF EXISTS(SELECT 1 FROM dbo.POS365_AppState WHERE StateKey=@key)
                         UPDATE dbo.POS365_AppState SET Json=@json,Revision=Revision+1,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user WHERE StateKey=@key;
                        ELSE
                         INSERT dbo.POS365_AppState(StateKey,Json,Revision,UpdatedAt,UpdatedBy) VALUES(@key,@json,1,SYSUTCDATETIME(),@user);
                        """,db,tx))
                    {
                        cmd.Parameters.Add("@key",SqlDbType.VarChar,50).Value=SettingsKey;
                        cmd.Parameters.Add("@json",SqlDbType.NVarChar,-1).Value=new JsonObject{["enabled"]=enabled}.ToJsonString();
                        cmd.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=user;
                        await cmd.ExecuteNonQueryAsync(ct);
                    }
                    await tx.CommitAsync(ct);
                    return Results.Ok(new {enabled});
                }
                if(body.Action is "shown" or "ack"&&body.Id is {Length:>9 and <=80} dynamicId&&dynamicId.StartsWith("dynamics:",StringComparison.Ordinal))
                {
                    // Receipts of the automatic dynamics notice (schema 30).
                    await using var cmd=new SqlCommand(body.Action=="ack"
                        ?"UPDATE dbo.POS365_DynamicNoticeReceipt SET ShownAt=ISNULL(ShownAt,SYSUTCDATETIME()),AckAt=ISNULL(AckAt,SYSUTCDATETIME()) OUTPUT inserted.ShownAt,inserted.AckAt WHERE NoticeId=@id AND RecipientId=@me"
                        :"UPDATE dbo.POS365_DynamicNoticeReceipt SET ShownAt=ISNULL(ShownAt,SYSUTCDATETIME()) OUTPUT inserted.ShownAt,inserted.AckAt WHERE NoticeId=@id AND RecipientId=@me",db);
                    cmd.Parameters.Add("@id",SqlDbType.VarChar,80).Value=dynamicId;
                    cmd.Parameters.Add("@me",SqlDbType.UniqueIdentifier).Value=me;
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    if(!await rd.ReadAsync(ct))return Results.NotFound(new {error="Aviso no disponible para este usuario."});
                    return Results.Ok(new {ok=true,shown_at=Ms(rd,0),ack_at=Ms(rd,1)});
                }
                if(body.Action is "shown" or "ack")
                {
                    if(!Guid.TryParse(body.Id,out var id))return Results.BadRequest(new {error="Aviso inválido."});
                    await using var cmd=new SqlCommand(body.Action=="ack"
                        ?"UPDATE dbo.POS365_NoticeReceipt SET ShownAt=ISNULL(ShownAt,SYSUTCDATETIME()),AckAt=ISNULL(AckAt,SYSUTCDATETIME()) OUTPUT inserted.ShownAt,inserted.AckAt WHERE NoticeId=@id AND RecipientId=@me"
                        :"UPDATE dbo.POS365_NoticeReceipt SET ShownAt=ISNULL(ShownAt,SYSUTCDATETIME()) OUTPUT inserted.ShownAt,inserted.AckAt WHERE NoticeId=@id AND RecipientId=@me",db);
                    cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
                    cmd.Parameters.Add("@me",SqlDbType.UniqueIdentifier).Value=me;
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    if(!await rd.ReadAsync(ct))return Results.NotFound(new {error="Aviso no disponible para este usuario."});
                    return Results.Ok(new {ok=true,shown_at=Ms(rd,0),ack_at=Ms(rd,1)});
                }
                var message=(body.Message??"").Trim();
                var picked=(body.Recipients??[]).Select(r=>Guid.TryParse(r,out var g)?g:Guid.Empty).Distinct().ToList();
                if(body.Action!="send"||!Guid.TryParse(body.Id,out var noticeId)||message.Length is 0 or >4000||picked.Count is 0 or >200||picked.Contains(Guid.Empty))
                    return Results.BadRequest(new {error="Escriba un mensaje y seleccione entre 1 y 200 destinatarios."});
                var key=string.Join(",",picked.Select(g=>g.ToString()).Order(StringComparer.Ordinal));
                await using(var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct))
                {
                    if(!await Lock(db,tx,ct))return Results.Conflict(new {error="Otro aviso se está guardando. Reintente."});
                    // A retry with the same identifier confirms the notice already sent instead of sending it twice.
                    await using(var existing=new SqlCommand("SELECT SenderId,Message,RecipientsKey FROM dbo.POS365_Notice WHERE NoticeId=@id",db,tx))
                    {
                        existing.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=noticeId;
                        await using var rd=await existing.ExecuteReaderAsync(ct);
                        if(await rd.ReadAsync(ct))
                            return rd.GetGuid(0)==me&&rd.GetString(1)==message&&rd.GetString(2)==key?Results.Ok(new {ok=true,id=noticeId}):Results.Conflict(new {error="El identificador ya corresponde a otro aviso."});
                    }
                    if(!await Enabled(db,tx,ct))return Results.Json(new {error="Avisos está desactivado. No se permiten nuevos envíos."},statusCode:403);
                    var directory=(await Directory(db,tx,ct)).ToDictionary(u=>u.Id,u=>u.Name);
                    if(picked.Any(id=>!directory.ContainsKey(id)))return Results.BadRequest(new {error="Uno de los destinatarios ya no está activo. Actualice la lista."});
                    var senderName=directory.TryGetValue(me,out var name)?name:user;
                    await using(var insert=new SqlCommand("INSERT dbo.POS365_Notice(NoticeId,SenderId,SenderName,Message,RecipientsKey,CreatedAt) VALUES(@id,@me,@name,@message,@key,SYSUTCDATETIME())",db,tx))
                    {
                        insert.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=noticeId;
                        insert.Parameters.Add("@me",SqlDbType.UniqueIdentifier).Value=me;
                        insert.Parameters.Add("@name",SqlDbType.NVarChar,150).Value=senderName.Length>150?senderName[..150]:senderName;
                        insert.Parameters.Add("@message",SqlDbType.NVarChar,4000).Value=message;
                        insert.Parameters.Add("@key",SqlDbType.NVarChar,-1).Value=key;
                        await insert.ExecuteNonQueryAsync(ct);
                    }
                    foreach(var id in picked)
                    {
                        await using var receipt=new SqlCommand("INSERT dbo.POS365_NoticeReceipt(NoticeId,RecipientId,RecipientName) VALUES(@notice,@id,@name)",db,tx);
                        receipt.Parameters.Add("@notice",SqlDbType.UniqueIdentifier).Value=noticeId;
                        receipt.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
                        receipt.Parameters.Add("@name",SqlDbType.NVarChar,150).Value=directory[id];
                        await receipt.ExecuteNonQueryAsync(ct);
                    }
                    await tx.CommitAsync(ct);
                }
                return Results.Ok(new {ok=true,id=noticeId});
            }catch(SqlException ex){return Unavailable(app,"post",ex);}
        });
    }
}
