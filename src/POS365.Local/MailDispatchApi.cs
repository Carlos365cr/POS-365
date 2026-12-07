using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using MimeKit;

// Administración → Envío por correo (schema 42). Fixed mailboxes get a PDF copy of each confirmed document of the
// types switched on for them, whether or not they are the document's contact. Off until an administrator turns it
// on and picks the Gmail account of Cargas XML → Cuentas.
// Each document save calls TryEnqueue inside its own transaction (through WhatsappApi.TryEnqueue), so the copy is
// queued in SQL with the document and never makes the save fail. The sender below runs on the server every 30 s and
// sends one message at a time: without internet the row waits and is retried (1, 5, 15, then every 30 minutes), so
// nothing is lost and nothing piles up in memory. A message whose connection broke after Gmail took it is
// "uncertain" and is only sent again with Reintentar, so nobody gets it twice by accident.
internal static partial class MailDispatchApi
{
    // Switch of each document kind in the recipients table.
    static readonly string[] Types=["purchase","cashout","cxc","cxp","notes","closing"];
    static string? TypeOf(string kind)=>kind switch{
        "purchase"=>"purchase","cash-out"=>"cashout","cxc-receipt"=>"cxc","cxp-payment"=>"cxp",DailyClosing=>"closing",
        _ when kind.StartsWith("note-",StringComparison.Ordinal)=>"notes",_=>null};
    [GeneratedRegex(@"^[a-z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?\.[a-z]{2,}$",RegexOptions.IgnoreCase)] private static partial Regex Address();
    const string Unconfirmed="Se cortó la conexión cuando el correo (Gmail o Hotmail) recibía el mensaje. Revise Enviados en la cuenta antes de usar Reintentar.";
    const string Offline="Sin conexión a internet o el correo (Gmail o Hotmail) no responde. Se reintentará solo.";

    enum Outcome{Transient,Auth,Rejected,Uncertain}
    sealed class SendFailure(Outcome outcome,string message):Exception(message){public Outcome Outcome{get;}=outcome;}
    sealed record Recipient(string Email,bool Active,HashSet<string> Types);
    sealed record Setting(bool Enabled,Guid? AccountId,List<Recipient> Recipients,int Version);

    // Shown on the screen: the last problem of the sender and until when it waits before trying again.
    static string? problem;static DateTime waitUntil=DateTime.MinValue;static DateTime lastCleanup=DateTime.MinValue;

    static SqlCommand Cmd(SqlConnection db,SqlTransaction? tx,string sql,params (string Name,object? Value)[] args)
    {
        var c=new SqlCommand(sql,db,tx){CommandTimeout=60};
        foreach(var (name,value) in args)c.Parameters.AddWithValue(name,value??DBNull.Value);
        return c;
    }
    static string Str(JsonNode? n)=>n is JsonValue v?(v.GetValueKind()==JsonValueKind.String?v.GetValue<string>():v.ToJsonString()):"";
    static string Iso(DateTime utc)=>DateTime.SpecifyKind(utc,DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);

    static List<Recipient> ParseRecipients(string json)
    {
        var list=new List<Recipient>();
        if(JsonNode.Parse(json) is not JsonArray a)return list;
        foreach(var r in a.OfType<JsonObject>())
        {
            var types=new HashSet<string>(StringComparer.Ordinal);
            if(r["types"] is JsonObject t)foreach(var (k,v) in t)if(Types.Contains(k)&&v is JsonValue b&&b.GetValueKind()==JsonValueKind.True)types.Add(k);
            list.Add(new(Str(r["email"]),r["active"] is JsonValue on&&on.GetValueKind()==JsonValueKind.True,types));
        }
        return list;
    }
    static JsonArray RecipientsJson(IEnumerable<Recipient> list)=>new(list.Select(r=>(JsonNode)new JsonObject{
        ["email"]=r.Email,["active"]=r.Active,["types"]=new JsonObject(Types.Select(t=>new KeyValuePair<string,JsonNode?>(t,r.Types.Contains(t))))}).ToArray());
    // Reenviar al correo suggests the mailboxes of Envío por correo that receive this kind of document.
    internal static async Task<List<string>> RecipientsFor(SqlConnection db,string kind,CancellationToken ct)=>TypeOf(kind) is {} type?ActiveFor(await Read(db,null,ct),type):[];
    static List<string> ActiveFor(Setting s,string type)=>s.Recipients.Where(r=>r.Active&&r.Types.Contains(type)).Select(r=>r.Email).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    static async Task<Setting> Read(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        await using var cmd=Cmd(db,tx,"SELECT Enabled,AccountId,Recipients,Version FROM dbo.POS365_MailDispatchSetting WHERE Id=1");
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(!await rd.ReadAsync(ct))return new(false,null,[],0);
        return new(rd.GetBoolean(0),rd.IsDBNull(1)?null:rd.GetGuid(1),ParseRecipients(rd.GetString(2)),rd.GetInt32(3));
    }

