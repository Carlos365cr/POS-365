using System.Data;
using System.Security.Cryptography;
using System.Xml;
using MailKit;
using UniqueId = MailKit.UniqueId;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;

// Cargas XML -> "Sincronizar cada N minutos" in SQL Server (schema 33), a port of recepcion-correo/automatico.js
// of version 1.97. A timer in this server checks every minute which saved Gmail account is due, reads at most
// five new mails per round (by UID, read-only), saves their XML in POS365_PurchaseInbox the same way as
// "Cargar XML desde correos", and plans the next round: the chosen interval, or one minute when mail is left
// or something failed (the failure stays as a notice on the screen).
internal static class MailSyncApi
{
    internal static readonly int[] MinutesAllowed=[5,10,15,20,30,60,120,180,720,1440];
    const int MailsPerRound=5;
    const int LeaseSeconds=240;
    public sealed record PlanInput(int Minutes,string? Since);

    sealed class SyncNotice(string message):Exception(message);

    static DateOnly TodayCostaRica()=>DateOnly.FromDateTime(DateTime.UtcNow.AddHours(-6));
    static SqlCommand Cmd(SqlConnection db,string sql,params (string Name,object? Value)[] args)
    {
        var c=new SqlCommand(sql,db);
        foreach(var (name,value) in args)c.Parameters.AddWithValue(name,value??DBNull.Value);
        return c;
    }
    internal static (string Email,string Password,string Receiver)? Login(IDataProtector protector,SqlDataReader rd,int emailAt)
    {
        try{return (rd.GetString(emailAt),protector.Unprotect(rd.GetString(emailAt+1)),rd.GetString(emailAt+2));}
        catch(CryptographicException){return null;}
    }
    static async Task<ImapClient> Open(SqlConnection db,IDataProtector protector,MailLogin.MailBox box,CancellationToken ct)
    {
        var client=new ImapClient{Timeout=30000};
        try
        {
            try{await MailLogin.Imap(client,db,protector,box,ct);}
            catch(AuthenticationException ex){throw new SyncNotice(ex.Message);}
            await client.Inbox.OpenAsync(FolderAccess.ReadOnly,ct);
            return client;
        }
        catch{client.Dispose();throw;}
    }

