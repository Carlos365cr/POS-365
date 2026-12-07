using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.SqlClient;
using MimeKit;

// Envío de documentos por Gmail in SQL Server (schema 33), a port of manageDocumentMail of version 1.97.
// The account comes from Cargas XML -> Cuentas (its app password, protected on this server). Each document
// version and list of recipients is sent once: the outbox row keeps Gmail's answer, and a lost connection after
// the message was handed over is "por confirmar", never re-sent on its own. Recibos CXC, Compras and the
// invoices and returns of Facturación interna (schema 41) are read from SQL.
internal static partial class DocumentMailApi
{
    // Control de salidas and Pago CXP (Reenviar al correo of their Consultar) are found by their number too.
    static readonly string[] Kinds=["purchase","internal-invoice","internal-return","cxc-receipt","cash-out","cxp-payment"];
    [GeneratedRegex(@"^[a-z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?\.[a-z]{2,}$",RegexOptions.IgnoreCase)] private static partial Regex Address();
    [GeneratedRegex(@"^[a-f0-9-]{36}$",RegexOptions.IgnoreCase)] private static partial Regex Uuid();
    const string Unconfirmed="No se pudo confirmar la entrega. Revise Enviados en la cuenta de correo antes de reenviar.";

    sealed class MailFailure(string message,bool uncertain):Exception(message){public bool Uncertain{get;}=uncertain;}
    sealed record Account(Guid Id,string Email);
    sealed record Configuration(List<Account> Accounts,Account? Selected,bool Enabled);

