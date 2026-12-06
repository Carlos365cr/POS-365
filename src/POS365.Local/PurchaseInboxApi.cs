using Microsoft.AspNetCore.DataProtection;
using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Search;
using MailKit.Security;
using MimeKit;
using Microsoft.Data.SqlClient;

public static class PurchaseInboxApi
{
    public sealed record SearchInput(DateOnly From, DateOnly To, int Offset = 0, Guid? AccountId = null);
    public sealed record ActiveInput(bool Active);
    static readonly SemaphoreSlim Gate = new(1,1);
    static XElement? Child(XElement? node,string name) =>
        node?.Elements().FirstOrDefault(e=>e.Name.LocalName==name);
    static string Value(XElement? node,string name) => Child(node,name)?.Value.Trim() ?? "";
    static string Digits(string s)=>new(s.Where(char.IsAsciiDigit).ToArray());
    // Tipo de proveedor (Compra, Gastos, Internos) of the saved supplier contacts with these cédulas, matched by their
    // digits; a cédula without a contact, or a contact without the field, is left out (the list says No asignado).
    static async Task<Dictionary<string,string>> SupplierKinds(SqlConnection db,IEnumerable<string> ids,CancellationToken ct)
    {
        var result=new Dictionary<string,string>();
        var wanted=ids.Select(Digits).Where(x=>x.Length>0).Distinct().ToArray();
        if(wanted.Length==0)return result;
        await using var cmd=new SqlCommand("",db);
        var names=new List<string>();
        for(var i=0;i<wanted.Length;i++){names.Add("@c"+i);cmd.Parameters.Add("@c"+i,SqlDbType.NVarChar,100).Value=wanted[i];}
        cmd.CommandText="SELECT REPLACE(REPLACE(Cedula,N'-',N''),N' ',N''),RecordJson FROM dbo.POS365_Contact WHERE IsSupplier=1 AND Status='saved' AND REPLACE(REPLACE(Cedula,N'-',N''),N' ',N'') IN ("+string.Join(",",names)+") ORDER BY IsActive DESC";
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        while(await rd.ReadAsync(ct))
        {
            var cedula=rd.GetString(0);if(result.ContainsKey(cedula))continue;
            try
            {
                var fields=System.Text.Json.Nodes.JsonNode.Parse(rd.GetString(1))?["fields"] as System.Text.Json.Nodes.JsonArray;
                var field=fields?.OfType<System.Text.Json.Nodes.JsonArray>().FirstOrDefault(f=>f.Count>=2&&f[0]?.ToString()=="tipoProveedor");
                var value=field?[1]?.ToString().Trim()??"";
                if(value.Length>0)result[cedula]=value;
            }
            catch(System.Text.Json.JsonException){}
        }
        return result;
    }
    // Cargas XML list amounts. IVA is the taxes with code 01 or 07 (less exoneration). Otros cargos is
    // everything else between the net sale and the document total (selective and other taxes, OtrosCargos), so
    // Subtotal neto (total without IVA) = Subtotal bruto - Descuento + Otros cargos, and Total = Subtotal neto + IVA.
    internal sealed record InboxAmounts(decimal Gross,decimal Discount,decimal Net,decimal Vat,decimal Other);
    static InboxAmounts? Amounts(string xml,decimal total)
    {
        try
        {
            using var sr=new StringReader(xml);
            using var reader=XmlReader.Create(sr,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5_000_000});
            var root=XDocument.Load(reader).Root;
            static decimal Num(string s)=>s.Length==0?0:decimal.Parse(s,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture);
            var summary=Child(root,"ResumenFactura");
            var gross=Num(Value(summary,"TotalVenta"));var discount=Num(Value(summary,"TotalDescuentos"));
            // 4.4 lists each tax in TotalDesgloseImpuesto, already without the tax the issuer assumes (a line's
            // ImpuestoAsumidoEmisorFabrica); 4.3 has no breakdown, so its lines are added.
            var breakdown=summary?.Elements().Where(e=>e.Name.LocalName=="TotalDesgloseImpuesto").ToArray()??[];
            decimal vat=0;
            if(breakdown.Length>0)
                vat=breakdown.Where(e=>Value(e,"Codigo") is "01" or "07").Sum(e=>Num(Value(e,"TotalMontoImpuesto")));
            else
                foreach(var line in Child(root,"DetalleServicio")?.Elements().Where(e=>e.Name.LocalName=="LineaDetalle")??[])
                    foreach(var tax in line.Elements().Where(e=>e.Name.LocalName=="Impuesto"&&Value(e,"Codigo") is "01" or "07"))
                        vat+=Num(Value(tax,"Monto"))-Num(Value(Child(tax,"Exoneracion"),"MontoExoneracion"));
            var net=total-vat;
            return new(gross,discount,net,vat,net-(gross-discount));
        }
        catch(Exception e) when(e is XmlException or FormatException or OverflowException){return null;}
    }
    static string Required(string s,int max) =>
        s.Length>0 && s.Length<=max ? s : throw new FormatException("Campo XML requerido o demasiado largo.");
    // source: the mail account the XML came from (empty for a file loaded by hand).
    internal static async Task<string> Store(string cs,byte[] bytes,string receiver,string source,CancellationToken ct)
    {
        if(bytes.Length>5_000_000) throw new FormatException("XML demasiado grande.");
        using var stream=new MemoryStream(bytes);
        using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5_000_000});
        var doc=XDocument.Load(reader);
        var root=doc.Root ?? throw new FormatException("XML vacio.");
        var type=root.Name.LocalName;
        // Schema 46: the Hacienda answers are kept too, and an account without cédula keeps every XML.
        if(type=="MensajeHacienda") return await StoreResponse(cs,root,bytes,receiver,ct);
        if(type is not ("FacturaElectronica" or "TiqueteElectronico" or "NotaCreditoElectronica" or "NotaDebitoElectronica" or "FacturaElectronicaCompra" or "FacturaElectronicaExportacion")) return "ignored";
        var key=Value(root,"Clave");
        if(!Regex.IsMatch(key,@"^[0-9]{50}$")) throw new FormatException("Clave invalida.");
        var em=Child(root,"Emisor"); var rec=Child(root,"Receptor");
        var supplier=Required(Value(Child(em,"Identificacion"),"Numero"),50);
        var target=Value(Child(rec,"Identificacion"),"Numero");
        if(receiver.Length>0 && target!=receiver) return "ignored";
        var receiverName=Value(rec,"Nombre");if(receiverName.Length>250)receiverName=receiverName[..250];
        var name=Required(Value(em,"Nombre"),250);
        var date=DateTimeOffset.Parse(Value(root,"FechaEmision"),CultureInfo.InvariantCulture);
        var summary=Child(root,"ResumenFactura");
        var currency=Value(Child(summary,"CodigoTipoMoneda"),"CodigoMoneda");
        if(currency.Length==0) currency=Value(summary,"CodigoMoneda");
        if(currency.Length==0) currency="CRC";
        if(!Regex.IsMatch(currency,@"^[A-Z]{3}$")) throw new FormatException("Moneda invalida.");
        var total=decimal.Parse(Value(summary,"TotalComprobante"),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
        if(total<0 || decimal.Round(total,5)!=total) throw new FormatException("Total invalido.");
        var xml=doc.ToString(SaveOptions.DisableFormatting);
        var hash=SHA256.HashData(bytes);
        await using var db=new SqlConnection(cs); await db.OpenAsync(ct);
        await using var cmd=new SqlCommand("""
          INSERT dbo.POS365_PurchaseInbox(DocumentKey,DocumentType,SupplierId,SupplierName,ReceiverId,ReceiverName,IssuedAt,Currency,Total,XmlContent,ContentHash,SourceEmail)
          SELECT @key,@type,@supplier,@name,@receiver,@receiverName,@date,@currency,@total,@xml,@hash,NULLIF(@source,N'')
          WHERE NOT EXISTS(SELECT 1 FROM dbo.POS365_PurchaseInbox WITH(UPDLOCK,HOLDLOCK) WHERE DocumentKey=@key);
          DECLARE @inserted int=@@ROWCOUNT;
          -- An XML saved before schema 50 learns its mail account when it is loaded again from that mail.
          IF @inserted=0 AND @source<>N'' UPDATE dbo.POS365_PurchaseInbox SET SourceEmail=@source WHERE DocumentKey=@key AND SourceEmail IS NULL;
          SELECT @inserted;
          """,db);
        cmd.Parameters.Add("@key",SqlDbType.Char,50).Value=key;
        cmd.Parameters.Add("@type",SqlDbType.NVarChar,40).Value=type;
        cmd.Parameters.Add("@supplier",SqlDbType.NVarChar,50).Value=supplier;
        cmd.Parameters.Add("@name",SqlDbType.NVarChar,250).Value=name;
        cmd.Parameters.Add("@receiver",SqlDbType.NVarChar,50).Value=target.Length>50?target[..50]:target;
        cmd.Parameters.Add("@receiverName",SqlDbType.NVarChar,250).Value=receiverName;
        cmd.Parameters.Add("@date",SqlDbType.DateTimeOffset).Value=date;
        cmd.Parameters.Add("@currency",SqlDbType.Char,3).Value=currency;
        var p=cmd.Parameters.Add("@total",SqlDbType.Decimal);p.Precision=19;p.Scale=5;p.Value=total;
        cmd.Parameters.Add("@xml",SqlDbType.NVarChar,-1).Value=xml;
        cmd.Parameters.Add("@hash",SqlDbType.Binary,32).Value=hash;
        cmd.Parameters.Add("@source",SqlDbType.NVarChar,254).Value=source.Trim().ToLowerInvariant() is {Length:<=254} s?s:"";
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct))==1?"inserted":"duplicate";
    }
    // MensajeHacienda: the answer of Hacienda to an invoice (by its key). A newer answer replaces the older one.
    static async Task<string> StoreResponse(string cs,XElement root,byte[] bytes,string receiver,CancellationToken ct)
    {
        var key=Value(root,"Clave");
        if(!Regex.IsMatch(key,@"^[0-9]{50}$")) throw new FormatException("Clave invalida.");
        var target=Value(root,"NumeroCedulaReceptor");
        if(receiver.Length>0 && target!=receiver) return "ignored";
        var status=Value(root,"Mensaje") switch{"1"=>"ACEPTADA","2"=>"ACEPTADA PARCIALMENTE","3"=>"RECHAZADA",_=>"SIN RESPUESTA"};
        var detail=Value(root,"DetalleMensaje");if(detail.Length>2000)detail=detail[..2000];
        var hash=SHA256.HashData(bytes);
        await using var db=new SqlConnection(cs); await db.OpenAsync(ct);
        await using var cmd=new SqlCommand("""
          IF EXISTS(SELECT 1 FROM dbo.POS365_PurchaseInboxResponse WITH(UPDLOCK,HOLDLOCK) WHERE DocumentKey=@key AND ContentHash=@hash) SELECT 0;
          ELSE IF EXISTS(SELECT 1 FROM dbo.POS365_PurchaseInboxResponse WHERE DocumentKey=@key)
           BEGIN UPDATE dbo.POS365_PurchaseInboxResponse SET Status=@status,Detail=@detail,ReceiverId=@receiver,XmlContent=@xml,ContentHash=@hash,ReceivedAt=SYSUTCDATETIME() WHERE DocumentKey=@key; SELECT 1; END
          ELSE BEGIN INSERT dbo.POS365_PurchaseInboxResponse(DocumentKey,Status,Detail,ReceiverId,XmlContent,ContentHash) VALUES(@key,@status,@detail,@receiver,@xml,@hash); SELECT 1; END
          """,db);
        cmd.Parameters.Add("@key",SqlDbType.Char,50).Value=key;
        cmd.Parameters.Add("@status",SqlDbType.NVarChar,30).Value=status;
        cmd.Parameters.Add("@detail",SqlDbType.NVarChar,2000).Value=detail;
        cmd.Parameters.Add("@receiver",SqlDbType.NVarChar,50).Value=target.Length>50?target[..50]:target;
        cmd.Parameters.Add("@xml",SqlDbType.NVarChar,-1).Value=root.Document!.ToString(SaveOptions.DisableFormatting);
        cmd.Parameters.Add("@hash",SqlDbType.Binary,32).Value=hash;
        await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        cmd.Transaction=tx;
        var changed=Convert.ToInt32(await cmd.ExecuteScalarAsync(ct))==1;
        await tx.CommitAsync(ct);
        return changed?"response":"duplicate";
    }
    internal static IEnumerable<byte[]> XmlParts(MimeMessage message)
    {
        foreach(var part in message.BodyParts.OfType<MimePart>())
        {
            var name=part.FileName??"";
            if(!name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase) && !name.EndsWith(".zip",StringComparison.OrdinalIgnoreCase)) continue;
            using var ms=new MemoryStream();part.Content.DecodeTo(ms);
            if(ms.Length>15_000_000) continue;
            if(name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)){yield return ms.ToArray();continue;}
            ms.Position=0;
            using var zip=new ZipArchive(ms,ZipArchiveMode.Read);
            if(zip.Entries.Count>100) continue;
            long expanded=0;
            foreach(var entry in zip.Entries)
            {
                if(!entry.Name.EndsWith(".xml",StringComparison.OrdinalIgnoreCase)) continue;
                expanded+=entry.Length;
                if(entry.Length>5_000_000 || expanded>20_000_000) break;
                using var input=entry.Open();using var output=new MemoryStream();input.CopyTo(output);
                yield return output.ToArray();
            }
        }
    }
    public sealed record MailAccountInput(string Email,string Password,string ReceiverId);
    // Google shows the app password in groups of four; copied from its page it can carry spaces, non-breaking
    // spaces or invisible characters, which are not part of the password.
    static string AppPassword(string? value) => Regex.Replace(value??"","[\\s\\u200B-\\u200D\\u2060\\uFEFF]","");
    static bool ValidAccount(MailAccountInput a) =>
        a.Email is {Length: > 0 and <= 254} && Regex.IsMatch(a.Email,@"^[^\s@]+@[^\s@]+\.[^\s@]+$") &&
        a.Password is {Length: > 0 and <= 128} &&
        Regex.IsMatch(AppPassword(a.Password),@"^[a-zA-Z0-9]{16}$") &&
        (a.ReceiverId??"").Trim() is {Length: <= 50} r && Regex.IsMatch(r,@"^[0-9]*$");
    static async Task CheckMail(MailAccountInput a,CancellationToken ct)
    {
        using var client=new ImapClient();client.Timeout=15000;
        await client.ConnectAsync("imap.gmail.com",993,SecureSocketOptions.SslOnConnect,ct);
        await client.AuthenticateAsync(a.Email.Trim(),AppPassword(a.Password),ct);
        await client.Inbox.OpenAsync(FolderAccess.ReadOnly,ct);
        await client.DisconnectAsync(true,ct);
    }
    // Reuse the explicit IIS development HTTP switch. Production remains encrypted.
    static bool MailTransportAllowed(WebApplication app,HttpContext ctx) =>
        ctx.Request.IsHttps ||
        (app.Environment.IsEnvironment("IIS-Staging") && app.Configuration.GetValue<bool>("IisTesting:AllowHttp")) ||
        (app.Environment.IsDevelopment() && ctx.Connection.RemoteIpAddress is { } ip && System.Net.IPAddress.IsLoopback(ip));
    static void MapAccounts(RouteGroupBuilder group,WebApplication app,string cs)
    {
        var protector=app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("POS365.PurchaseMail.v1");
        group.MapGet("/accounts",async(CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=new SqlCommand("SELECT AccountId,Email,ReceiverId,Provider FROM dbo.POS365_MailAccount ORDER BY Email",db);
            await using var rd=await cmd.ExecuteReaderAsync(ct);var rows=new List<object>();
            while(await rd.ReadAsync(ct))rows.Add(new {id=rd.GetGuid(0),email=rd.GetString(1),receiverId=rd.GetString(2),provider=rd.GetString(3)});
            return Results.Ok(rows);
        });
        MapMicrosoft(group,app,cs,protector);
        group.MapPost("/accounts/test",async(HttpContext ctx,MailAccountInput input,CancellationToken ct)=>{
            if(!MailTransportAllowed(app,ctx))return Results.StatusCode(426);
            if(!ValidAccount(input))return Results.BadRequest(new{error="Revise correo, contraseña de aplicación de 16 caracteres y cédula (solo números, o vacía para traer todos los XML)."});
            try{await CheckMail(input,ct);return Results.Ok(new{ok=true});}
            catch(AuthenticationException){return Results.BadRequest(new{error="Gmail rechazó el correo o la contraseña de aplicación. Revise que el correo sea el mismo de la cuenta donde creó la contraseña, o cree una nueva."});}
            catch(Exception e) when(e is not OperationCanceledException){return Results.BadRequest(new{error="No se pudo conectar con Gmail o abrir el buzón. Si el correo es de la empresa, el administrador de Google Workspace debe permitir IMAP."});}
        });
        group.MapPost("/accounts",async(HttpContext ctx,MailAccountInput input,CancellationToken ct)=>{
            if(!MailTransportAllowed(app,ctx))return Results.StatusCode(426);
            if(!ValidAccount(input))return Results.BadRequest(new{error="Datos de correo inválidos."});
            if(string.IsNullOrWhiteSpace(app.Configuration["DataProtection:KeyPath"]))return Results.Problem("Configure la carpeta permanente de claves antes de guardar cuentas.",statusCode:503);
            try{await CheckMail(input,ct);}
            catch(Exception e) when(e is not OperationCanceledException){return Results.BadRequest(new{error="No se guardó: Gmail no aceptó la conexión."});}
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=new SqlCommand("""
                INSERT dbo.POS365_MailAccount(AccountId,Email,ProtectedPassword,ReceiverId)
                VALUES(NEWID(),@e,@p,@r)
                """,db);
            cmd.Parameters.Add("@e",SqlDbType.NVarChar,254).Value=input.Email.Trim().ToLowerInvariant();
            cmd.Parameters.Add("@p",SqlDbType.NVarChar,-1).Value=protector.Protect(AppPassword(input.Password));
            cmd.Parameters.Add("@r",SqlDbType.NVarChar,50).Value=(input.ReceiverId??"").Trim();
            try{await cmd.ExecuteNonQueryAsync(ct);return Results.Ok(new{ok=true});}
            catch(SqlException e) when(e.Number is 2601 or 2627){return Results.Conflict(new{error="La cuenta ya existe. Quite la anterior para cambiar la clave."});}
        });
        group.MapDelete("/accounts/{id:guid}",async(HttpContext ctx,Guid id,CancellationToken ct)=>{
            if(!MailTransportAllowed(app,ctx))return Results.StatusCode(426);
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=new SqlCommand("DELETE dbo.POS365_MailAccount WHERE AccountId=@id",db);
            cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
            MailLogin.Forget(id);
            return await cmd.ExecuteNonQueryAsync(ct)==1?Results.Ok(new{ok=true}):Results.NotFound();
        });
    }
    // Hotmail / Outlook: connected with a code typed at microsoft.com/link (see MailLogin).
    public sealed record MicrosoftStart(string Email,string ReceiverId,string ClientId);
    public sealed record MicrosoftPoll(Guid Id);
    static void MapMicrosoft(RouteGroupBuilder group,WebApplication app,string cs,IDataProtector protector)
    {
        group.MapGet("/accounts/microsoft",async(CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            return Results.Ok(new{clientId=await MailLogin.ClientId(db,ct)??""});
        });
        group.MapPost("/accounts/microsoft/start",async(HttpContext ctx,MicrosoftStart input,CancellationToken ct)=>{
            var email=(input.Email??"").Trim().ToLowerInvariant();var receiver=(input.ReceiverId??"").Trim();var clientId=(input.ClientId??"").Trim();
            if(email.Length is 0 or >254||!Regex.IsMatch(email,@"^[^\s@]+@[^\s@]+\.[^\s@]+$"))return Results.BadRequest(new{error="Escriba el correo Hotmail completo."});
            if(receiver.Length>50||!Regex.IsMatch(receiver,@"^[0-9]*$"))return Results.BadRequest(new{error="La cédula receptora va solo con números, o vacía para traer todos los XML."});
            if(!MailLogin.ClientIdFormat.IsMatch(clientId))return Results.BadRequest(new{error="Falta el ID de aplicación de Microsoft (lo da el técnico; tiene la forma xxxxxxxx-xxxx-xxxx-xxxx-xxxxxxxxxxxx)."});
            if(string.IsNullOrWhiteSpace(app.Configuration["DataProtection:KeyPath"]))return Results.Problem("Configure la carpeta permanente de claves antes de guardar cuentas.",statusCode:503);
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using(var exists=new SqlCommand("SELECT COUNT(*) FROM dbo.POS365_MailAccount WHERE Email=@e",db))
            {
                exists.Parameters.Add("@e",SqlDbType.NVarChar,254).Value=email;
                if((int)(await exists.ExecuteScalarAsync(ct))!>0)return Results.Conflict(new{error="La cuenta ya existe. Quite la anterior para conectarla de nuevo."});
            }
            try
            {
                var started=await MailLogin.Start(email,receiver,clientId,ct);
                await MailLogin.SaveClientId(db,clientId,ctx.User.Identity?.Name??"",ct);
                return Results.Ok(new{id=started.Id,userCode=started.UserCode,url=started.Url,interval=started.Interval,expiresIn=started.ExpiresIn});
            }
            catch(InvalidOperationException e){return Results.BadRequest(new{error=e.Message});}
            catch(Exception e) when(e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
            {return Results.BadRequest(new{error="No se pudo hablar con Microsoft. Revise el internet del servidor e intente de nuevo."});}
        });
        group.MapPost("/accounts/microsoft/poll",async(MicrosoftPoll input,CancellationToken ct)=>{
            if(!MailLogin.Waiting.TryGetValue(input.Id,out var pending))return Results.BadRequest(new{error="Esta conexión ya no está activa. Pulse otra vez Conectar con Microsoft."});
            if(pending.Until<DateTime.UtcNow){MailLogin.Waiting.TryRemove(input.Id,out _);return Results.BadRequest(new{error="El código venció. Pulse otra vez Conectar con Microsoft."});}
            if(pending.Next>DateTime.UtcNow)return Results.Ok(new{pending=true});
            MailLogin.Waiting[input.Id]=pending with{Next=DateTime.UtcNow.AddSeconds(pending.Interval)};
            MailLogin.TokenAnswer answer;
            try{answer=await MailLogin.Token("token",new(){["grant_type"]="urn:ietf:params:oauth:grant-type:device_code",["client_id"]=pending.ClientId,["device_code"]=pending.DeviceCode},ct);}
            catch(Exception e) when(e is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException){return Results.Ok(new{pending=true});}
            if(answer.Error is "authorization_pending")return Results.Ok(new{pending=true});
            if(answer.Error is "slow_down"){MailLogin.Waiting[input.Id]=pending with{Interval=pending.Interval+5,Next=DateTime.UtcNow.AddSeconds(pending.Interval+5)};return Results.Ok(new{pending=true});}
            MailLogin.Waiting.TryRemove(input.Id,out _);
            if(answer.Access is null||answer.Refresh is null)
                return Results.BadRequest(new{error=answer.Error switch{
                    "authorization_declined"=>"Se canceló en la página de Microsoft. Pulse otra vez Conectar con Microsoft.",
                    "expired_token"=>"El código venció. Pulse otra vez Conectar con Microsoft.",
                    _=>"Microsoft no dio el permiso. Pulse otra vez Conectar con Microsoft."}});
            try
            {
                using var client=new ImapClient{Timeout=20000};
                await MailLogin.ConnectImap(client,MailLogin.Outlook,pending.Email,answer.Access,ct);
                await client.Inbox.OpenAsync(FolderAccess.ReadOnly,ct);
                await client.DisconnectAsync(true,ct);
            }
            catch(Exception e) when(e is not OperationCanceledException)
            {
                app.Logger.LogWarning("Buzon Hotmail no abrio: {Type}",e.GetType().Name);
                return Results.BadRequest(new{error="Microsoft aceptó, pero no se pudo abrir el buzón de "+pending.Email+". Revise que entró en Microsoft con ese mismo correo."});
            }
            var id=Guid.NewGuid();
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=new SqlCommand("INSERT dbo.POS365_MailAccount(AccountId,Email,ProtectedPassword,ReceiverId,Provider) VALUES(@id,@e,@p,@r,'outlook')",db);
            cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
            cmd.Parameters.Add("@e",SqlDbType.NVarChar,254).Value=pending.Email;
            cmd.Parameters.Add("@p",SqlDbType.NVarChar,-1).Value=protector.Protect(answer.Refresh);
            cmd.Parameters.Add("@r",SqlDbType.NVarChar,50).Value=pending.Receiver;
            try{await cmd.ExecuteNonQueryAsync(ct);}
            catch(SqlException e) when(e.Number is 2601 or 2627){return Results.Conflict(new{error="La cuenta ya existe. Quite la anterior para conectarla de nuevo."});}
            MailLogin.Remember(id,answer.Access,answer.ExpiresIn);
            return Results.Ok(new{ok=true,email=pending.Email});
        });
    }
    public static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/purchases/inbox").RequireAuthorization(p=>p.RequireRole("Admin"));
        group.AddEndpointFilter(async (context,next)=>{
            if(!MailTransportAllowed(app,context.HttpContext))
                return Results.Json(new {error="El acceso HTTP de pruebas no está habilitado."},statusCode:426);
            return await next(context);
        });
        MapAccounts(group,app,cs);
        MailSyncApi.Map(app,group,cs);
        // Buscar (Cargas XML): q matches emisor, receptor (name or cédula, with or without dashes), consecutivo or clave;
        // from/to (yyyy-MM-dd) keep the documents whose Fecha falls in those days of Costa Rica. Without them, the 500
        // most recent, as before.
        group.MapGet("/",async(string? q,string? from,string? to,CancellationToken ct)=>{
            var text=(q??"").Trim();if(text.Length>100)text=text[..100];
            static DateTime? Day(string? v)=>DateTime.TryParseExact(v,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var d)?d:null;
            var fromDay=Day(from);var toDay=Day(to);
            if(fromDay is not null&&toDay is not null&&fromDay>toDay)return Results.BadRequest(new{error="La fecha inicial no puede ser posterior a la final."});
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=new SqlCommand("""
                SELECT TOP(500) i.DocumentKey,i.DocumentType,i.SupplierId,i.SupplierName,i.IssuedAt,i.Currency,i.Total,i.Status,i.ReceiverId,ISNULL(i.ReceiverName,N''),r.Status,r.Detail,i.XmlContent,ISNULL(i.SourceEmail,N''),ISNULL(p.Status,''),i.IsActive
                FROM dbo.POS365_PurchaseInbox i LEFT JOIN dbo.POS365_PurchaseInboxResponse r ON r.DocumentKey=i.DocumentKey
                LEFT JOIN dbo.POS365_Purchase p ON p.DocumentKey=i.DocumentKey
                WHERE (@q=N'' OR i.SupplierName LIKE @like ESCAPE N'!' OR ISNULL(i.ReceiverName,N'') LIKE @like ESCAPE N'!' OR i.DocumentKey LIKE @like ESCAPE N'!'
                       OR (@digits<>N'' AND (REPLACE(i.SupplierId,N'-',N'') LIKE @digitsLike OR REPLACE(i.ReceiverId,N'-',N'') LIKE @digitsLike OR i.DocumentKey LIKE @digitsLike)))
                  AND (@from IS NULL OR CAST(SWITCHOFFSET(i.IssuedAt,'-06:00') AS date)>=@from)
                  AND (@to IS NULL OR CAST(SWITCHOFFSET(i.IssuedAt,'-06:00') AS date)<=@to)
                ORDER BY i.ReceivedAt DESC
                """,db);
            var digits=Regex.Replace(text,@"\D","");
            static string Escape(string v)=>v.Replace("!","!!").Replace("%","!%").Replace("_","!_").Replace("[","![");
            cmd.Parameters.Add("@q",SqlDbType.NVarChar,100).Value=text;
            cmd.Parameters.Add("@like",SqlDbType.NVarChar,320).Value="%"+Escape(text)+"%";
            cmd.Parameters.Add("@digits",SqlDbType.NVarChar,100).Value=digits.Length>=3?digits:"";
            cmd.Parameters.Add("@digitsLike",SqlDbType.NVarChar,110).Value="%"+digits+"%";
            cmd.Parameters.Add("@from",SqlDbType.Date).Value=(object?)fromDay??DBNull.Value;
            cmd.Parameters.Add("@to",SqlDbType.Date).Value=(object?)toDay??DBNull.Value;
            var list=new List<(string Key,string Type,string SupplierId,string Supplier,DateTimeOffset Date,string Currency,decimal Total,string Status,string ReceiverId,string ReceiverName,string? Hacienda,string? Detail,InboxAmounts? Amounts,string Source,string Purchase,bool Active)>();
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))
                    list.Add((rd.GetString(0),rd.GetString(1),rd.GetString(2),rd.GetString(3),rd.GetDateTimeOffset(4),rd.GetString(5),rd.GetDecimal(6),rd.GetString(7),rd.GetString(8),rd.GetString(9),
                        rd.IsDBNull(10)?null:rd.GetString(10),rd.IsDBNull(11)?null:rd.GetString(11),Amounts(rd.GetString(12),rd.GetDecimal(6)),rd.GetString(13),rd.GetString(14),rd.GetBoolean(15)));
            var kinds=await SupplierKinds(db,list.Select(x=>x.SupplierId),ct);
            return Results.Ok(list.Select(x=>new {key=x.Key,type=x.Type,supplierId=x.SupplierId,supplier=x.Supplier,date=x.Date,currency=x.Currency,total=x.Total,status=x.Status,
                receiverId=x.ReceiverId,receiverName=x.ReceiverName,hacienda=x.Hacienda??"Pendiente",haciendaDetail=x.Detail??"",
                supplierKind=kinds.TryGetValue(Digits(x.SupplierId),out var kind)?kind:"No asignado",
                gross=x.Amounts?.Gross,discount=x.Amounts?.Discount,net=x.Amounts?.Net,vat=x.Amounts?.Vat,other=x.Amounts?.Other,sourceEmail=x.Source,purchaseStatus=x.Purchase,active=x.Active}).ToArray());
        });
        group.MapGet("/{key}/xml",async(string key,CancellationToken ct)=>{
            if(!Regex.IsMatch(key,@"^[0-9]{50}$"))return Results.BadRequest(new{error="Clave invalida."});
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=new SqlCommand("SELECT XmlContent FROM dbo.POS365_PurchaseInbox WHERE DocumentKey=@key AND DocumentType=N'FacturaElectronica' AND Status=N'Pending' AND IsActive=1",db);
            cmd.Parameters.Add("@key",SqlDbType.Char,50).Value=key;
            if(await cmd.ExecuteScalarAsync(ct) is not string xml)return Results.NotFound(new{error="Factura pendiente no encontrada."});
            return Results.Ok(new{xml});
        });
        group.MapGet("/{key}/lines",async(string key,CancellationToken ct)=>{
            if(!Regex.IsMatch(key,@"^[0-9]{50}$"))return Results.BadRequest(new{error="Clave invalida."});
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=new SqlCommand("SELECT XmlContent FROM dbo.POS365_PurchaseInbox WHERE DocumentKey=@key",db);
            cmd.Parameters.Add("@key",SqlDbType.Char,50).Value=key;
            if(await cmd.ExecuteScalarAsync(ct) is not string xml)return Results.NotFound();
            using var sr=new StringReader(xml);
            using var reader=XmlReader.Create(sr,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5_000_000});
            var root=XDocument.Load(reader).Root;
            var lines=Child(root,"DetalleServicio")?.Elements().Where(e=>e.Name.LocalName=="LineaDetalle") ?? Enumerable.Empty<XElement>();
            return Results.Ok(lines.Select(l=>new {
                number=Value(l,"NumeroLinea"),name=Value(l,"Detalle"),quantity=Value(l,"Cantidad"),
                unit=Value(l,"UnidadMedida"),cost=Value(l,"PrecioUnitario"),cabys=Value(l,"CodigoCABYS"),
                codes=l.Elements().Where(e=>e.Name.LocalName=="CodigoComercial").Select(e=>new{type=Value(e,"Tipo"),code=Value(e,"Codigo")}).ToArray(),
                taxes=l.Elements().Where(e=>e.Name.LocalName=="Impuesto").Select(e=>new{code=Value(e,"Codigo"),rate=Value(e,"Tarifa"),amount=Value(e,"Monto"),exoneration=Value(Child(e,"Exoneracion"),"TarifaExonerada")}).ToArray(),
                gross=Value(l,"MontoTotal"),discount=l.Elements().Where(e=>e.Name.LocalName=="Descuento").Select(e=>Value(e,"MontoDescuento")).ToArray(),
                net=Value(l,"SubTotal"),netTax=Value(l,"ImpuestoNeto"),total=Value(l,"MontoTotalLinea")
            }).ToArray());
        });
        // Artículos del XML · PDF: the issuer, receiver, sale terms and totals exactly as the XML states them.
        group.MapGet("/{key}/header",async(string key,CancellationToken ct)=>{
            if(!Regex.IsMatch(key,@"^[0-9]{50}$"))return Results.BadRequest(new{error="Clave invalida."});
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=new SqlCommand("""
                SELECT i.XmlContent,i.Status,ISNULL(r.Status,N'Pendiente'),ISNULL(p.Status,''),i.DocumentType,i.IsActive
                FROM dbo.POS365_PurchaseInbox i LEFT JOIN dbo.POS365_PurchaseInboxResponse r ON r.DocumentKey=i.DocumentKey
                LEFT JOIN dbo.POS365_Purchase p ON p.DocumentKey=i.DocumentKey WHERE i.DocumentKey=@key
                """,db);
            cmd.Parameters.Add("@key",SqlDbType.Char,50).Value=key;
            string xml,status,hacienda,purchase,type;bool active;
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
            {
                if(!await rd.ReadAsync(ct))return Results.NotFound(new{error="Ese XML ya no está en Cargas XML."});
                xml=rd.GetString(0);status=rd.GetString(1);hacienda=rd.GetString(2);purchase=rd.GetString(3);type=rd.GetString(4);active=rd.GetBoolean(5);
            }
            using var sr=new StringReader(xml);
            using var reader=XmlReader.Create(sr,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5_000_000});
            var root=XDocument.Load(reader).Root;
            object Party(XElement? p){
                var place=Child(p,"Ubicacion");var phone=Child(p,"Telefono");
                return new{name=Value(p,"Nombre"),commercialName=Value(p,"NombreComercial"),id=Value(Child(p,"Identificacion"),"Numero"),
                    phone=string.Join(" ",new[]{Value(phone,"CodigoPais"),Value(phone,"NumTelefono")}.Where(v=>v!="")),
                    email=string.Join(", ",p?.Elements().Where(e=>e.Name.LocalName=="CorreoElectronico").Select(e=>e.Value.Trim()).Where(v=>v!="")??Enumerable.Empty<string>()),
                    address=Value(place,"OtrasSenas")};
            }
            var summary=Child(root,"ResumenFactura");var money=Child(summary,"CodigoTipoMoneda");
            var payments=root?.Elements().Where(e=>e.Name.LocalName=="MedioPago").Select(e=>e.HasElements?Value(e,"TipoMedioPago"):e.Value.Trim())
                .Concat(summary?.Elements().Where(e=>e.Name.LocalName=="MedioPago").Select(e=>Value(e,"TipoMedioPago"))??Enumerable.Empty<string>())
                .Where(v=>v!="").Distinct().ToArray()??Array.Empty<string>();
            return Results.Ok(new{
                key,type,consecutive=Value(root,"NumeroConsecutivo"),date=Value(root,"FechaEmision"),activity=Value(root,"CodigoActividad") is var a&&a!=""?a:Value(root,"CodigoActividadEmisor"),
                condition=Value(root,"CondicionVenta"),term=Value(root,"PlazoCredito"),payments,
                currency=money is null?"CRC":Value(money,"CodigoMoneda"),exchangeRate=Value(money,"TipoCambio"),
                issuer=Party(Child(root,"Emisor")),receiver=Party(Child(root,"Receptor")),
                totals=new{gross=Value(summary,"TotalVenta"),discount=Value(summary,"TotalDescuentos"),net=Value(summary,"TotalVentaNeta"),
                    tax=Value(summary,"TotalImpuesto"),other=Value(summary,"TotalOtrosCargos"),total=Value(summary,"TotalComprobante")},
                status=!active?"Inactivo":purchase=="annulled"?"Anulado":status=="Registered"?"Ingresado":"Pendiente",hacienda});
        });
        // Desactivar / Activar (schema 51): an inactive XML stays in Cargas XML but is left out of Productos de los XML and
        // cannot be entered as a purchase. One whose purchase is active (not annulled) cannot be deactivated.
        group.MapPost("/{key}/active",async(HttpContext ctx,string key,ActiveInput input,CancellationToken ct)=>{
            if(!Regex.IsMatch(key,@"^[0-9]{50}$"))return Results.BadRequest(new{error="Clave invalida."});
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            if(!input.Active)
            {
                await using var used=new SqlCommand("SELECT TOP(1) Reference FROM dbo.POS365_Purchase WITH(UPDLOCK,HOLDLOCK) WHERE DocumentKey=@key AND Status<>'annulled'",db,tx);
                used.Parameters.Add("@key",SqlDbType.Char,50).Value=key;
                if(await used.ExecuteScalarAsync(ct) is string reference)
                    return Results.Conflict(new{error="Este XML ya se ingresó como compra (factura "+reference.Trim()+"). Para desactivarlo, primero anule esa compra en Compras."});
            }
            await using var cmd=new SqlCommand("UPDATE dbo.POS365_PurchaseInbox SET IsActive=@active,ActiveChangedAt=SYSUTCDATETIME(),ActiveChangedBy=@user WHERE DocumentKey=@key",db,tx);
            cmd.Parameters.Add("@key",SqlDbType.Char,50).Value=key;
            cmd.Parameters.Add("@active",SqlDbType.Bit).Value=input.Active;
            cmd.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=ctx.User.Identity?.Name??"";
            if(await cmd.ExecuteNonQueryAsync(ct)!=1)return Results.NotFound(new{error="Ese XML ya no está en Cargas XML."});
            await tx.CommitAsync(ct);
            return Results.Ok(new{ok=true,active=input.Active});
        });
        // Productos de los XML · Reporte por línea (as in 1.97): the documents issued in the range (Costa Rica date of
        // FechaEmision) with every line and the header the Excel and PDF print. Supplier name (accents ignored) and
        // cédula are filtered here; the product code and name are filtered on the page.
        group.MapGet("/products",async(DateOnly? from,DateOnly? to,string? provider,string? id,CancellationToken ct)=>{
            if(from>to)return Results.BadRequest(new{error="La fecha inicial no puede ser posterior a la final."});
            static string Like(string? s)=>"%"+(s??"").Trim().Replace("[","[[]").Replace("%","[%]").Replace("_","[_]")+"%";
            var cr=TimeSpan.FromHours(-6);
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=new SqlCommand("""
                SELECT TOP(2001) i.DocumentKey,i.DocumentType,i.SupplierId,i.SupplierName,i.ReceiverId,ISNULL(i.ReceiverName,N''),i.Currency,i.Total,i.XmlContent,r.Status,r.Detail
                FROM dbo.POS365_PurchaseInbox i LEFT JOIN dbo.POS365_PurchaseInboxResponse r ON r.DocumentKey=i.DocumentKey
                WHERE (@from IS NULL OR i.IssuedAt>=@from) AND (@to IS NULL OR i.IssuedAt<@to)
                  AND i.SupplierName COLLATE Latin1_General_CI_AI LIKE @provider COLLATE Latin1_General_CI_AI AND i.SupplierId LIKE @id
                  -- An inactive XML, or one whose purchase was annulled in Compras, does not belong in this report.
                  AND i.IsActive=1
                  AND NOT EXISTS(SELECT 1 FROM dbo.POS365_Purchase p WHERE p.DocumentKey=i.DocumentKey AND p.Status='annulled')
                ORDER BY i.IssuedAt DESC,i.DocumentKey DESC
                """,db);
            cmd.Parameters.Add("@from",SqlDbType.DateTimeOffset).Value=from is {} f?new DateTimeOffset(f.ToDateTime(TimeOnly.MinValue),cr):DBNull.Value;
            cmd.Parameters.Add("@to",SqlDbType.DateTimeOffset).Value=to is {} t?new DateTimeOffset(t.AddDays(1).ToDateTime(TimeOnly.MinValue),cr):DBNull.Value;
            cmd.Parameters.Add("@provider",SqlDbType.NVarChar,260).Value=Like(provider);
            cmd.Parameters.Add("@id",SqlDbType.NVarChar,60).Value=Like(id);
            var docs=new List<object>();
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
            {
                if(docs.Count==2000)return Results.BadRequest(new{error="Hay más de 2000 comprobantes en la consulta. Reduzca el rango de fechas o filtre por proveedor."});
                XElement? root;
                try
                {
                    using var sr=new StringReader(rd.GetString(8));
                    using var reader=XmlReader.Create(sr,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5_000_000});
                    root=XDocument.Load(reader).Root;
                }
                catch(XmlException){continue;}
                static decimal Dec(string s)=>decimal.TryParse(s,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var v)?v:0;
                var rows=(Child(root,"DetalleServicio")?.Elements().Where(e=>e.Name.LocalName=="LineaDetalle")??[]).Select(l=>{
                    var discounts=l.Elements().Where(e=>e.Name.LocalName=="Descuento").Select(e=>new{code=Value(e,"CodigoDescuento"),detail=Value(e,"NaturalezaDescuento"),amount=Value(e,"MontoDescuento")}).ToArray();
                    var taxes=l.Elements().Where(e=>e.Name.LocalName=="Impuesto").ToArray();
                    var gross=Dec(Value(l,"MontoTotal"));var discount=discounts.Sum(x=>Dec(x.amount));
                    var netTax=Value(l,"ImpuestoNeto");
                    return new{
                        number=Value(l,"NumeroLinea"),name=Value(l,"Detalle"),
                        codes=l.Elements().Where(e=>e.Name.LocalName=="CodigoComercial").Select(e=>new{type=Value(e,"Tipo"),code=Value(e,"Codigo")}).ToArray(),
                        cabys=Value(l,"CodigoCABYS") is {Length:>0} cabys?cabys:Value(l,"Codigo"),
                        quantity=Value(l,"Cantidad"),unit=Value(l,"UnidadMedida"),cost=Value(l,"PrecioUnitario"),
                        taxes=taxes.Select(e=>{var exo=Child(e,"Exoneracion");var rate=Value(exo,"TarifaExonerada") is {Length:>0} r?r:Value(exo,"PorcentajeExoneracion");
                            return new{code=Value(e,"Codigo"),rate=Value(e,"Tarifa"),exoneration=exo is null?null:new{rate}};}).ToArray(),
                        gross,discount,discountRate=gross>0?Math.Round(discount/gross*100,2):0,net=Value(l,"SubTotal"),
                        netTax=netTax.Length>0?Dec(netTax):taxes.Sum(e=>Dec(Value(e,"Monto"))),total=Value(l,"MontoTotalLinea"),discounts};
                }).ToArray();
                var total=rd.GetDecimal(7);var a=Amounts(rd.GetString(8),total);
                var hacienda=rd.IsDBNull(9)?null:new{message=rd.GetString(9) switch{"ACEPTADA"=>"1","ACEPTADA PARCIALMENTE"=>"2","RECHAZADA"=>"3",_=>""},description=rd.IsDBNull(10)?"":rd.GetString(10)};
                docs.Add(new{key=rd.GetString(0),type=rd.GetString(1),invoice=Value(root,"NumeroConsecutivo"),date=Value(root,"FechaEmision"),filename=rd.GetString(0)+".xml",currency=rd.GetString(6),
                    issuer=new{identification=rd.GetString(2),name=rd.GetString(3)},receiver=new{identification=rd.GetString(4),name=rd.GetString(5)},haciendaResponse=hacienda,
                    totals=new{gross=a?.Gross??0,discount=a?.Discount??0,net=a?.Net??total,tax=a?.Vat??0,other=a?.Other??0,total},rows});
            }
            return Results.Ok(docs);
        });
        group.MapPost("/search",async(SearchInput input,CancellationToken ct)=>{
            if(input.From>input.To || input.To.DayNumber-input.From.DayNumber>31 || input.Offset<0 || input.To==DateOnly.MaxValue)
                return Results.BadRequest(new {error="Rango maximo de 32 dias y offset no negativo."});
            var cfg=app.Configuration.GetSection("PurchaseMail");
            var host=cfg["Host"];var user=cfg["Username"];var secret=cfg["Password"];var receiver=cfg["ReceiverId"];
            MailLogin.MailBox? box=null;
            await using var accountDb=new SqlConnection(cs);
            if(input.AccountId is Guid accountId)
            {
                await accountDb.OpenAsync(ct);
                try{box=await MailLogin.Read(accountDb,app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("POS365.PurchaseMail.v1"),accountId,ct);}
                catch(CryptographicException){return Results.Problem("No se pudo descifrar la cuenta. Revise las claves de protección del servidor.",statusCode:503);}
                if(box is null)return Results.NotFound(new{error="Cuenta no encontrada."});
                await using var rcmd=new SqlCommand("SELECT ReceiverId FROM dbo.POS365_MailAccount WHERE AccountId=@id",accountDb);
                rcmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=accountId;
                // A saved account may have no receiver ID: that means "bring every XML", as the account form says.
                host="account";user=box.Email;secret="account";receiver=(string?)await rcmd.ExecuteScalarAsync(ct)??"";
            }
            if(new[]{host,user,secret}.Any(string.IsNullOrWhiteSpace)||(box is null&&string.IsNullOrWhiteSpace(receiver)))
                return Results.BadRequest(new {error="Configure PurchaseMail en el archivo privado del servidor."});
            if(!await Gate.WaitAsync(0,ct)) return Results.Conflict(new {error="Ya hay una consulta en proceso."});
            try
            {
                using var client=new ImapClient();client.Timeout=30000;
                if(box is not null)await MailLogin.Imap(client,accountDb,app.Services.GetRequiredService<IDataProtectionProvider>().CreateProtector("POS365.PurchaseMail.v1"),box,ct);
                else
                {
                    await client.ConnectAsync(host!,993,SecureSocketOptions.SslOnConnect,ct);
                    await client.AuthenticateAsync(user!,secret!,ct);
                }
                // Every folder with received mail (MailLogin.Folders), as one list: the offset goes through all of them.
                var dates=SearchQuery.DeliveredAfter(input.From.ToDateTime(TimeOnly.MinValue)).And(SearchQuery.DeliveredBefore(input.To.AddDays(1).ToDateTime(TimeOnly.MinValue)));
                var ids=new List<(IMailFolder Folder,MailKit.UniqueId Uid)>();
                foreach(var f in await MailLogin.Folders(client,ct))
                {
                    try{await f.OpenAsync(FolderAccess.ReadOnly,ct);}
                    catch(Exception ex) when(ex is ImapCommandException or FolderNotFoundException){continue;}
                    foreach(var u in await f.SearchAsync(dates,ct))ids.Add((f,u));
                }
                int inserted=0,duplicate=0,ignored=0,errors=0,processed=0,responses=0;
                foreach(var (folder,uid) in ids.Skip(input.Offset).Take(20))
                {
                    try
                    {
                        if(!folder.IsOpen)await folder.OpenAsync(FolderAccess.ReadOnly,ct);
                        var summaries=await folder.FetchAsync(new[]{uid},MessageSummaryItems.Size,ct);
                        if(summaries.Count==0 || summaries[0].Size>15_000_000){errors++;processed++;continue;}
                        var message=await folder.GetMessageAsync(uid,ct);
                        foreach(var bytes in XmlParts(message))
                        {
                            try{switch(await Store(cs,bytes,receiver!,box?.Email??user??"",ct)){case "inserted":inserted++;break;case "duplicate":duplicate++;break;case "response":responses++;break;default:ignored++;break;}}
                            catch(Exception ex) when(ex is FormatException or XmlException or InvalidDataException or OverflowException){errors++;}
                        }
                    }
                    catch(InvalidDataException){errors++;}
                    processed++;
                }
                await client.DisconnectAsync(true,ct);
                return Results.Ok(new {inserted,duplicate,ignored,errors,processed,responses,nextOffset=input.Offset+processed,remaining=Math.Max(0,ids.Count-input.Offset-processed)});
            }
            catch(MailLogin.LoginRejected ex){return Results.BadRequest(new{error=(box is null?"":box.Email+": ")+ex.Message});}
            catch(Exception ex) when(ex is not OperationCanceledException)
            {
                app.Logger.LogWarning("Recepcion IMAP/SQL fallo: {Type}",ex.GetType().Name);
                return Results.Problem("No se completo la consulta. Revise IMAP, credenciales y migracion SQL 007. Los XML ya guardados no se duplican.",statusCode:502);
            }
            finally{Gate.Release();}
        });
    }
}