    // auto-list of the original: the interval, the last completed round of each account and the first notice.
    static async Task<object> Status(string cs,CancellationToken ct)
    {
        await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
        int minutes=0;string notice="";var completed=new List<object>();
        await using(var cmd=Cmd(db,"SELECT Minutes FROM dbo.POS365_MailSyncPlan WHERE Id=1"))
            if(await cmd.ExecuteScalarAsync(ct) is int m)minutes=m;
        await using(var cmd=Cmd(db,"SELECT TOP(1) a.Email,p.Notice FROM dbo.POS365_MailSyncProgress p JOIN dbo.POS365_MailAccount a ON a.AccountId=p.AccountId WHERE p.Notice<>N'' ORDER BY a.CreatedAt"))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct))notice=rd.GetString(0)+" · "+rd.GetString(1);
        await using(var cmd=Cmd(db,"SELECT a.Email,p.CompletedAt,p.XmlCount FROM dbo.POS365_MailAccount a LEFT JOIN dbo.POS365_MailSyncProgress p ON p.AccountId=a.AccountId ORDER BY a.CreatedAt,a.Email"))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
                completed.Add(new{email=rd.GetString(0),
                    completed_at=rd.IsDBNull(1)?(long?)null:new DateTimeOffset(DateTime.SpecifyKind(rd.GetDateTime(1),DateTimeKind.Utc)).ToUnixTimeMilliseconds(),
                    xml_count=rd.IsDBNull(2)?(int?)null:rd.GetInt32(2)});
        return new{completed,minutes,notice};
    }

    // Starting point of an account: from the next new mail, or from a day when a manual load already ran.
    static async Task AddProgress(SqlConnection db,IDataProtector protector,Guid id,string email,string protectedPassword,string provider,DateOnly? since,CancellationToken ct)
    {
        string password;
        try{password=protector.Unprotect(protectedPassword);}
        catch(CryptographicException){throw new SyncNotice("No se pudo descifrar la cuenta "+email+". Quítela y guárdela de nuevo.");}
        using var client=await Open(db,protector,new(id,provider,email,password),ct);
        var inbox=client.Inbox;
        if(inbox.UidValidity==0||inbox.UidNext is not UniqueId next)throw new SyncNotice(MailLogin.Name(provider)+" no confirmó el punto inicial.");
        await client.DisconnectAsync(true,ct);
        await using var cmd=Cmd(db,"""
            IF NOT EXISTS(SELECT 1 FROM dbo.POS365_MailSyncProgress WHERE AccountId=@id)
             INSERT dbo.POS365_MailSyncProgress(AccountId,UidValidity,LastUid,SinceDay,Due) VALUES(@id,@validity,@uid,@since,SYSUTCDATETIME());
            """,("@id",id),("@validity",(long)inbox.UidValidity),("@uid",since is null?(long)next.Id-1:0L),("@since",(since??TodayCostaRica()).ToDateTime(TimeOnly.MinValue)));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // One round of one account (revisarBuzon with maxCorreos 5 and reintentarErrores).
    static async Task Round(string cs,IDataProtector protector,ILogger logger,Guid id,int minutes,CancellationToken ct)
    {
        var lease=Guid.NewGuid();
        await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
        await using(var claim=Cmd(db,"""
            UPDATE dbo.POS365_MailSyncProgress SET Lease=@lease,LeaseUntil=DATEADD(second,@seconds,SYSUTCDATETIME())
            WHERE AccountId=@id AND Due<=SYSUTCDATETIME() AND (LeaseUntil IS NULL OR LeaseUntil<=SYSUTCDATETIME())
              AND (SELECT Minutes FROM dbo.POS365_MailSyncPlan WHERE Id=1)=@minutes
            """,("@lease",lease),("@seconds",LeaseSeconds),("@id",id),("@minutes",minutes)))
            if(await claim.ExecuteNonQueryAsync(ct)!=1)return;
        long validity=0,last=0;DateOnly since=TodayCostaRica();string email="",password="",receiver="",provider=MailLogin.Gmail;bool readable=true;
        await using(var read=Cmd(db,"SELECT p.UidValidity,p.LastUid,p.SinceDay,a.Email,a.ProtectedPassword,a.ReceiverId,a.Provider FROM dbo.POS365_MailSyncProgress p JOIN dbo.POS365_MailAccount a ON a.AccountId=p.AccountId WHERE p.AccountId=@id AND p.Lease=@lease",("@id",id),("@lease",lease)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
        {
            if(!await rd.ReadAsync(ct))return;
            validity=rd.GetInt64(0);last=rd.GetInt64(1);since=DateOnly.FromDateTime(rd.GetDateTime(2));
            var login=Login(protector,rd,3);if(login is null)readable=false;else (email,password,receiver)=login.Value;
            provider=rd.GetString(6);
        }
        var done=new Dictionary<string,(long Validity,long Last)>(StringComparer.Ordinal);
        await using(var read=Cmd(db,"SELECT Folder,UidValidity,LastUid FROM dbo.POS365_MailSyncFolder WHERE AccountId=@id",("@id",id)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))done[rd.GetString(0)]=(rd.GetInt64(1),rd.GetInt64(2));
        var delay=TimeSpan.FromMinutes(minutes);string notice="";bool complete=false;
        try
        {
            if(!readable)throw new SyncNotice("No se pudo descifrar la cuenta. Quítela y guárdela de nuevo.");
            using var client=await Open(db,protector,new(id,provider,email,password),ct);
            // Reads up to "max" new mails of one folder and saves after each one where it went.
            async Task<(int Taken,bool More)> Scan(IMailFolder folder,long validity,long last,int max)
            {
                // If the server recreated the folder its UIDs start again.
                if(validity!=0&&folder.UidValidity!=0&&validity!=folder.UidValidity)last=0;
                validity=folder.UidValidity;
                // One day of margin for time zones. "n:*" always returns the last mail even when its UID is lower.
                SearchQuery query=SearchQuery.Uids(new UniqueIdRange(new UniqueId((uint)Math.Min(last+1,uint.MaxValue)),UniqueId.MaxValue));
                if(last==0)query=query.And(SearchQuery.DeliveredAfter(since.AddDays(-1).ToDateTime(TimeOnly.MinValue)));
                var uids=(await folder.SearchAsync(query,ct)).Where(u=>u.Id>last).OrderBy(u=>u.Id).ToList();
                var batch=uids.Take(max).ToList();var where=(folder==client.Inbox?"":folder.Name+", ")+"correo ";
                foreach(var uid in batch)
                {
                    var summaries=await folder.FetchAsync(new[]{uid},MessageSummaryItems.Size,ct);
                    if(summaries.Count>0&&summaries[0].Size>15_000_000)throw new SyncNotice("Pendiente de revisar, "+where+uid.Id+": pasa de 15 MB.");
                    var message=await folder.GetMessageAsync(uid,ct);int inserted=0;
                    try
                    {
                        foreach(var bytes in PurchaseInboxApi.XmlParts(message))
                            if(await PurchaseInboxApi.Store(cs,bytes,receiver,email,ct) is "inserted" or "response")inserted++;
                    }
                    catch(Exception ex) when(ex is FormatException or XmlException or InvalidDataException or OverflowException)
                    {throw new SyncNotice("Pendiente de revisar, "+where+uid.Id+": "+(ex is FormatException?ex.Message:"XML o ZIP dañado."));}
                    await using var save=Cmd(db,"""
                        UPDATE dbo.POS365_MailSyncProgress SET RoundCount=RoundCount+@inserted WHERE AccountId=@id AND Lease=@lease;
                        IF @@ROWCOUNT=1
                        BEGIN
                         UPDATE dbo.POS365_MailSyncFolder SET UidValidity=@validity,LastUid=@uid WHERE AccountId=@id AND Folder=@folder;
                         IF @@ROWCOUNT=0 INSERT dbo.POS365_MailSyncFolder(AccountId,Folder,UidValidity,LastUid) VALUES(@id,@folder,@validity,@uid);
                         SELECT 1;
                        END
                        ELSE SELECT 0;
                        """,("@validity",validity),("@uid",(long)uid.Id),("@inserted",inserted),("@id",id),("@lease",lease),("@folder",folder.FullName));
                    if(Convert.ToInt32(await save.ExecuteScalarAsync(ct))!=1)throw new SyncNotice("La programación cambió.");
                    last=uid.Id;
                }
                return (batch.Count,uids.Count>batch.Count);
            }
            // Every folder with received mail, one after another, sharing the five mails of the round. Only the XML
            // attachments of each mail are kept (Spam too).
            int taken=0;bool more=false;
            foreach(var folder in await MailLogin.Folders(client,ct))
            {
                if(folder.FullName.Length>400)continue;
                if(taken>=MailsPerRound){more=true;break;}
                try{if(!folder.IsOpen)await folder.OpenAsync(FolderAccess.ReadOnly,ct);}
                catch(Exception ex) when(ex is ImapCommandException or FolderNotFoundException){continue;}
                var (v,l)=done.TryGetValue(folder.FullName,out var known)?known:folder==client.Inbox?(validity,last):(0L,0L);
                var (count,left)=await Scan(folder,v,l,MailsPerRound-taken);
                taken+=count;more|=left;
            }
            await client.DisconnectAsync(true,ct);
            if(more)delay=TimeSpan.FromMinutes(1);else complete=true;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(SyncNotice ex){delay=TimeSpan.FromMinutes(1);notice=ex.Message;}
        catch(Exception ex)
        {
            logger.LogWarning("Sincronizacion automatica de Gmail fallo: {Type}",ex.GetType().Name);
            delay=TimeSpan.FromMinutes(1);notice="No se pudo revisar el correo. Se reintentará en 1 minuto.";
        }
        await using var finish=Cmd(db,"""
            UPDATE dbo.POS365_MailSyncProgress SET
              CompletedAt=CASE WHEN @complete=1 THEN SYSUTCDATETIME() ELSE CompletedAt END,
              XmlCount=CASE WHEN @complete=1 THEN RoundCount ELSE XmlCount END,
              RoundCount=CASE WHEN @complete=1 THEN 0 ELSE RoundCount END,
              Due=DATEADD(second,@delay,SYSUTCDATETIME()),Lease=NULL,LeaseUntil=NULL,Notice=@notice
            WHERE AccountId=@id AND Lease=@lease
            """,("@complete",complete),("@delay",(int)delay.TotalSeconds),("@notice",notice.Length>500?notice[..500]:notice),("@id",id),("@lease",lease));
        await finish.ExecuteNonQueryAsync(CancellationToken.None);
    }

    // autoTick of the original, every minute while the server runs.
    static async Task Tick(string cs,IDataProtector protector,ILogger logger,CancellationToken ct)
    {
        int minutes;var due=new List<Guid>();var missing=new List<(Guid Id,string Email,string Password,string Provider)>();
        await using(var db=new SqlConnection(cs))
        {
            await db.OpenAsync(ct);
            await using(var exists=Cmd(db,"SELECT OBJECT_ID(N'dbo.POS365_MailSyncPlan')"))
                if(await exists.ExecuteScalarAsync(ct) is not int)return;
            await using(var plan=Cmd(db,"SELECT Minutes FROM dbo.POS365_MailSyncPlan WHERE Id=1 AND Minutes>0"))
                if(await plan.ExecuteScalarAsync(ct) is int m)minutes=m;else return;
            // An account saved while the plan is on starts from its next new mail.
            await using(var cmd=Cmd(db,"SELECT a.AccountId,a.Email,a.ProtectedPassword,a.Provider FROM dbo.POS365_MailAccount a WHERE NOT EXISTS(SELECT 1 FROM dbo.POS365_MailSyncProgress p WHERE p.AccountId=a.AccountId)"))
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))missing.Add((rd.GetGuid(0),rd.GetString(1),rd.GetString(2),rd.GetString(3)));
            foreach(var (id,email,password,provider) in missing)
                try{await AddProgress(db,protector,id,email,password,provider,null,ct);}
                catch(Exception ex) when(ex is not OperationCanceledException){logger.LogWarning("Cuenta Gmail sin punto inicial: {Type}",ex.GetType().Name);}
            await using(var cmd=Cmd(db,"SELECT AccountId FROM dbo.POS365_MailSyncProgress WHERE Due<=SYSUTCDATETIME() AND (LeaseUntil IS NULL OR LeaseUntil<=SYSUTCDATETIME()) ORDER BY Due"))
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))due.Add(rd.GetGuid(0));
        }
        foreach(var id in due)await Round(cs,protector,logger,id,minutes,ct);
    }

    internal static void Map(WebApplication app,RouteGroupBuilder group,string cs)
    {
        var protector=app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("POS365.PurchaseMail.v1");
        group.MapGet("/sync",async(CancellationToken ct)=>Results.Ok(await Status(cs,ct)));
        // auto-set of the original.
        group.MapPost("/sync",async(PlanInput input,HttpContext ctx,CancellationToken ct)=>{
            if(input.Minutes!=0&&!MinutesAllowed.Contains(input.Minutes))return Results.BadRequest(new{error="Seleccione un intervalo válido."});
            DateOnly? since=DateOnly.TryParseExact(input.Since??"","yyyy-MM-dd",out var day)&&day<=TodayCostaRica()?day:null;
            try
            {
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var accounts=new List<(Guid Id,string Email,string Password,string Provider)>();
                await using(var cmd=Cmd(db,"SELECT a.AccountId,a.Email,a.ProtectedPassword,a.Provider FROM dbo.POS365_MailAccount a WHERE NOT EXISTS(SELECT 1 FROM dbo.POS365_MailSyncProgress p WHERE p.AccountId=a.AccountId)"))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))accounts.Add((rd.GetGuid(0),rd.GetString(1),rd.GetString(2),rd.GetString(3)));
                int saved;
                await using(var count=Cmd(db,"SELECT COUNT(*) FROM dbo.POS365_MailAccount"))saved=(int)(await count.ExecuteScalarAsync(ct))!;
                if(input.Minutes>0&&saved==0)return Results.BadRequest(new{error="Guarde primero una cuenta de correo (Gmail o Hotmail)."});
                if(input.Minutes>0)foreach(var (id,email,password,provider) in accounts)
                    try{await AddProgress(db,protector,id,email,password,provider,since,ct);}
                    catch(SyncNotice ex){return Results.BadRequest(new{error=email+": "+ex.Message});}
                await using var save=Cmd(db,"""
                    IF EXISTS(SELECT 1 FROM dbo.POS365_MailSyncPlan WHERE Id=1)
                     UPDATE dbo.POS365_MailSyncPlan SET Minutes=@minutes,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user WHERE Id=1;
                    ELSE INSERT dbo.POS365_MailSyncPlan(Id,Minutes,UpdatedBy) VALUES(1,@minutes,@user);
                    UPDATE dbo.POS365_MailSyncProgress SET Due=SYSUTCDATETIME(),Lease=NULL,LeaseUntil=NULL;
                    """,("@minutes",input.Minutes),("@user",ctx.User.Identity?.Name??""));
                await save.ExecuteNonQueryAsync(ct);
            }
            catch(SyncNotice ex){return Results.BadRequest(new{error=ex.Message});}
            catch(Exception ex) when(ex is not OperationCanceledException and not SqlException)
            {
                app.Logger.LogWarning("Punto inicial de Gmail fallo: {Type}",ex.GetType().Name);
                return Results.BadRequest(new{error="No se pudo conectar con el correo para fijar el punto inicial. Revise las cuentas."});
            }
            return Results.Ok(await Status(cs,ct));
        });
        // The timer. Each tick waits for the previous one, so rounds of the same server never overlap; the lease
        // keeps two servers (or a restart in the middle of a round) from reading the same account at once.
        app.Lifetime.ApplicationStarted.Register(()=>_=Task.Run(async()=>{
            var stop=app.Lifetime.ApplicationStopping;
            using var timer=new PeriodicTimer(TimeSpan.FromMinutes(1));
            try
            {
                do
                {
                    try{await Tick(cs,protector,app.Logger,stop);}
                    catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
                    catch(Exception ex){app.Logger.LogWarning("Reloj de Cargas XML fallo: {Type}",ex.GetType().Name);}
                }
                while(await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
            }
            catch(OperationCanceledException){}
        }));
    }
}