    static SqlCommand Cmd(SqlConnection db,string sql,params (string Name,object? Value)[] args)
    {
        var c=new SqlCommand(sql,db);
        foreach(var (name,value) in args)c.Parameters.AddWithValue(name,value??DBNull.Value);
        return c;
    }
    static string Iso(DateTime utc)=>DateTime.SpecifyKind(utc,DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
    static string Digest(string text)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    static async Task<Configuration> Config(SqlConnection db,CancellationToken ct)
    {
        var accounts=new List<Account>();
        await using(var cmd=Cmd(db,"SELECT AccountId,Email FROM dbo.POS365_MailAccount ORDER BY Email"))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))accounts.Add(new(rd.GetGuid(0),rd.GetString(1)));
        Guid? saved=null;bool? enabled=null;
        await using(var cmd=Cmd(db,"SELECT AccountId,Enabled FROM dbo.POS365_DocumentMailSetting WHERE Id=1"))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct)){saved=rd.IsDBNull(0)?null:rd.GetGuid(0);enabled=rd.GetBoolean(1);}
        // Without a saved choice, a single account is used and sending is on (as in the original).
        var account=enabled is null?(accounts.Count==1?accounts[0]:null):accounts.FirstOrDefault(a=>a.Id==saved);
        return new(accounts,account,enabled??accounts.Count==1);
    }
    static object ConfigJson(Configuration c)=>new{accounts=c.Accounts.Select(a=>new{id=a.Id,email=a.Email}),account=c.Selected?.Id.ToString()??"",email=c.Selected?.Email??"",enabled=c.Enabled};

    static List<string> Addresses(JsonNode? value)
    {
        IEnumerable<string> list=value is JsonArray a?a.Select(v=>v?.ToString()??""):Regex.Split(value is JsonValue s&&s.GetValueKind()==JsonValueKind.String?s.GetValue<string>():"","[,;]");
        var result=list.Select(v=>v.Trim().ToLowerInvariant()).Where(v=>v.Length>0).Distinct().Order(StringComparer.Ordinal).ToList();
        if(result.Count==0||result.Count>10||result.Any(v=>v.Length>254||!Address().IsMatch(v)))throw new MailFailure("Ingrese de uno a diez correos válidos, separados por coma.",false);
        return result;
    }

    // documentMailSource: the confirmed document and its version.
    static async Task<(JsonObject Payload,string Version)> Source(SqlConnection db,string kind,string id,CancellationToken ct)
    {
        JsonObject? document=null;string version="1";
        if(kind=="cxc-receipt")
        {
            await using var cmd=Cmd(db,"SELECT Version,Payload FROM dbo.POS365_CxcReceipt WHERE Id=@id",("@id",id));
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            if(await rd.ReadAsync(ct)){document=CxcApi.Row(id,rd.GetInt32(0),rd.GetString(1));version=rd.GetInt32(0).ToString(CultureInfo.InvariantCulture);}
        }
        else if(kind=="purchase"&&Guid.TryParse(id,out var purchase))
        {
            // The document as the Compras screen saved it; purchases entered by Cargas XML are built from SQL.
            if(await PurchaseOriginalApi.Saved(db,purchase,ct) is var (saved,savedVersion)){document=saved;version=savedVersion;}
            else
            {
                var found=await WhatsappApi.PurchaseDocument(db,null,purchase,ct);
                if(found.Document is not null){document=found.Document;version=found.Version;}
            }
        }
        else if(kind is "internal-invoice" or "internal-return")
        {
            // The saved invoice (00000001) or return (D00000001); its version is the digest of the request, as in 1.97.
            var prefix=kind=="internal-return"?"D":"";
            if(id.Length==prefix.Length+8&&id.StartsWith(prefix,StringComparison.Ordinal)&&int.TryParse(id[prefix.Length..],NumberStyles.None,CultureInfo.InvariantCulture,out var number))
            {
                await using var cmd=Cmd(db,"SELECT Payload FROM dbo.POS365_InternalDocument WHERE Kind=@k AND Number=@n",("@k",kind=="internal-return"?"D":"F"),("@n",number));
                if(await cmd.ExecuteScalarAsync(ct) is string payload&&JsonNode.Parse(payload) is JsonObject bill)
                {
                    bill["documentKind"]=kind=="internal-return"?"return":"invoice";document=bill;
                    version=CxcApi.Or(bill["requestDigest"],bill["recordedAt"]);if(version.Length==0)version="1";
                }
            }
        }
        string? contact=null;
        if(kind=="cash-out")
        {
            await using var find=Cmd(db,"SELECT TOP(1) Id FROM dbo.POS365_CashOut WHERE [Sequence]=@id OR CONVERT(nvarchar(36),Id)=@id",("@id",id));
            if(await find.ExecuteScalarAsync(ct) is Guid cashOut&&await WhatsappApi.CashOutCopy(db,null,cashOut,ct) is var (entry,copy))
            {
                document=copy;contact=entry.ContactName;version=entry.Revision.ToString(CultureInfo.InvariantCulture);
            }
        }
        else if(kind=="cxp-payment"&&await WhatsappApi.CxpCopy(db,null,id,ct) is var (payment,_,name,_))
        {
            document=payment;contact=name;version=payment["updatedAt"]?.ToString() is {Length:>0} u?u:"1";
        }
        if(document is null)throw new MailFailure("El documento aún no está confirmado en el servidor. No se envió el correo.",false);
        var result=new JsonObject{["document"]=document,["companyHeader"]=await WhatsappApi.CompanyHeader(db,null,ct)};
        if(contact is not null)result["contact"]=new JsonObject{["name"]=contact};
        return (result,version);
    }

    // sendGmailDocument: SMTP over TLS with the app password. After the message is handed to Gmail a cut connection
    // has an unknown outcome, so it is reported as uncertain and never sent again automatically.
    static async Task Send(SqlConnection db,IDataProtector protector,MailLogin.MailBox box,string key,List<string> to,string subject,string text,string filename,byte[] pdf,CancellationToken ct,List<(string Name,string Type,byte[] Bytes)>? files=null)
    {
        var message=new MimeMessage();
        message.From.Add(MailboxAddress.Parse(box.Email));var n=MailLogin.Name(box.Provider);
        foreach(var address in to)message.To.Add(MailboxAddress.Parse(address));
        message.Subject=subject;message.MessageId=key+"@pos365.document";
        var body=new BodyBuilder{TextBody=text};
        body.Attachments.Add(filename,pdf,new ContentType("application","pdf"));
        foreach(var f in files??[])body.Attachments.Add(f.Name,f.Bytes,ContentType.TryParse(f.Type,out var type)?type:new ContentType("application","octet-stream"));
        message.Body=body.ToMessageBody();
        using var smtp=new SmtpClient{Timeout=files is {Count:>0}?120000:20000};
        var submitted=false;
        try
        {
            await MailLogin.Smtp(smtp,db,protector,box,ct);
            submitted=true;
            await smtp.SendAsync(message,ct);
            try{await smtp.DisconnectAsync(true,ct);}catch(Exception ex) when(ex is not OperationCanceledException){}
        }
        catch(AuthenticationException ex){throw new MailFailure(ex is MailLogin.LoginRejected?ex.Message:MailLogin.Rejected(box.Provider),false);}
        catch(SmtpCommandException ex)
        {
            throw new MailFailure(ex.ErrorCode==SmtpErrorCode.RecipientNotAccepted||(int)ex.StatusCode is 550 or 553
                ?n+" rechazó una dirección de destino. Revise el correo."
                :n+" rechazó el envío. Revise la cuenta y vuelva a intentar.",false);
        }
        catch(Exception ex) when(ex is not OperationCanceledException)
        {
            throw new MailFailure(submitted?Unconfirmed:"No se pudo completar la conexión segura con "+n+".",submitted);
        }
    }

    internal static void Map(WebApplication app,string cs)
    {
        var protector=app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("POS365.PurchaseMail.v1");
        var group=app.MapGroup("/api/document-mail").RequireAuthorization();
        group.MapGet("",async(string? history,string? address,string? suggest,HttpContext ctx,CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            // Reenviar al correo: the mailboxes of Administración → Envío por correo that receive this kind of document.
            if(suggest is not null)return Results.Ok(new{address=string.Join(", ",await MailDispatchApi.RecipientsFor(db,suggest,ct))});
            // The supplier's Correo in Contactos, to fill the recipient of a purchase (record.supplier.email of the original).
            if(address is not null)
            {
                if(!Guid.TryParse(address,out var purchase))return Results.Ok(new{address=""});
                await using var find=Cmd(db,"""
                    SELECT TOP(2) c.RecordJson FROM dbo.POS365_Purchase p JOIN dbo.POS365_Contact c
                      ON REPLACE(REPLACE(c.Cedula,N' ',N''),N'-',N'') COLLATE DATABASE_DEFAULT=REPLACE(REPLACE(p.SupplierId,N' ',N''),N'-',N'') COLLATE DATABASE_DEFAULT
                    WHERE p.PurchaseId=@id
                    """,("@id",purchase));
                var found=new List<string>();
                await using(var row=await find.ExecuteReaderAsync(ct))while(await row.ReadAsync(ct))found.Add(row.GetString(0));
                var email="";
                if(found.Count==1&&JsonNode.Parse(found[0]) is JsonObject c&&c["fields"] is JsonArray fields)
                    foreach(var f in fields)if(f is JsonArray field&&field.Count>1&&field[0]?.ToString()=="correo"){email=field[1]?.ToString()??"";break;}
                return Results.Ok(new{address=email});
            }
            if(history is null)return Results.Ok(ConfigJson(await Config(db,ct)));
            if(!ctx.User.IsInRole("Admin"))return Results.Json(new{error="Solo un administrador puede ver los envíos."},statusCode:403);
            var rows=new List<object>();
            await using var cmd=Cmd(db,"SELECT TOP(200) Id,Kind,Document,DocVersion,Recipients,State,Attempts,UpdatedAt,Error FROM dbo.POS365_DocumentMailOutbox ORDER BY UpdatedAt DESC");
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
                rows.Add(new{id=rd.GetString(0),kind=rd.GetString(1),document=rd.GetString(2),version=rd.GetString(3),recipients=rd.GetString(4),state=rd.GetString(5),
                    attempts=rd.GetInt32(6),updated_at=Iso(rd.GetDateTime(7)),error=rd.IsDBNull(8)?null:rd.GetString(8)});
            return Results.Ok(new{history=rows});
        });
        group.MapPost("",async(HttpContext ctx,CancellationToken ct)=>{
            JsonObject? body;
            try{body=await JsonNode.ParseAsync(ctx.Request.Body,cancellationToken:ct) as JsonObject;}catch(JsonException){body=null;}
            if(body is null)return Results.BadRequest(new{error="Solicitud inválida."});
            var user=ctx.User.Identity?.Name??"";var action=body["action"]?.ToString();
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            var config=await Config(db,ct);
            if(action=="settings")
            {
                if(!ctx.User.IsInRole("Admin"))return Results.Json(new{error="Solo un administrador puede cambiar el envío."},statusCode:403);
                if(body["enabled"] is not JsonValue e||e.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))return Results.BadRequest(new{error="Seleccione una cuenta de correo guardada en Cargas XML."});
                var enabled=e.GetValue<bool>();Guid? chosen=Guid.TryParse(body["account"]?.ToString(),out var g)&&config.Accounts.Any(a=>a.Id==g)?g:null;
                if(enabled&&chosen is null)return Results.BadRequest(new{error="Seleccione una cuenta de correo guardada en Cargas XML."});
                await using(var save=Cmd(db,"""
                    IF EXISTS(SELECT 1 FROM dbo.POS365_DocumentMailSetting WHERE Id=1)
                     UPDATE dbo.POS365_DocumentMailSetting SET AccountId=@account,Enabled=@enabled,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user WHERE Id=1;
                    ELSE INSERT dbo.POS365_DocumentMailSetting(Id,AccountId,Enabled,UpdatedBy) VALUES(1,@account,@enabled,@user);
                    """,("@account",chosen),("@enabled",enabled),("@user",user)))
                    await save.ExecuteNonQueryAsync(ct);
                return Results.Ok(ConfigJson(await Config(db,ct)));
            }
            var kind=body["kind"]?.ToString()??"";var id=body["id"] is JsonValue iv&&iv.GetValueKind()==JsonValueKind.String?iv.GetValue<string>():"";
            if(action is not ("send" or "pdf")||!Kinds.Contains(kind)||id.Length==0||id.Length>200)return Results.BadRequest(new{error="Documento inválido."});
            if(kind is "purchase" or "cash-out" or "cxp-payment"&&!ctx.User.IsInRole("Admin"))return Results.Json(new{error="Solo un administrador puede enviar este documento."},statusCode:403);
            JsonObject payload;string version;
            try{(payload,version)=await Source(db,kind,id,ct);}
            catch(MailFailure ex){return Results.BadRequest(new{error=ex.Message});}
            if(body["version"] is JsonNode v&&v.GetValueKind()!=JsonValueKind.Null&&v.ToString()!=version)
                return Results.Conflict(new{error="El documento se modificó. Vuelva a consultarlo antes de enviarlo."});
            payload=await WhatsappApi.SavedPurchase(db,null,kind,payload,ct);
            var doc=WhatsappApi.Present(kind,payload);var pdf=await WhatsappApi.DocumentPdf(db,null,kind,payload,doc,ct);
            if(action=="pdf")return Results.Ok(new{filename=doc.Filename,pdf=Convert.ToBase64String(pdf)});
            if(!config.Enabled||config.Selected is null)return Results.Ok(new{state="not-configured",message="Documento guardado. Seleccione la cuenta de envío en Cargas XML → Cuentas."});
            List<string> to;
            try{to=Addresses(body["to"]);}catch(MailFailure ex){return Results.BadRequest(new{error=ex.Message});}
            var resend=body["resend"]?.ToString();
            if(resend is not null&&!Uuid().IsMatch(resend))return Results.BadRequest(new{error="Reenvío inválido."});
            var key=Digest(JsonSerializer.Serialize(new object[]{kind,id,version,to}));if(resend is not null)key=Digest(key+resend);
            var account=config.Selected;
            await using(var insert=Cmd(db,"""
                IF NOT EXISTS(SELECT 1 FROM dbo.POS365_DocumentMailOutbox WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id)
                 INSERT dbo.POS365_DocumentMailOutbox(Id,Kind,Document,DocVersion,Recipients,AccountId,State,CreatedAt,UpdatedAt,Author)
                 VALUES(@id,@kind,@doc,@version,@to,@account,'pending',SYSUTCDATETIME(),SYSUTCDATETIME(),@user);
                -- A send that never answered for three minutes is left as uncertain.
                UPDATE dbo.POS365_DocumentMailOutbox SET State='uncertain',Error=@unconfirmed
                 WHERE Id=@id AND State='sending' AND UpdatedAt<DATEADD(second,-180,SYSUTCDATETIME());
                """,("@id",key),("@kind",kind),("@doc",id),("@version",version),("@to",JsonSerializer.Serialize(to)),("@account",account.Id),("@user",user),("@unconfirmed",Unconfirmed)))
                await insert.ExecuteNonQueryAsync(ct);
            var attempt=Guid.NewGuid();
            await using(var claim=Cmd(db,"UPDATE dbo.POS365_DocumentMailOutbox SET State='sending',Attempt=@attempt,Attempts=Attempts+1,AccountId=@account,UpdatedAt=SYSUTCDATETIME(),Error=NULL WHERE Id=@id AND State IN('pending','failed')",
                ("@attempt",attempt),("@account",account.Id),("@id",key)))
                if(await claim.ExecuteNonQueryAsync(ct)!=1)
                {
                    await using var read=Cmd(db,"SELECT State FROM dbo.POS365_DocumentMailOutbox WHERE Id=@id",("@id",key));
                    var state=(string)(await read.ExecuteScalarAsync(ct))!;
                    return Results.Ok(new{state,message=state switch{
                        "sent"=>"El correo ya fue aceptado para esos destinatarios.",
                        "sending"=>"El envío sigue en curso. Consulte el estado sin volver a procesar el documento.",
                        _=>Unconfirmed}});
                }
            string finalState,message;string? error=null;
            try
            {
                MailLogin.MailBox box;
                try{box=await MailLogin.Read(db,protector,account.Id,ct)??throw new MailFailure("La cuenta de envío ya no existe. Revise Cargas XML.",false);}
                catch(CryptographicException){throw new MailFailure("No se pudo descifrar la cuenta de envío. Quítela y guárdela de nuevo en Cargas XML.",false);}
                var text="Adjuntamos "+doc.Title.ToLowerInvariant()+" "+doc.Number+".\n\n"+string.Join("\n",doc.Lines.Where(l=>l.Length>0).Take(12));
                var subject=kind=="purchase"?WhatsappApi.PurchaseSubject(payload["document"] as JsonObject??new JsonObject(),doc.Number):doc.Title+" "+doc.Number;
                // A purchase or return also takes the files attached to it (schema 54), as many as fit in one message.
                var (files,left)=kind=="purchase"?await PurchaseOriginalApi.MailFiles(db,id,PurchaseOriginalApi.MailRoom-pdf.Length,ct):([],[]);
                if(kind=="purchase"&&payload["document"] is JsonObject pd&&WhatsappApi.PurchaseNote(pd) is {Length:>0} pn)text+="\n\nNOTA: "+pn;
                text+=PurchaseOriginalApi.MailNote(files.Count,left);
                await Send(db,protector,box,key,to,subject,text,doc.Filename,pdf,ct,files);
                finalState="sent";message="Documento guardado. "+MailLogin.Name(box.Provider)+" aceptó el correo para su entrega.";
            }
            catch(MailFailure ex)
            {
                finalState=ex.Uncertain?"uncertain":"failed";error=ex.Uncertain?Unconfirmed:ex.Message;message="Documento guardado. "+error;
            }
            catch(OperationCanceledException)
            {
                finalState="uncertain";error=Unconfirmed;message="Documento guardado. "+Unconfirmed;
            }
            await using(var save=Cmd(db,"UPDATE dbo.POS365_DocumentMailOutbox SET State=@state,UpdatedAt=SYSUTCDATETIME(),Error=@error WHERE Id=@id AND Attempt=@attempt",
                ("@state",finalState),("@error",error),("@id",key),("@attempt",attempt)))
                await save.ExecuteNonQueryAsync(CancellationToken.None);
            return Results.Ok(new{state=finalState,message});
        });
    }
}