    // ---- Queue: called by every document save, inside its transaction. ----
    internal static async Task TryEnqueue(ILogger logger,SqlConnection db,SqlTransaction tx,string kind,string documentId,string? version,JsonObject document,string contactName,string author,CancellationToken ct)
    {
        if(TypeOf(kind) is null)return;
        await using(var save=Cmd(db,tx,"SAVE TRANSACTION MailDispatchEnqueue"))await save.ExecuteNonQueryAsync(ct);
        try{await Enqueue(db,tx,kind,documentId,version,document,contactName,author,ct);}
        catch(Exception ex) when(ex is SqlException or JsonException or InvalidOperationException)
        {
            logger.LogWarning(ex,"Mail copy of {Kind} {Id} not queued",kind,documentId);
            await using var back=Cmd(db,tx,"ROLLBACK TRANSACTION MailDispatchEnqueue");await back.ExecuteNonQueryAsync(ct);
        }
    }
    static async Task Enqueue(SqlConnection db,SqlTransaction tx,string kind,string documentId,string? version,JsonObject document,string contactName,string author,CancellationToken ct)
    {
        version??=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(document.ToJsonString())))[..16];
        // A changed or annulled document cancels the copies of its older versions that did not leave yet.
        await using(var cancel=Cmd(db,tx,"""
            UPDATE dbo.POS365_MailDispatchJob SET State='cancelled',Error=N'Documento modificado o anulado antes del envío.',UpdatedAt=SYSUTCDATETIME()
            WHERE Kind=@kind AND Document=@doc AND DocVersion<>@version AND State IN('waiting','failed')
            """,("@kind",kind),("@doc",documentId),("@version",version)))
            await cancel.ExecuteNonQueryAsync(ct);
        if(Str(document["state"])=="Anulado"||Str(document["status"])=="annulled")return;
        var setting=await Read(db,tx,ct);
        if(!setting.Enabled||ActiveFor(setting,TypeOf(kind)!).Count==0)return;
        var payload=new JsonObject{["document"]=document.DeepClone(),["contact"]=new JsonObject{["name"]=contactName},["companyHeader"]=await WhatsappApi.CompanyHeader(db,tx,ct)};
        await using var insert=Cmd(db,tx,"""
            IF NOT EXISTS(SELECT 1 FROM dbo.POS365_MailDispatchJob WHERE Kind=@kind AND Document=@doc AND DocVersion=@version)
             INSERT dbo.POS365_MailDispatchJob(Kind,Document,DocVersion,Payload,Author) VALUES(@kind,@doc,@version,@payload,@author)
            """,("@kind",kind),("@doc",documentId),("@version",version),("@payload",payload.ToJsonString()),("@author",author.Length>0?(author.Length>64?author[..64]:author):"Documento confirmado"));
        await insert.ExecuteNonQueryAsync(ct);
    }

    // Subject: the kind of document, its reference and its consecutive when it has one.
    static async Task<string> Subject(SqlConnection db,string kind,string documentId,JsonObject payload,WhatsappApi.Presentation doc,CancellationToken ct)
    {
        var d=payload["document"] as JsonObject??new JsonObject();
        var parts=new List<string>();void Add(string prefix,string value){if(value.Trim().Length>0)parts.Add(prefix+value.Trim());}
        string title;
        switch(kind)
        {
            case "purchase":
            {
                // Same subject as a purchase sent by hand: Compra C-00002 / Factura … / Proveedor.
                var number=doc.Number;
                if(number.Trim().Length==0&&Guid.TryParse(documentId,out var purchase))
                {
                    await using var seq=Cmd(db,null,"SELECT [Sequence] FROM dbo.POS365_PurchaseRecord WHERE PurchaseId=@id UNION ALL SELECT [Sequence] FROM dbo.POS365_PurchaseReturn WHERE ReturnId=@id",("@id",purchase));
                    if(await seq.ExecuteScalarAsync(ct) is string s)number=s;
                }
                return WhatsappApi.PurchaseSubject(d,number);
            }
            case "cash-out":title="Recibo de Control de salidas";Add("Salida ",Str(d["sequence"]));Add("Ref. ",Str(d["reference"]));break;
            case "cxc-receipt":title="Recibo CXC";Add("Recibo ",doc.Number);Add("Ref. ",Str(d["reference"]));break;
            case "cxp-payment":title="Pago CXP";Add("Ref. ",Str(d["document"]));Add("Salida ",Str(d["cashOutNumber"]));break;
            default:title=doc.Title;Add("N.º ",doc.Number);Add("Factura ",Str(d["invoiceNumber"]));break;
        }
        await using(var older=Cmd(db,null,"SELECT COUNT(*) FROM dbo.POS365_MailDispatchJob WHERE Kind=@kind AND Document=@doc AND State='sent'",("@kind",kind),("@doc",documentId)))
            if(Convert.ToInt32(await older.ExecuteScalarAsync(ct))>0)title+=" (modificado)";
        var subject=string.Join(" · ",new[]{title}.Concat(parts));
        return subject.Length>300?subject[..300]:subject;
    }

    // Gmail over TLS with the app password; each problem says whether trying again later can help.
    static async Task Send(SqlConnection db,IDataProtector protector,MailLogin.MailBox box,List<string> to,string subject,string text,(string Name,byte[] Bytes)? pdf,string messageId,CancellationToken ct,List<(string Name,string Type,byte[] Bytes)>? files=null)
    {
        var message=new MimeMessage();
        message.From.Add(MailboxAddress.Parse(box.Email));
        foreach(var address in to)message.To.Add(MailboxAddress.Parse(address));
        message.Subject=subject;message.MessageId=messageId;
        var n=MailLogin.Name(box.Provider);
        var body=new BodyBuilder{TextBody=text};
        if(pdf is { } file)body.Attachments.Add(file.Name,file.Bytes,new ContentType("application","pdf"));
        foreach(var f in files??[])body.Attachments.Add(f.Name,f.Bytes,ContentType.TryParse(f.Type,out var type)?type:new ContentType("application","octet-stream"));
        message.Body=body.ToMessageBody();
        using var smtp=new SmtpClient{Timeout=files is {Count:>0}?120000:30000};
        var submitted=false;
        try
        {
            await MailLogin.Smtp(smtp,db,protector,box,ct);
            submitted=true;
            await smtp.SendAsync(message,ct);
            try{await smtp.DisconnectAsync(true,ct);}catch(Exception ex) when(ex is not OperationCanceledException){}
        }
        catch(AuthenticationException ex){throw new SendFailure(Outcome.Auth,ex is MailLogin.LoginRejected?ex.Message:MailLogin.Rejected(box.Provider));}
        catch(SmtpCommandException ex)
        {
            if(ex.ErrorCode==SmtpErrorCode.RecipientNotAccepted||(int)ex.StatusCode is 550 or 553)throw new SendFailure(Outcome.Rejected,n+" rechazó una dirección de destino. Revise los correos.");
            if((int)ex.StatusCode is >= 400 and < 500)throw new SendFailure(Outcome.Transient,n+" pidió esperar antes de seguir enviando. Se reintentará solo.");
            throw new SendFailure(Outcome.Rejected,n+" rechazó el envío. Revise la cuenta y use Reintentar.");
        }
        catch(OperationCanceledException){throw new SendFailure(submitted?Outcome.Uncertain:Outcome.Transient,submitted?Unconfirmed:Offline);}
        catch(Exception ex) when(ex is not SendFailure)
        {
            throw new SendFailure(submitted?Outcome.Uncertain:Outcome.Transient,submitted?Unconfirmed:Offline);
        }
    }
    static async Task<MailLogin.MailBox?> Account(SqlConnection db,IDataProtector protector,Guid? id,CancellationToken ct)
    {
        if(id is null){problem="Seleccione la cuenta de correo que envía.";return null;}
        try
        {
            var box=await MailLogin.Read(db,protector,id.Value,ct);
            if(box is null)problem="La cuenta de correo ya no existe en Cargas XML → Cuentas.";
            return box;
        }
        catch(CryptographicException){problem="No se pudo leer la clave de la cuenta de correo. Quítela y guárdela de nuevo en Cargas XML → Cuentas.";return null;}
    }
    static TimeSpan Backoff(int attempts)=>TimeSpan.FromMinutes(attempts switch{<=1=>1,2=>5,3=>15,_=>30});

    // ---- Cierre de caja diario: one summary per day, queued at 11:00 p. m. Costa Rica time. ----
    // The summary is taken at that moment (the closings of the day and the POS sales still open) and waits in the
    // queue like any other copy. If the server was off at 11:00 p. m., the day before is queued when it starts
    // again; older days are not, so nobody gets a pile of old summaries.
    const string DailyClosing="daily-closing";
    static readonly TimeSpan CostaRica=TimeSpan.FromHours(-6);
    static long Cents(JsonNode? n)=>n is JsonValue v&&v.GetValueKind()==JsonValueKind.Number&&decimal.TryParse(v.ToJsonString(),NumberStyles.Float,CultureInfo.InvariantCulture,out var x)?(long)Math.Round(x):0;
    static string Colones(long cents)=>DynamicNoticesApi.Money(cents/100.0,"Colón").Replace("₡","CRC ");

    static async Task QueueDailyClosing(SqlConnection db,Setting setting,CancellationToken ct)
    {
        if(ActiveFor(setting,"closing").Count==0)return;
        var local=DateTime.UtcNow+CostaRica;
        var day=(local.Hour>=23?local.Date:local.Date.AddDays(-1)).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        await using(var exists=Cmd(db,null,"SELECT COUNT(*) FROM dbo.POS365_MailDispatchJob WHERE Kind=@kind AND Document=@day",("@kind",DailyClosing),("@day",day)))
            if(Convert.ToInt32(await exists.ExecuteScalarAsync(ct))>0)return;
        var date=DateTime.ParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture);
        var closings=new JsonArray();
        await using(var cmd=Cmd(db,null,"SELECT Warehouse,Box,Author,CreatedAt,Payload FROM dbo.POS365_PosClosing WHERE Day=@day ORDER BY CreatedAt",("@day",date)))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
            {
                var p=JsonNode.Parse(rd.GetString(4)) as JsonObject??new JsonObject();
                var t=p["totals"] as JsonObject??new JsonObject();var r=p["request"] as JsonObject??new JsonObject();
                var c=new JsonObject{["user"]=Str(p["userName"]),["warehouse"]=rd.GetString(0),["box"]=rd.GetString(1),["author"]=rd.GetString(2),["createdAt"]=Iso(rd.GetDateTime(3))};
                foreach(var k in new[]{"invoices","returns","sales","refunds","netSales","cash","card","sinpe","unknown","voucherUsed","voucherIssued","cashRefund","otherRefund"})c[k]=Cents(t[k]);
                foreach(var k in new[]{"fund","cashIn","cashOut","counted"})c[k]=Cents(r[k]);
                c["expected"]=Cents(p["expected"]);c["difference"]=Cents(p["difference"]);
                closings.Add(c);
            }
        var open=new JsonObject();
        await using(var cmd=Cmd(db,null,"""
            SELECT (SELECT COUNT(*) FROM dbo.POS365_PosSale s WHERE s.SaleDay=@day AND s.Status='completed' AND NOT EXISTS(SELECT 1 FROM dbo.POS365_PosClosingItem i WHERE i.Kind='sale' AND i.RecordId=s.SaleId)),
                   (SELECT ISNULL(SUM(s.TotalCents),0) FROM dbo.POS365_PosSale s WHERE s.SaleDay=@day AND s.Status='completed' AND NOT EXISTS(SELECT 1 FROM dbo.POS365_PosClosingItem i WHERE i.Kind='sale' AND i.RecordId=s.SaleId)),
                   (SELECT COUNT(*) FROM dbo.POS365_PosReturn r WHERE r.ReturnDay=@day AND r.Status='recorded' AND NOT EXISTS(SELECT 1 FROM dbo.POS365_PosClosingItem i WHERE i.Kind='return' AND i.RecordId=r.ReturnId)),
                   (SELECT ISNULL(SUM(r.RefundCents),0) FROM dbo.POS365_PosReturn r WHERE r.ReturnDay=@day AND r.Status='recorded' AND NOT EXISTS(SELECT 1 FROM dbo.POS365_PosClosingItem i WHERE i.Kind='return' AND i.RecordId=r.ReturnId))
            """,("@day",date)))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct)){open["sales"]=rd.GetInt32(0);open["salesCents"]=rd.GetInt64(1);open["returns"]=rd.GetInt32(2);open["refundCents"]=rd.GetInt64(3);}
        var payload=new JsonObject{["day"]=day,["closings"]=closings,["open"]=open,["takenAt"]=Iso(DateTime.UtcNow),["companyHeader"]=await WhatsappApi.CompanyHeader(db,null,ct)};
        await using var insert=Cmd(db,null,"""
            IF NOT EXISTS(SELECT 1 FROM dbo.POS365_MailDispatchJob WHERE Kind=@kind AND Document=@day)
             INSERT dbo.POS365_MailDispatchJob(Kind,Document,DocVersion,Payload,Author) VALUES(@kind,@day,'1',@payload,N'Cierre automático 11:00 p. m.')
            """,("@kind",DailyClosing),("@day",day),("@payload",payload.ToJsonString()));
        await insert.ExecuteNonQueryAsync(ct);
    }

    static WhatsappApi.Presentation DailyClosingPresentation(JsonObject p)
    {
        var company=p["companyHeader"] as JsonObject??new JsonObject();
        var day=DateTime.ParseExact(Str(p["day"]),"yyyy-MM-dd",CultureInfo.InvariantCulture).ToString("dd/MM/yyyy",CultureInfo.InvariantCulture);
        var closings=(p["closings"] as JsonArray??[]).OfType<JsonObject>().ToList();
        var open=p["open"] as JsonObject??new JsonObject();
        string When(JsonNode? iso)=>DateTime.TryParse(Str(iso),CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal,out var u)?(u+CostaRica).ToString("dd/MM/yyyy hh:mm tt",new CultureInfo("es-CR")):"";
        long Sum(string k)=>closings.Sum(c=>Cents(c[k]));
        var name=Str(company["tradeName"]) is {Length:>0} t?t:Str(company["legalName"]) is {Length:>0} l?l:"POS 365";
        var lines=new List<string>{name};
        if(Str(company["legalId"]) is {Length:>0} id)lines.Add("Cédula: "+id);
        lines.Add("");lines.Add("Cierre de caja diario "+day);lines.Add("Resumen tomado: "+When(p["takenAt"]));lines.Add("");
        if(closings.Count==0)lines.Add("No se registró ningún cierre de caja este día.");
        else
        {
            lines.Add("Resumen del día");
            lines.Add("Cierres registrados: "+closings.Count);
            lines.Add("Facturas: "+Sum("invoices")+" · Devoluciones: "+Sum("returns"));
            lines.Add("Ventas: "+Colones(Sum("sales")));lines.Add("Devoluciones: "+Colones(Sum("refunds")));lines.Add("Venta neta: "+Colones(Sum("netSales")));
            lines.Add("Efectivo: "+Colones(Sum("cash"))+" · Tarjeta: "+Colones(Sum("card"))+" · SINPE: "+Colones(Sum("sinpe")));
            if(Sum("unknown")!=0)lines.Add("Otros medios: "+Colones(Sum("unknown")));
            if(Sum("voucherUsed")!=0||Sum("voucherIssued")!=0)lines.Add("Notas de crédito usadas: "+Colones(Sum("voucherUsed"))+" · emitidas: "+Colones(Sum("voucherIssued")));
            lines.Add("Efectivo esperado: "+Colones(Sum("expected"))+" · Contado: "+Colones(Sum("counted"))+" · Diferencia: "+Colones(Sum("difference")));
            lines.Add("");lines.Add("Detalle por cierre");
            var i=0;
            foreach(var c in closings)
            {
                var who=Str(c["user"]) is {Length:>0} u?u:Str(c["author"]);
                var where=new[]{Str(c["warehouse"]) is var w&&w.Length>0&&w!="all"?"Bodega "+w:"",Str(c["box"]) is var b&&b.Length>0&&b!="all"?"Caja "+b:""}.Where(x=>x.Length>0);
                lines.Add(++i+". "+who+(where.Any()?" · "+string.Join(" · ",where):"")+" · "+When(c["createdAt"]));
                lines.Add("   Facturas: "+Cents(c["invoices"])+" · Devoluciones: "+Cents(c["returns"])+" · Venta neta: "+Colones(Cents(c["netSales"])));
                lines.Add("   Efectivo: "+Colones(Cents(c["cash"]))+" · Tarjeta: "+Colones(Cents(c["card"]))+" · SINPE: "+Colones(Cents(c["sinpe"])));
                lines.Add("   Fondo: "+Colones(Cents(c["fund"]))+" · Entradas: "+Colones(Cents(c["cashIn"]))+" · Salidas: "+Colones(Cents(c["cashOut"])));
                lines.Add("   Esperado: "+Colones(Cents(c["expected"]))+" · Contado: "+Colones(Cents(c["counted"]))+" · Diferencia: "+Colones(Cents(c["difference"])));
            }
        }
        lines.Add("");
        var openSales=Cents(open["sales"]);var openReturns=Cents(open["returns"]);
        lines.Add(openSales==0&&openReturns==0?"Todas las ventas POS del día quedaron en un cierre."
            :"Ventas POS del día sin cerrar: "+openSales+" factura(s) por "+Colones(Cents(open["salesCents"]))+(openReturns>0?" y "+openReturns+" devolución(es) por "+Colones(Cents(open["refundCents"])):"")+".");
        return new("Cierre de caja diario",day,lines,"POS365-cierre-diario-"+Str(p["day"])+".pdf");
    }

    // One round of the sender: up to 25 messages, one at a time.
    static async Task Tick(string cs,IDataProtector protector,ILogger logger,CancellationToken stop)
    {
        await using var db=new SqlConnection(cs);await db.OpenAsync(stop);
        // A message that never answered in three minutes (server stopped in the middle) is left as uncertain.
        await using(var stale=Cmd(db,null,"UPDATE dbo.POS365_MailDispatchJob SET State='uncertain',Error=@e,UpdatedAt=SYSUTCDATETIME() WHERE State='sending' AND UpdatedAt<DATEADD(second,-180,SYSUTCDATETIME())",("@e",Unconfirmed)))
            await stale.ExecuteNonQueryAsync(stop);
        if(DateTime.UtcNow-lastCleanup>TimeSpan.FromHours(12))
        {
            lastCleanup=DateTime.UtcNow;
            await using var clean=Cmd(db,null,"DELETE TOP(2000) FROM dbo.POS365_MailDispatchJob WHERE State IN('sent','cancelled') AND UpdatedAt<DATEADD(day,-180,SYSUTCDATETIME())");
            await clean.ExecuteNonQueryAsync(stop);
        }
        var setting=await Read(db,null,stop);
        if(!setting.Enabled){problem=null;return;}
        // Queuing needs no internet, so it happens even while the sender waits for the connection.
        try{await QueueDailyClosing(db,setting,stop);}
        catch(Exception ex) when(ex is SqlException or JsonException or FormatException){logger.LogWarning(ex,"Daily closing summary not queued");}
        if(DateTime.UtcNow<waitUntil)return;
        var account=await Account(db,protector,setting.AccountId,stop);
        if(account is null)return;
        for(var round=0;round<25&&!stop.IsCancellationRequested;round++)
        {
            var attempt=Guid.NewGuid();long id;string kind,document,payloadText;int attempts;
            await using(var claim=Cmd(db,null,"""
                WITH next AS(SELECT TOP(1) * FROM dbo.POS365_MailDispatchJob WITH(UPDLOCK,READPAST,ROWLOCK)
                             WHERE State='waiting' AND NextAttemptAt<=SYSUTCDATETIME() ORDER BY JobId)
                UPDATE next SET State='sending',Attempt=@attempt,Attempts=Attempts+1,UpdatedAt=SYSUTCDATETIME()
                OUTPUT inserted.JobId,inserted.Kind,inserted.Document,inserted.Payload,inserted.Attempts
                """,("@attempt",attempt)))
            await using(var rd=await claim.ExecuteReaderAsync(stop))
            {
                if(!await rd.ReadAsync(stop))break;
                id=rd.GetInt64(0);kind=rd.GetString(1);document=rd.GetString(2);payloadText=rd.GetString(3);attempts=rd.GetInt32(4);
            }
            async Task Finish(string state,string? error,DateTime? next=null,string? subject=null,List<string>? to=null)
            {
                await using var save=Cmd(db,null,"""
                    UPDATE dbo.POS365_MailDispatchJob SET State=@state,Error=@error,UpdatedAt=SYSUTCDATETIME(),NextAttemptAt=ISNULL(@next,NextAttemptAt),
                     Subject=ISNULL(@subject,Subject),Recipients=ISNULL(@to,Recipients),SentAt=CASE WHEN @state='sent' THEN SYSUTCDATETIME() ELSE SentAt END
                    WHERE JobId=@id AND Attempt=@attempt
                    """,("@state",state),("@error",error),("@next",next),("@subject",subject),("@to",to is null?null:JsonSerializer.Serialize(to)),("@id",id),("@attempt",attempt));
                await save.ExecuteNonQueryAsync(CancellationToken.None);
            }
            var to=ActiveFor(setting,TypeOf(kind)??"");
            if(to.Count==0){await Finish("cancelled","Ningún correo activo recibe este tipo de envío.");continue;}
            string subject;WhatsappApi.Presentation doc;byte[] pdf;string note;
            try
            {
                var payload=await WhatsappApi.SavedPurchase(db,null,kind,JsonNode.Parse(payloadText) as JsonObject??throw new JsonException(),stop);
                if(kind==DailyClosing)
                {
                    doc=DailyClosingPresentation(payload);
                    var count=(payload["closings"] as JsonArray)?.Count??0;
                    subject="Cierre de caja diario · "+doc.Number+" · "+(count==1?"1 cierre":count+" cierres");
                }
                else
                {
                    doc=WhatsappApi.Present(kind,payload);
                    subject=await Subject(db,kind,document,payload,doc,stop);
                }
                pdf=await WhatsappApi.DocumentPdf(db,null,kind,payload,doc,stop);
                note=kind=="purchase"&&payload["document"] is JsonObject pd&&WhatsappApi.PurchaseNote(pd) is {Length:>0} pn?"\n\nNOTA: "+pn:"";
            }
            catch(Exception ex) when(ex is JsonException or InvalidOperationException or FormatException or ArgumentException)
            {
                logger.LogWarning(ex,"Mail copy {Id} could not be prepared",id);
                await Finish("failed","No se pudo preparar el PDF del documento.");continue;
            }
            // A purchase or return also takes the files attached to it (schema 54); WhatsApp keeps only the PDF.
            var (files,left)=kind=="purchase"?await PurchaseOriginalApi.MailFiles(db,document,PurchaseOriginalApi.MailRoom-pdf.Length,stop):([],[]);
            var text="Adjuntamos "+doc.Title.ToLowerInvariant()+" "+doc.Number+".\n\n"+string.Join("\n",doc.Lines.Where(l=>l.Length>0).Take(12))+note+PurchaseOriginalApi.MailNote(files.Count,left)+"\n\nEnviado automáticamente por POS 365 (Administración → Envío por correo).";
            try
            {
                await Send(db,protector,account,to,subject,text,(doc.Filename,pdf),"pos365-mail-"+id+"-"+attempts+"@pos365.document",stop,files);
                await Finish("sent",null,subject:subject,to:to);problem=null;
            }
            catch(SendFailure ex)
            {
                switch(ex.Outcome)
                {
                    case Outcome.Transient:
                        var wait=Backoff(attempts);await Finish("waiting",ex.Message,DateTime.UtcNow+wait,subject,to);
                        problem=ex.Message;waitUntil=DateTime.UtcNow+wait;return;
                    case Outcome.Auth:
                        await Finish("waiting",ex.Message,DateTime.UtcNow.AddMinutes(30),subject,to);
                        problem=ex.Message;waitUntil=DateTime.UtcNow.AddMinutes(30);return;
                    case Outcome.Uncertain:await Finish("uncertain",ex.Message,subject:subject,to:to);break;
                    default:await Finish("failed",ex.Message,subject:subject,to:to);break;
                }
            }
        }
    }

    internal static void Map(WebApplication app,string cs)
    {
        var protector=app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("POS365.PurchaseMail.v1");
        var group=app.MapGroup("/api/mail-dispatch").RequireAuthorization(p=>p.RequireRole("Admin"));
        group.MapGet("",async(CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            var s=await Read(db,null,ct);
            var accounts=new JsonArray();
            await using(var cmd=Cmd(db,null,"SELECT AccountId,Email FROM dbo.POS365_MailAccount ORDER BY Email"))
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))accounts.Add(new JsonObject{["id"]=rd.GetGuid(0).ToString(),["email"]=rd.GetString(1)});
            var counts=new JsonObject{["waiting"]=0,["sending"]=0,["sent"]=0,["failed"]=0,["uncertain"]=0,["cancelled"]=0};
            await using(var cmd=Cmd(db,null,"SELECT State,COUNT(*) FROM dbo.POS365_MailDispatchJob GROUP BY State"))
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))counts[rd.GetString(0)]=rd.GetInt32(1);
            var history=new JsonArray();
            await using(var cmd=Cmd(db,null,"SELECT TOP(150) JobId,Kind,Document,State,Attempts,Subject,Recipients,Error,CreatedAt,UpdatedAt,NextAttemptAt FROM dbo.POS365_MailDispatchJob ORDER BY JobId DESC"))
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))
                    history.Add(new JsonObject{["id"]=rd.GetInt64(0),["kind"]=rd.GetString(1),["document"]=rd.GetString(2),["state"]=rd.GetString(3),["attempts"]=rd.GetInt32(4),
                        ["subject"]=rd.IsDBNull(5)?null:rd.GetString(5),["recipients"]=rd.IsDBNull(6)?null:JsonNode.Parse(rd.GetString(6)),["error"]=rd.IsDBNull(7)?null:rd.GetString(7),
                        ["createdAt"]=Iso(rd.GetDateTime(8)),["updatedAt"]=Iso(rd.GetDateTime(9)),["nextAttemptAt"]=Iso(rd.GetDateTime(10))});
            return Results.Ok(new JsonObject{["enabled"]=s.Enabled,["account"]=s.AccountId?.ToString()??"",["accounts"]=accounts,["recipients"]=RecipientsJson(s.Recipients),
                ["version"]=s.Version,["counts"]=counts,["problem"]=s.Enabled?problem:null,["history"]=history});
        });
        group.MapPost("",async(HttpContext ctx,CancellationToken ct)=>{
            JsonObject? body;
            try{body=await JsonNode.ParseAsync(ctx.Request.Body,cancellationToken:ct) as JsonObject;}catch(JsonException){body=null;}
            if(body is null)return Results.BadRequest(new{error="Solicitud inválida."});
            var user=ctx.User.Identity?.Name??"";var action=Str(body["action"]);
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            if(action=="settings")
            {
                if(body["enabled"] is not JsonValue e||e.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)||body["recipients"] is not JsonArray list)return Results.BadRequest(new{error="Configuración inválida."});
                var recipients=new List<Recipient>();
                foreach(var node in list)
                {
                    if(node is not JsonObject r)return Results.BadRequest(new{error="Configuración inválida."});
                    var email=Str(r["email"]).Trim().ToLowerInvariant();
                    if(email.Length==0)continue;
                    if(email.Length>254||!Address().IsMatch(email))return Results.BadRequest(new{error="Revise el correo "+email+"."});
                    if(recipients.Any(x=>x.Email==email))return Results.BadRequest(new{error="El correo "+email+" está repetido."});
                    var types=new HashSet<string>(StringComparer.Ordinal);
                    if(r["types"] is JsonObject t)foreach(var (k,v) in t)if(Types.Contains(k)&&v is JsonValue b&&b.GetValueKind()==JsonValueKind.True)types.Add(k);
                    recipients.Add(new(email,r["active"] is JsonValue a&&a.GetValueKind()==JsonValueKind.True,types));
                }
                if(recipients.Count>20)return Results.BadRequest(new{error="Máximo 20 correos."});
                var enabled=e.GetValue<bool>();Guid? account=Guid.TryParse(Str(body["account"]),out var g)?g:null;
                if(account is not null)
                    await using(var exists=Cmd(db,null,"SELECT COUNT(*) FROM dbo.POS365_MailAccount WHERE AccountId=@id",("@id",account)))
                        if(Convert.ToInt32(await exists.ExecuteScalarAsync(ct))==0)account=null;
                if(enabled&&account is null)return Results.BadRequest(new{error="Para activar el envío, primero guarde una cuenta de correo (Gmail o Hotmail) en Cargas XML → Cuentas y selecciónela aquí."});
                if(enabled&&!recipients.Any(r=>r.Active&&r.Types.Count>0))return Results.BadRequest(new{error="Para activar el envío, deje al menos un correo activo con un tipo de envío marcado."});
                await using(var save=Cmd(db,null,"""
                    UPDATE dbo.POS365_MailDispatchSetting SET Enabled=@enabled,AccountId=@account,Recipients=@recipients,Version=Version+1,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user
                    WHERE Id=1 AND Version=@version
                    """,("@enabled",enabled),("@account",account),("@recipients",RecipientsJson(recipients).ToJsonString()),("@user",user),("@version",body["version"] is JsonValue vv&&vv.TryGetValue<int>(out var ver)?ver:-1)))
                    if(await save.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new{error="Otra persona cambió esta configuración. Se recargó la pantalla; revise y guarde de nuevo."});
                if(enabled){waitUntil=DateTime.MinValue;problem=null;}
                return Results.Ok(new{ok=true});
            }
            if(action is "retry" or "cancel")
            {
                if(body["id"] is not JsonValue iv||!iv.TryGetValue<long>(out var id))return Results.BadRequest(new{error="Envío inválido."});
                var sql=action=="retry"
                    ?"UPDATE dbo.POS365_MailDispatchJob SET State='waiting',NextAttemptAt=SYSUTCDATETIME(),Error=NULL,UpdatedAt=SYSUTCDATETIME() WHERE JobId=@id AND State IN('waiting','failed','uncertain','cancelled')"
                    :"UPDATE dbo.POS365_MailDispatchJob SET State='cancelled',Error=N'Cancelado por '+@user,UpdatedAt=SYSUTCDATETIME() WHERE JobId=@id AND State IN('waiting','failed','uncertain')";
                await using var cmd=Cmd(db,null,sql,("@id",id),("@user",user));
                if(await cmd.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new{error="Ese envío ya cambió de estado. Se recargó la lista."});
                if(action=="retry")waitUntil=DateTime.MinValue;
                return Results.Ok(new{ok=true});
            }
            if(action=="test")
            {
                var s=await Read(db,null,ct);
                var to=s.Recipients.Where(r=>r.Active).Select(r=>r.Email).ToList();
                if(to.Count==0)return Results.BadRequest(new{error="Guarde al menos un correo activo antes de enviar la prueba."});
                var account=await Account(db,protector,s.AccountId,ct);
                if(account is null)return Results.BadRequest(new{error=problem??"Seleccione la cuenta de correo que envía."});
                try
                {
                    using var limit=CancellationTokenSource.CreateLinkedTokenSource(ct);limit.CancelAfter(TimeSpan.FromSeconds(45));
                    await Send(db,protector,account,to,"Prueba de Envío por correo · POS 365",
                        "Este es un correo de prueba de POS 365 (Administración → Envío por correo).\nSi lo recibió, el envío automático está listo.",null,"pos365-mail-test-"+Guid.NewGuid().ToString("N")+"@pos365.document",limit.Token);
                    return Results.Ok(new{message=MailLogin.Name(account.Provider)+" aceptó la prueba para: "+string.Join(", ",to)+"."});
                }
                catch(SendFailure ex){return Results.BadRequest(new{error=ex.Message});}
            }
            return Results.BadRequest(new{error="Acción inválida."});
        });
        // The sender. Each round waits for the previous one; the row claim (READPAST) keeps two servers on the same
        // database from sending the same message.
        app.Lifetime.ApplicationStarted.Register(()=>_=Task.Run(async()=>{
            var stop=app.Lifetime.ApplicationStopping;
            using var timer=new PeriodicTimer(TimeSpan.FromSeconds(30));
            try
            {
                do
                {
                    try{await Tick(cs,protector,app.Logger,stop);}
                    catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
                    catch(Exception ex){app.Logger.LogWarning("Envío por correo fallo: {Type}",ex.GetType().Name);}
                }
                while(await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
            }
            catch(OperationCanceledException){}
        }));
    }
}
