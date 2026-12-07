using System.Data;
using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using static CxcApi;

// Envio por WhatsApp in SQL Server (schema 31), a port of the original whatsapp server code.
// When a document is confirmed (Compras, Control de salidas, CXP, CXC, notas comerciales) and its type is turned
// on, Enqueue keeps a copy of it as an event, inside the same transaction. Events become one job per mobile of
// the contact (Contactos → Celular). The sender program on this PC (servicio-whatsapp) uses its own key on
// /api/whatsapp-device to claim jobs and report what WhatsApp confirmed; it can't change any business document.
// /api/whatsapp is the Administración → Envío por WhatsApp screen: settings, queue, test, QR and PDF copies.
internal static partial class WhatsappApi
{
    internal static readonly Dictionary<string,string> Kinds=new(){
        ["internal-invoice"]="Facturas internas",["internal-return"]="Devoluciones internas",
        ["cxc-receipt"]="Recibos CXC",["cxp-payment"]="Pagos CXP",["cash-out"]="Control de salidas",
        ["purchase"]="Compras",["purchase-return"]="Devoluciones de compras",
        ["note-client-credit"]="Notas de crédito · Clientes",["note-client-debit"]="Notas de débito · Clientes",
        ["note-supplier-credit"]="Notas de crédito · Proveedores",["note-supplier-debit"]="Notas de débito · Proveedores"};
    static readonly string[] Waiting=["pending","paused","failed","blocked","leased"];
    const string WaitingSql="('pending','paused','failed','blocked','leased')";
    [GeneratedRegex(@"^[a-f0-9-]{36}$",RegexOptions.IgnoreCase)] private static partial Regex Uuid();
    [GeneratedRegex(@"^[a-f0-9]{64}$")] private static partial Regex TokenPattern();

    static string Hash(string text)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    static long Ms(DateTime utc)=>new DateTimeOffset(DateTime.SpecifyKind(utc,DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    static long? Ms(SqlDataReader r,int i)=>r.IsDBNull(i)?null:Ms(r.GetDateTime(i));
    static SqlCommand Cmd(SqlConnection db,SqlTransaction? tx,string sql,params (string Name,object? Value)[] args)
    {
        var c=new SqlCommand(sql,db,tx);
        foreach(var (name,value) in args)c.Parameters.AddWithValue(name,value??DBNull.Value);
        return c;
    }

    // whatsappMobiles: Celular may hold up to ten numbers; eight digits get +506.
    internal static (List<string> Phones,string Display,List<string> Invalid) Mobiles(string? value)
    {
        var parts=Regex.Split(value??"",@"[;,.\r\n]+").Select(v=>v.Trim()).Where(v=>v.Length>0).ToList();
        var phones=new List<string>();var display=new List<string>();var invalid=new List<string>();
        foreach(var part in parts)
        {
            var compact=Regex.Replace(part,@"[\s()-]","");var phone="";
            if(Regex.IsMatch(compact,@"^\d{8}$"))phone="+506"+compact;
            else if(Regex.IsMatch(compact,@"^\+506\d{8}$")||Regex.IsMatch(compact,@"^506\d{8}$"))phone="+"+compact.TrimStart('+');
            else if(Regex.IsMatch(compact,@"^\+[1-9]\d{8,14}$")&&!compact.StartsWith("+506",StringComparison.Ordinal))phone=compact;
            if(phone.Length==0){invalid.Add(part);display.Add(part);continue;}
            if(!phones.Contains(phone)){phones.Add(phone);display.Add(phone.StartsWith("+506",StringComparison.Ordinal)?phone[4..]:phone);}
        }
        if(parts.Count>10)invalid.Add("Máximo diez celulares");
        return (phones,string.Join("; ",display),invalid);
    }
    static object MobilesJson(string? value){var m=Mobiles(value);return new {phones=m.Phones,display=m.Display,invalid=m.Invalid};}

    internal sealed record Setting(bool Enabled,bool Paused,JsonObject Types,int Version,JsonObject Recipients);
    static async Task<Setting?> ReadSetting(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        await using var cmd=Cmd(db,tx,"SELECT Enabled,Paused,Types,Version,Recipients FROM dbo.POS365_WhatsappSetting WHERE Id=1");
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(!await rd.ReadAsync(ct))return null;
        JsonObject recipients=new();
        if(!rd.IsDBNull(4))try{recipients=JsonNode.Parse(rd.GetString(4)) as JsonObject??new JsonObject();}catch(JsonException){}
        return new(rd.GetBoolean(0),rd.GetBoolean(1),JsonNode.Parse(rd.GetString(2)) as JsonObject??new JsonObject(),rd.GetInt32(3),recipients);
    }
    // Who receives each type (schema 52). Recipients JSON: {"groups":{"purchases":"…","cash-out":"…"},"kinds":{kind:to}}.
    // to = "contact" (Celular of the client in Contactos) or a group of administración mobiles: "purchases" (Compras y
    // proveedores) or "cash-out" (Control de salidas). Client documents go to the contact; the others to their group.
    internal static readonly Dictionary<string,string> Groups=new(){["purchases"]="Grupo Compras y proveedores",["cash-out"]="Grupo Control de salidas"};
    static readonly HashSet<string> ClientKinds=["internal-invoice","internal-return","cxc-receipt","note-client-credit","note-client-debit"];
    static string DefaultTo(string kind)=>ClientKinds.Contains(kind)?"contact":kind=="cash-out"?"cash-out":"purchases";
    static string GroupPhones(Setting s,string group)=>Str((s.Recipients["groups"] as JsonObject)?[group]);
    static string KindTo(Setting s,string kind){var to=Str((s.Recipients["kinds"] as JsonObject)?[kind]);return to=="contact"||Groups.ContainsKey(to)?to:DefaultTo(kind);}
    // The snapshot kept with each copy: the contact, or the group with its mobiles as they were when it was queued.
    static JsonObject RecipientFor(Setting s,string kind)
    {
        var to=KindTo(s,kind);
        return to=="contact"?new JsonObject{["to"]="contact",["phones"]=""}:new JsonObject{["to"]="admin",["group"]=to,["phones"]=GroupPhones(s,to)};
    }
    static JsonObject RecipientsJson(Setting s)
    {
        var groups=new JsonObject();foreach(var g in Groups.Keys)groups[g]=GroupPhones(s,g);
        var kinds=new JsonObject();foreach(var k in Kinds.Keys)kinds[k]=KindTo(s,k);
        return new JsonObject{["groups"]=groups,["kinds"]=kinds};
    }
    // The mobiles a copy goes to, from its payload. Copies queued before schema 52 have no recipients: the contact.
    static (List<string> Phones,string Error) Targets(JsonObject p)
    {
        var r=p["recipients"] as JsonObject;var to=r is null?"contact":Str(r["to"]);
        var phones=new List<string>();var errors=new List<string>();
        if(to is "contact" or "both")
        {
            var contact=p["contact"] as JsonObject??new JsonObject();var list=Mobiles(Str(contact["mobile"]));
            var error=!Truthy(contact["active"])?"El contacto no existe o está inactivo.":list.Phones.Count==0?"El contacto no tiene Celular.":list.Invalid.Count>0?"Revise los celulares de Contactos. Hay un número incompleto o inválido.":"";
            if(error.Length>0)errors.Add(error);else phones.AddRange(list.Phones);
        }
        if(to is "admin" or "both")
        {
            var list=Mobiles(Str(r?["phones"]));
            var group=Groups.GetValueOrDefault(Str(r?["group"]),"grupo de administración");
            var error=list.Invalid.Count>0?"Revise los celulares del "+group+" en Envío por WhatsApp.":list.Phones.Count==0?"Faltan los celulares del "+group+" en Envío por WhatsApp.":"";
            if(error.Length>0)errors.Add(error);else phones.AddRange(list.Phones.Where(x=>!phones.Contains(x)));
        }
        return (phones,phones.Count>0?"":string.Join(" ",errors));
    }
    static bool TypeEnabled(Setting? s,string kind)=>s is {Enabled:true}&&s.Types[kind] is JsonValue v&&v.GetValueKind()==JsonValueKind.True;

    // Contact fields of the original record: Celular is the field "telefono".
    static string Field(JsonObject c,string name)
    {
        if(c["fields"] is JsonArray fields)
            foreach(var f in fields)if(f is JsonArray row&&row.Count>1&&Str(row[0])==name)return Str(row[1]);
        return "";
    }
    static bool ContactActive(JsonObject c)=>!(c["active"] is JsonValue a&&a.GetValueKind()==JsonValueKind.False)&&!Truthy(c["deleted"])&&Str(c["status"])!="annulled";
    // commercialNoteContact(c,'cliente') of the original.
    static bool IsClient(JsonObject c)
    {
        if(!ContactActive(c))return false;
        if(Truthy(c["customer"])||Truthy(c["client"]))return true;
        if(c["fields"] is JsonArray fields)
            foreach(var f in fields)
                if(f is JsonArray row&&row.Count>1&&Str(row[0]) is "esCliente" or "esClienteInterno"&&Truthy(row.Count>2&&row[2] is not null?row[2]:row[1]))return true;
        return false;
    }
    static JsonObject ContactJson(JsonObject c)=>new(){["id"]=Str(c["id"]),["name"]=Str(c["name"]),["mobile"]=Field(c,"telefono"),["active"]=ContactActive(c)};
    static async Task<List<JsonObject>> Contacts(SqlConnection db,SqlTransaction? tx,string? id,CancellationToken ct)
    {
        var list=new List<JsonObject>();
        await using var cmd=Cmd(db,tx,id is null?"SELECT RecordJson FROM dbo.POS365_Contact ORDER BY Code":"SELECT RecordJson FROM dbo.POS365_Contact WHERE ContactId=@id",("@id",id));
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        while(await rd.ReadAsync(ct))if(JsonNode.Parse(rd.GetString(0)) is JsonObject o)list.Add(o);
        return list;
    }
    // whatsappContact: by id; the suppliers of Compras, CXP and Control de salidas are known by their cédula,
    // so a single contact with that cédula is used too.
    static async Task<JsonObject> ResolveContact(SqlConnection db,SqlTransaction? tx,string id,string identification,string fallbackName,CancellationToken ct)
    {
        if(id.Length>0&&(await Contacts(db,tx,id,ct)).FirstOrDefault() is JsonObject byId)return ContactJson(byId);
        static string Clean(string v)=>Regex.Replace(v,@"[\s-]","");
        foreach(var cedula in new[]{identification,id}.Select(Clean).Where(v=>v.Length>0).Distinct())
        {
            var matches=new List<JsonObject>();
            await using(var cmd=Cmd(db,tx,"SELECT RecordJson FROM dbo.POS365_Contact WHERE REPLACE(REPLACE(Cedula,N' ',N''),N'-',N'')=@cedula",("@cedula",cedula)))
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))if(JsonNode.Parse(rd.GetString(0)) is JsonObject o)matches.Add(o);
            if(matches.Count==1)return ContactJson(matches[0]);
        }
        return new JsonObject{["id"]=id,["name"]=fallbackName,["mobile"]="",["active"]=false};
    }
    // Only the company fields the copy shows (the header also holds the logo).
    internal static async Task<JsonObject> CompanyHeader(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var header=new JsonObject();
        await using var cmd=Cmd(db,tx,"SELECT Json FROM dbo.POS365_AppState WHERE StateKey='companyHeader'");
        if(await cmd.ExecuteScalarAsync(ct) is string json)
            try{if(JsonNode.Parse(json) is JsonObject h)foreach(var k in new[]{"tradeName","legalName","legalId","address","phone","email"})if(h[k] is JsonValue v)header[k]=v.DeepClone();}catch(JsonException){}
        return header;
    }

    // Called by each document save, inside its transaction, after the document is written. A changed or annulled
    // document cancels the copies of its older versions that were not handed to WhatsApp yet.
    internal static async Task Enqueue(SqlConnection db,SqlTransaction tx,string kind,string documentId,string? version,JsonObject document,string contactId,string identification,string contactName,string author,CancellationToken ct)
    {
        var setting=await ReadSetting(db,tx,ct);if(setting is null)return;
        version??=Hash(document.ToJsonString())[..16];
        var now=DateTime.UtcNow;
        await using(var cancel=Cmd(db,tx,$"""
            UPDATE dbo.POS365_WhatsappJob SET State='cancelled',Error=N'Documento modificado o anulado antes del envío.',UpdatedAt=@now
            WHERE State IN {WaitingSql} AND EventId IN (SELECT EventId FROM dbo.POS365_WhatsappEvent WHERE Kind=@kind AND Document=@doc AND DocVersion<>@version);
            UPDATE dbo.POS365_WhatsappEvent SET State='cancelled' WHERE Kind=@kind AND Document=@doc AND DocVersion<>@version AND State='ready';
            """,("@now",now),("@kind",kind),("@doc",documentId),("@version",version)))
            await cancel.ExecuteNonQueryAsync(ct);
        var annulled=Str(document["state"])=="Anulado"||Str(document["status"])=="annulled";
        if(annulled||!TypeEnabled(setting,kind))return;
        var payload=new JsonObject{["document"]=document.DeepClone(),["contact"]=await ResolveContact(db,tx,contactId,identification,contactName,ct),["companyHeader"]=await CompanyHeader(db,tx,ct),["recipients"]=RecipientFor(setting,kind)};
        var eventId=kind+":"+documentId+":"+version;
        await using var insert=Cmd(db,tx,"""
            IF NOT EXISTS(SELECT 1 FROM dbo.POS365_WhatsappEvent WHERE Kind=@kind AND Document=@doc AND DocVersion=@version)
             INSERT dbo.POS365_WhatsappEvent(EventId,Kind,Document,DocVersion,Payload,State,Author,CreatedAt) VALUES(@id,@kind,@doc,@version,@payload,'ready',@author,@now)
            """,("@id",eventId),("@kind",kind),("@doc",documentId),("@version",version),("@payload",payload.ToJsonString()),("@author",author.Length>0?author:"Documento confirmado"),("@now",now));
        await insert.ExecuteNonQueryAsync(ct);
    }
    // A save must not fail because of WhatsApp: problems are logged and the document is kept.
    internal static async Task TryEnqueue(ILogger logger,SqlConnection db,SqlTransaction tx,string kind,string documentId,string? version,JsonObject document,string contactId,string identification,string contactName,string author,CancellationToken ct)
    {
        await using(var save=Cmd(db,tx,"SAVE TRANSACTION WhatsappEnqueue"))await save.ExecuteNonQueryAsync(ct);
        try{await Enqueue(db,tx,kind,documentId,version,document,contactId,identification,contactName,author,ct);}
        catch(Exception ex) when (ex is SqlException or JsonException or InvalidOperationException)
        {
            logger.LogWarning(ex,"WhatsApp copy of {Kind} {Id} not queued",kind,documentId);
            await using var back=Cmd(db,tx,"ROLLBACK TRANSACTION WhatsappEnqueue");await back.ExecuteNonQueryAsync(ct);
        }
        // Administración → Envío por correo gets its copy at the same point (schema 42), with its own switches.
        await MailDispatchApi.TryEnqueue(logger,db,tx,kind,documentId,version,document,contactName,author,ct);
    }

    // Document copies of the SQL records, with the field names the original presentation reads.
    internal static JsonObject CashOutDocument(CashOutApi.Entry e,string cxpPaymentId="")=>new(){
        ["id"]=e.Id.ToString(),["sequence"]=e.Sequence,["date"]=e.PaymentDate,["systemDate"]=e.SystemDate,["status"]=e.Status,
        ["contactName"]=e.ContactName,["identification"]=e.Identification,["reference"]=e.Reference,["rubro"]=e.Rubro,["exitType"]=e.ExitType,
        ["comment"]=e.Comment,["amountCents"]=e.AmountCents,["cxpPaymentId"]=cxpPaymentId,["user"]=e.UpdatedBy,
        ["updatedAt"]=e.UpdatedAt.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture)};
    // The salida as its copy (WhatsApp, Envío por correo and Reenviar al correo of Consultar).
    internal static async Task<(CashOutApi.Entry Entry,JsonObject Document)?> CashOutCopy(SqlConnection db,SqlTransaction? tx,Guid id,CancellationToken ct)
    {
        CashOutApi.Entry? e=null;string payment="";
        await using(var read=Cmd(db,tx,"SELECT "+CashOutApi.Columns+" FROM dbo.POS365_CashOut WHERE Id=@id",("@id",id)))
        await using(var rd=await read.ExecuteReaderAsync(ct))if(await rd.ReadAsync(ct))e=CashOutApi.Read(rd);
        if(e is null)return null;
        await using(var linked=Cmd(db,tx,"SELECT PaymentId FROM dbo.POS365_CxpPayment WHERE CashOutId=@id",("@id",id)))
            if(await linked.ExecuteScalarAsync(ct) is string p)payment=p;
        return (e,CashOutDocument(e,payment));
    }
    internal static async Task EnqueueCashOut(ILogger logger,SqlConnection db,SqlTransaction tx,Guid id,CancellationToken ct)
    {
        if(await CashOutCopy(db,tx,id,ct) is not var (e,d))return;
        await TryEnqueue(logger,db,tx,"cash-out",e.Id.ToString(),null,d,"",e.Identification,e.ContactName,e.UpdatedBy,ct);
    }
    // The CXP payment as its copy, with the invoices it paid; Cash out is the linked Control de salidas entry.
    internal static async Task<(JsonObject Document,string Supplier,string Name,Guid CashOut)?> CxpCopy(SqlConnection db,SqlTransaction? tx,string id,CancellationToken ct)
    {
        JsonObject? d=null;Guid cashOut=Guid.Empty;string supplier="",name="";
        await using(var read=Cmd(db,tx,"SELECT p.SupplierId,p.SupplierName,p.Document,p.PaymentDate,p.Comment,p.CashCents,p.Status,p.CashOutId,p.UpdatedAt,p.UpdatedBy,c.[Sequence] FROM dbo.POS365_CxpPayment p LEFT JOIN dbo.POS365_CashOut c ON c.Id=p.CashOutId WHERE p.PaymentId=@id",("@id",id)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct))
            {
                supplier=rd.GetString(0);name=rd.GetString(1);cashOut=rd.GetGuid(7);
                d=new JsonObject{["id"]=id,["supplier"]=supplier,["supplierName"]=name,["document"]=rd.GetString(2),["date"]=CashOutApi.Day(rd.GetDateTime(3)),
                    ["comment"]=rd.GetString(4),["cash"]=rd.GetInt64(5)/100m,["status"]=rd.GetString(6),["sourceCashOutId"]=cashOut.ToString(),
                    ["updatedAt"]=DateTime.SpecifyKind(rd.GetDateTime(8),DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture),
                    ["user"]=rd.GetString(9),["cashOutNumber"]=rd.IsDBNull(10)?"":rd.GetString(10)};
            }
        if(d is null)return null;
        var references=new JsonArray();
        // Each invoice also takes its original amount (Cuentas por pagar) and the active payments made to it before this one,
        // so the voucher shows Monto original, Abonos anteriores, Este abono and Saldo.
        await using(var read=Cmd(db,tx,"""
            SELECT ISNULL(p.Reference,CONVERT(varchar(36),a.PurchaseId)),a.AmountCents,pp.OriginalAmount,
             (SELECT ISNULL(SUM(o.AmountCents),0) FROM dbo.POS365_CxpPaymentAllocation o JOIN dbo.POS365_CxpPayment op ON op.PaymentId=o.PaymentId
              WHERE o.PurchaseId=a.PurchaseId AND o.PaymentId<>a.PaymentId AND op.Status='active' AND (op.CreatedAt<me.CreatedAt OR op.CreatedAt=me.CreatedAt AND op.PaymentId<me.PaymentId))
            FROM dbo.POS365_CxpPaymentAllocation a JOIN dbo.POS365_CxpPayment me ON me.PaymentId=a.PaymentId
            LEFT JOIN dbo.POS365_Purchase p ON p.PurchaseId=a.PurchaseId LEFT JOIN dbo.POS365_PurchasePayable pp ON pp.PurchaseId=a.PurchaseId
            WHERE a.PaymentId=@id ORDER BY 1
            """,("@id",id)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
            {
                var line=new JsonObject{["number"]=rd.GetString(0),["amount"]=rd.GetInt64(1)/100m,["previous"]=rd.GetInt64(3)/100m};
                if(!rd.IsDBNull(2))line["original"]=decimal.Round(rd.GetDecimal(2),2);
                references.Add(line);
            }
        d["invoiceReferences"]=references;
        return (d,supplier,name,cashOut);
    }
    internal static async Task EnqueueCxpPayment(ILogger logger,SqlConnection db,SqlTransaction tx,string id,CancellationToken ct)
    {
        if(await CxpCopy(db,tx,id,ct) is not var (d,supplier,name,cashOut))return;
        await TryEnqueue(logger,db,tx,"cxp-payment",id,null,d,supplier,supplier,name,Str(d["user"]),ct);
        // The linked Control de salidas copy goes too when its own switch is on.
        await EnqueueCashOut(logger,db,tx,cashOut,ct);
    }
    // The purchase as the original Compras record, for the WhatsApp copy and for Envío por Gmail.
    internal static async Task<(JsonObject? Document,string Supplier,string Name,string Version)> PurchaseDocument(SqlConnection db,SqlTransaction? tx,Guid id,CancellationToken ct)
    {
        JsonObject? d=null;string supplier="",name="",currency="CRC",version="";
        await using(var read=Cmd(db,tx,"SELECT SupplierId,SupplierName,Reference,IssuedAt,Currency,PaymentType,Total,CreatedBy,Warehouse,OtherCharges,CreditDays,CreatedAt FROM dbo.POS365_Purchase WHERE PurchaseId=@id",("@id",id)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct))
            {
                supplier=rd.GetString(0);name=rd.GetString(1);currency=rd.GetString(4).Trim()=="USD"?"USD":"CRC";
                var created=DateTime.SpecifyKind(rd.GetDateTime(11),DateTimeKind.Utc);version=created.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
                d=new JsonObject{["id"]=id.ToString(),["number"]=rd.GetString(2),["supplier"]=new JsonObject{["id"]=supplier,["name"]=name,["cedula"]=supplier},
                    ["invoice"]=rd.GetString(2),["invoiceDate"]=rd.GetFieldValue<DateTimeOffset>(3).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                    ["systemDate"]=created.AddHours(-6).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),["warehouse"]=rd.GetString(8),["currency"]=currency,
                    ["credit"]=rd.GetString(5)=="Credit"?"Crédito "+rd.GetInt32(10)+" días":"Contado",["totalCents"]=(long)Math.Round(rd.GetDecimal(6)*100m,MidpointRounding.AwayFromZero),
                    ["otherChargesCents"]=(long)Math.Round(rd.GetDecimal(9)*100m,MidpointRounding.AwayFromZero),["user"]=rd.GetString(7),["state"]="Procesado"};
            }
        if(d is null)return (null,"","","");
        static long C(decimal v)=>(long)Math.Round(v*100m,MidpointRounding.AwayFromZero);
        var lines=new JsonArray();long subtotal=0,discount=0,vat=0;
        await using(var read=Cmd(db,tx,"SELECT ISNULL(p.Code,N''),ISNULL(p.Barcode,N''),ISNULL(p.Name,N''),l.Quantity,l.UnitCost,l.Discount,l.Tax,l.Total,l.NetAmount,l.GrossAmount,l.Lot,l.InvoiceQuantity,l.ConversionFactor FROM dbo.POS365_PurchaseLine l LEFT JOIN dbo.POS365_Product p ON p.ProductId=l.ProductId WHERE l.PurchaseId=@id ORDER BY l.LineNumber",("@id",id)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
            {
                var gross=rd.GetDecimal(9);var disc=rd.GetDecimal(5);var tax=rd.GetDecimal(6);
                subtotal+=C(gross);discount+=C(disc);vat+=C(tax);
                // Bonif.: the line's stock quantity includes free units beyond what the invoice charges (paid = invoice
                // quantity × factor); the copy shows the paid quantity, the Bonif. and the cost per paid unit.
                // An XML line in boxes keeps its invoice quantity rounded to 5 decimals, so a gap smaller than that rounding is not a Bonif.
                var stock=rd.GetDecimal(3);var factor=rd.IsDBNull(12)?1m:rd.GetDecimal(12);var paid=rd.IsDBNull(11)?stock:rd.GetDecimal(11)*factor;
                var bonus=paid>0&&stock-paid>Math.Max(0.0005m,factor*0.00001m)?Math.Round(stock-paid,3):0m;paid=stock-bonus;
                lines.Add(new JsonObject{["code"]=rd.GetString(0),["barcode"]=rd.GetString(1),["name"]=rd.GetString(2),["quantity"]=bonus>0?paid:stock,["cost"]=bonus>0?Math.Round(gross/paid,5):rd.GetDecimal(4),["bonus"]=bonus>0?bonus:null,
                    ["lot"]=rd.IsDBNull(10)?null:rd.GetString(10),["discountCents"]=C(disc),["netSubtotalCents"]=C(rd.GetDecimal(8)),["vatCents"]=C(tax),["totalCents"]=C(rd.GetDecimal(7))});
            }
        d["lines"]=lines;d["subtotalCents"]=subtotal;d["discountCents"]=discount;d["vatCents"]=vat;
        return (d,supplier,name,version);
    }
    internal static async Task EnqueuePurchase(ILogger logger,SqlConnection db,SqlTransaction tx,Guid id,CancellationToken ct)
    {
        var (d,supplier,name,_)=await PurchaseDocument(db,tx,id,ct);
        if(d is null)return;
        await TryEnqueue(logger,db,tx,"purchase",id.ToString(),null,d,supplier,supplier,name,Str(d["user"]),ct);
    }

    // ---- Presentation and PDF (documentMailPresentation, whatsappPresentation and documentMailPdf). ----
    static string JsText(JsonNode? n)
    {
        if(n is null)return "";
        if(n is JsonValue v)
        {
            switch(v.GetValueKind())
            {
                case JsonValueKind.String:return v.GetValue<string>();
                case JsonValueKind.True:return "true";
                case JsonValueKind.False:return "false";
                case JsonValueKind.Number:
                    var d=double.Parse(v.ToJsonString(),CultureInfo.InvariantCulture);
                    return d==Math.Floor(d)&&Math.Abs(d)<1e21?((decimal)d).ToString("0",CultureInfo.InvariantCulture):d.ToString("R",CultureInfo.InvariantCulture);
            }
        }
        return n.ToJsonString();
    }
    static double Num(JsonNode? n)=>n is JsonValue v&&v.GetValueKind()==JsonValueKind.Number?double.Parse(v.ToJsonString(),CultureInfo.InvariantCulture):n is JsonValue s&&s.GetValueKind()==JsonValueKind.String&&double.TryParse(s.GetValue<string>(),NumberStyles.Float,CultureInfo.InvariantCulture,out var x)?x:0;
    // a||b||... of JavaScript.
    static JsonNode? First(params JsonNode?[] nodes){foreach(var n in nodes)if(Truthy(n))return n;return nodes.Length>0?nodes[^1]:null;}
    static string Money(double cents,string currency)=>DynamicNoticesApi.Money(cents/100,currency=="USD"?"Dólar":"Colón").Replace("₡","CRC ");

    internal sealed record Presentation(string Title,string Number,List<string> Lines,string Filename);
    static string Filename(string kind,string number)=>"POS365-"+kind+"-"+Regex.Replace(number,"[^A-Za-z0-9_-]","_")+".pdf";
    // Purchases by mail: subject "Compra C-00002 / Factura … / Proveedor" and the state as the operation that
    // produced the copy: Inclusión, Modificación or Anulado (Exclusión).
    // Subject: "Ingresado · Proveedor · Factura X / Consecutivo C-00002" (Modificado / Anulado as the purchase goes).
    internal static string PurchaseSubject(JsonObject d,string number)
    {
        var state=Str(First(d["status"],d["state"]))=="annulled"?"Anulado":JsText(d["modifiedAt"]).Length>0?"Modificado":"Ingresado";
        var parts=new List<string>{Str(d["documentKind"])=="return"?"Devolución "+state.ToLowerInvariant():state};
        if((d["supplier"] as JsonObject)?["name"] is JsonNode s&&JsText(s).Trim() is {Length:>0} supplier)parts.Add(supplier);
        var tail=new List<string>();
        if(JsText(d["invoice"]).Trim() is {Length:>0} invoice)tail.Add("Factura "+invoice);
        if(number.Trim() is {Length:>0} n)tail.Add("Consecutivo "+n);
        if(tail.Count>0)parts.Add(string.Join(" / ",tail));
        var subject=string.Join(" · ",parts);
        return subject.Length>300?subject[..300]:subject;
    }
    // NOTA of a purchase: the words the Compras screen showed when it was entered (consecutive, stock, cash outflow
    // and the XML codes saved with the articles), the same in a resend; a later Modificación adds its date. It goes in
    // the report PDF and in the mail.
    internal static string PurchaseNote(JsonObject d)
    {
        var number=JsText(d["sequence"]).Trim();if(number.Length==0)return "";
        var returning=Str(d["documentKind"])=="return";var annulled=Str(First(d["status"],d["state"]))=="annulled";
        var note=(returning?"Devolución ":"Compra ")+number+" registrada.";
        note+=" Existencias por bodega actualizadas en SQL.";
        if(JsText(d["cashOutId"]).Length>0&&Str(d["credit"])=="Contado")note+=" Salida de contado registrada en Control de salidas.";
        // The codes of the inclusion: on the document, or in the oldest copy kept by Modificación (it used to drop them).
        var codes=d["codeLinks"] as JsonArray is {Count:>0} own?own
            :(d["changeHistory"] as JsonArray??new JsonArray()).OfType<JsonObject>().Select(h=>(h["before"] as JsonObject)?["codeLinks"] as JsonArray).FirstOrDefault(a=>a is {Count:>0});
        var links=(codes??new JsonArray()).OfType<JsonObject>().Select(l=>JsText(l["code"])+" en "+JsText(l["article"])+" ("+JsText(l["text"])+")").ToList();
        if(links.Count>0)note+=" Códigos del XML: "+string.Join("; ",links)+".";
        string When(JsonNode? at)=>DateTimeOffset.TryParse(JsText(at),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var t)?t.ToOffset(TimeSpan.FromHours(-6)).ToString("dd/MM/yyyy HH:mm",CultureInfo.InvariantCulture):"";
        if(JsText(d["modifiedAt"]) is {Length:>0})note+=" Modificada el "+When(d["modifiedAt"])+".";
        if(annulled)note+=" Anulada"+(When(d["annulledAt"]) is {Length:>0} a?" el "+a:"")+".";
        return note;
    }
    // A purchase is queued while it is being saved, with what the purchase tables knew then (the invoice as its number).
    // At send time it takes the purchase as the Compras screen saved it (C-00003, codes, cash outflow) and the name of
    // its warehouse in Bodegas (Desamparados → Principal); what only the queued copy had (the user) stays.
    internal static async Task<JsonObject> SavedPurchase(SqlConnection db,SqlTransaction? tx,string kind,JsonObject payload,CancellationToken ct)
    {
        if(kind is not ("purchase" or "purchase-return")||payload["document"] is not JsonObject queued)return payload;
        var d=queued;
        try
        {
            if(Guid.TryParse(JsText(queued["id"]),out var id))
            {
                await using var cmd=new SqlCommand("SELECT Payload,CreatedBy FROM dbo.POS365_PurchaseRecord WHERE PurchaseId=@id UNION ALL SELECT Payload,CreatedBy FROM dbo.POS365_PurchaseReturn WHERE ReturnId=@id",db,tx);
                cmd.Parameters.AddWithValue("@id",id);
                string? text=null,author=null;
                await using(var rd=await cmd.ExecuteReaderAsync(ct))if(await rd.ReadAsync(ct)){text=rd.GetString(0);author=rd.IsDBNull(1)?null:rd.GetString(1);}
                if(text is not null&&JsonNode.Parse(text) is JsonObject saved)
                {
                    if(!saved.ContainsKey("user")&&author is {Length:>0})saved["user"]=author;
                    foreach(var (key,value) in queued)if(key!="number"&&!saved.ContainsKey(key))saved[key]=value?.DeepClone();
                    d=saved;
                }
            }
            if(JsText(d["warehouse"]) is {Length:>0} key2)
            {
                await using var name=new SqlCommand("SELECT TOP(1) Name FROM dbo.POS365_Warehouse WHERE [Key]=@k",db,tx);
                name.Parameters.AddWithValue("@k",key2);
                if(await name.ExecuteScalarAsync(ct) is string n&&n.Trim().Length>0)d["warehouseName"]=n.Trim();
            }
        }
        catch(Exception ex) when(ex is SqlException or JsonException){return payload;}
        var copy=(JsonObject)payload.DeepClone();copy["document"]=d==queued?d.DeepClone():d;
        return copy;
    }
    internal static string PurchaseState(JsonObject d)=>Str(First(d["status"],d["state"]))=="annulled"?"Anulado":JsText(d["modifiedAt"]).Length>0?"Modificación":"Inclusión";
    static Presentation MailPresentation(string kind,JsonObject d,JsonObject company)
    {
        var h=d["header"] as JsonObject??new JsonObject();
        var currency=Currency(First(d["currency"],h["moneda"]));string M(double c)=>Money(c,currency);
        var title=kind=="purchase"?(Str(d["documentKind"])=="return"?"Devolución de compra":"Compra"):kind=="cxc-receipt"?"Recibo de Cuentas por cobrar":kind=="internal-return"?"Devolución interna":"Factura interna";
        var number=JsText(kind=="purchase"?First(d["sequence"],d["number"],d["id"]):First(d["number"],d["sequence"],d["id"]));var lines=new List<string>();
        void Put(string label,JsonNode? value){var t=JsText(value);if(value is not null&&t.Length>0)lines.Add(label+": "+t);}
        void PutS(string label,string value){if(value.Length>0)lines.Add(label+": "+value);}
        lines.Add(JsText(First(company["tradeName"],company["legalName"]))is {Length:>0} n?n:"POS 365");
        foreach(var (label,key) in new[]{("Razón social","legalName"),("Cédula","legalId"),("Teléfono","phone"),("Correo","email"),("Dirección","address")})Put(label,company[key]);
        lines.Add("");lines.Add((kind=="purchase"&&Str(d["documentKind"])!="return"?"Consecutivo":title)+" "+number);PutS("Estado",kind=="purchase"?PurchaseState(d):JsText(First(d["state"],d["status"]))is {Length:>0} st?st:"Procesado");
        if(kind=="purchase")
        {
            var s=d["supplier"] as JsonObject??new JsonObject();
            Put("Proveedor",s["name"]);Put("Cédula",s["cedula"]);Put("Factura",d["invoice"]);Put("Fecha de factura",d["invoiceDate"]);Put("Fecha de registro",First(d["systemDate"],d["date"]));Put("Bodega",First(d["warehouseName"],d["warehouse"]));PutS("Moneda",currency);Put("Condición",d["credit"]);Put("Comentario",d["comment"]);lines.Add("");lines.Add("Detalle de productos");
            var i=0;
            foreach(var l in (d["lines"] as JsonArray??new JsonArray()).OfType<JsonObject>())
            {
                lines.Add(++i+". "+JsText(First(l["code"],l["barcode"]))+" · "+JsText(l["name"]));
                foreach(var (label,key) in new[]{("Cantidad","quantity"),("Bonif.","bonus"),("Cajas","boxes"),("Cant. por caja","unitsPerBox"),("Lote","lot"),("Costo sin IVA","cost"),("Desc. 1 (%)","discount1"),("Desc. 2 (%)","discount2"),("Tarifa IVA (fracción)","vatRate")})Put(label,l[key]);
                PutS("Descuento de la línea",M(Num(l["discountCents"])));PutS("Otros cargos de la línea",M(Num(l["otherChargesCents"])));PutS("Subtotal neto",M(Num(l["netSubtotalCents"]??l["subtotalCents"])));PutS("Impuesto de la línea",M(Num(l["vatCents"])));PutS("Total de la línea",M(Num(l["totalCents"])));
            }
            PutS("Subtotal",M(Num(d["subtotalCents"])));PutS("Descuento",M(Num(d["discountCents"])));PutS("Impuesto",M(Num(d["vatCents"])));PutS("Otros cargos",M(Num(First(d["otherChargesCents"],d["chargesCents"]))));PutS("Total",M(Num(d["totalCents"])));
        }
        else if(kind=="cxc-receipt")
        {
            Put("Cliente",d["clientName"]);Put("Cédula",d["identification"]);Put("Fecha",d["date"]);Put("Bodega",d["warehouse"]);PutS("Moneda",currency);Put("Tipo de cambio",d["rate"]);Put("Referencia",d["reference"]);Put("Tipo de recibo",d["kind"]);Put("Método de pago",d["method"]);Put("Cobrador",d["collector"]);Put("Comentario",d["comment"]);lines.Add("");lines.Add("Aplicación a documentos");
            foreach(var a in (d["allocations"] as JsonArray??new JsonArray()).OfType<JsonObject>())lines.Add(JsText(a["number"])+" | Original: "+M(Num(a["original"]))+" | Abono: "+M(Num(a["amount"]))+" | Saldo después: "+M(Num(a["balanceAfter"])));
            PutS("Monto del recibo",M(Num(d["amount"])));
        }
        else
        {
            Put("Cliente",h["clienteNombre"]);Put("Cédula",h["cedula"]);Put("Fecha",h["fecha"]);Put("Despacho",h["despacho"]);Put("Bodega",h["bodega"]);PutS("Moneda",currency);Put("Condición",h["credito"]);Put("Plazo",First(h["plazo"],h["diasCredito"]));Put("Lista de precios",First(h["listaPrecios"],h["lista"]));Put("Marchamo",First(h["marchamo"],h["fob"]));Put("Tipo de cambio",h["cambio"]);Put("Teléfono",h["telefono"]);Put("Correo",h["correo"]);Put("Vendedor",h["vendedor"]);Put("Zona",h["zona"]);Put("Transporte",h["transporte"]);Put("Dirección",h["direccion"]);Put("Comentario",h["comentario"]);lines.Add("");lines.Add("Detalle de productos");
            var i=0;
            foreach(var l in (d["lines"] as JsonArray??new JsonArray()).OfType<JsonObject>())
                lines.Add(++i+". "+JsText(l["code"])+" · "+JsText(l["name"])+" | Unidades: "+JsText(l["units"])+" | Cajas: "+JsText(l["boxes"])+" | Precio: "+M(Math.Round(Num(l["price"])*100,MidpointRounding.AwayFromZero))+" | IVA: "+JsText(JsonValue.Create(Num(l["rate"])*100))+"%"+(Truthy(l["includesVAT"])?" incluido":" adicional")+(Truthy(l["lot"])?" | Lote: "+JsText(l["lot"]):""));
            PutS("Subtotal con impuestos",M(Num(d["gross"])));PutS("Descuento adicional",M(Num(d["discount"])));PutS("Total",M(Num(d["gross"])-Num(d["discount"])));
            foreach(var t in (d["tenders"] as JsonArray??new JsonArray()).OfType<JsonObject>())PutS(JsText(t["method"]),M(Num(t["cents"])));
        }
        Put("Usuario",First(d["user"],d["userName"]));Put("Actualizado",First(d["updatedAt"],d["modifiedAt"],d["recordedAt"],d["date"]));
        return new(title,number,lines,Filename(kind,number));
    }
    internal static Presentation Present(string kind,JsonObject p)
    {
        var d=p["document"] as JsonObject??new JsonObject();var company=p["companyHeader"] as JsonObject??new JsonObject();
        if(kind is "internal-invoice" or "internal-return" or "cxc-receipt" or "purchase" or "purchase-return")
        {
            var mail=MailPresentation(kind=="purchase-return"?"purchase":kind,d,company);
            return mail with{Filename=Filename(kind=="purchase-return"?"purchase":kind,mail.Number)};
        }
        var number=JsText(First(d["number"],d["sequence"],d["id"]));var currency=Currency(d["currency"]);string M(double c)=>Money(c,currency);
        var title=kind=="cxp-payment"?"Pago CXP":kind=="cash-out"?"Control de salidas":(Str(d["noteType"])=="credito"?"Nota de crédito interna":"Nota de débito interna");
        var lines=new List<string>{JsText(First(company["tradeName"],company["legalName"]))is {Length:>0} n?n:"POS 365",JsText(company["legalName"]),"Cédula: "+JsText(company["legalId"]),JsText(company["address"]),JsText(company["phone"]),JsText(company["email"]),"",title+" "+number};
        void Put(string label,JsonNode? value){var t=JsText(value);if(value is not null&&t.Length>0)lines.Add(label+": "+t);}
        void PutS(string label,string value){if(value.Length>0)lines.Add(label+": "+value);}
        var contact=p["contact"] as JsonObject??new JsonObject();
        Put("Contacto",contact["name"]);Put("Fecha",First(d["date"],d["paymentDate"]));Put("Estado",First(d["state"],d["status"]));Put("Bodega",d["warehouse"]);PutS("Moneda",currency);Put("Referencia",First(d["reference"],d["document"]));Put("Comentario",d["comment"]);
        if(kind.StartsWith("note-",StringComparison.Ordinal))
        {
            PutS("Tipo",Str(d["noteType"])=="credito"?"N. CRÉDITO":"N. DÉBITO");PutS("Destinatario",Str(d["type"])=="cliente"?"Cliente":"Proveedor");Put("Factura vinculada",d["invoiceNumber"]);Put("Motivo",d["reason"]);PutS("Plazo",JsText(d["term"])+" días");
            if(DateTime.TryParse(Str(d["date"]),CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal|DateTimeStyles.AssumeUniversal,out var date))PutS("Vencimiento",date.AddDays(Num(d["term"])).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture));
            Put("Tipo de cambio",d["rate"]);PutS("Subtotal",M(Num(d["subtotal"])));PutS("Impuesto",M(Num(d["tax"])));PutS("Otros cargos",M(Num(d["other"])));PutS("Total",M(Num(d["subtotal"])+Num(d["tax"])+Num(d["other"])));
        }
        else if(kind=="cxp-payment")
        {
            lines.Add("");lines.Add("Facturas abonadas");
            foreach(var a in (d["invoiceReferences"] as JsonArray??new JsonArray()).OfType<JsonObject>())lines.Add(JsText(a["number"])+" · Abono: "+M(Math.Round(Num(a["amount"])*100,MidpointRounding.AwayFromZero)));
            PutS("Total",M(Math.Round(Num(d["cash"])*100,MidpointRounding.AwayFromZero)));Put("Salida vinculada",d["cashOutNumber"]);
        }
        else{Put("Cédula",d["identification"]);Put("Tipo de salida",d["exitType"]);Put("Rubro",d["rubro"]);PutS("Monto",M(Num(d["amountCents"])));Put("Compra vinculada",d["purchaseSequence"]);Put("Abono CXP",d["cxpPaymentId"]);}
        Put("Usuario",First(d["user"],d["userName"]));Put("Procesado",First(d["processedAt"],d["updatedAt"],d["createdAt"]));
        return new(title,number,lines,Filename(kind,number));
    }
    // Multi-page letter PDF with Helvetica and WinAnsi text, as the original builds it.
    internal static byte[] Pdf(List<string> lines)
    {
        static double Width(string value)
        {
            double n=0;
            foreach(var r in value.EnumerateRunes()){var c=r.ToString();n+=" ilI.,:;!|'".Contains(c,StringComparison.Ordinal)?2.8:"WM@%".Contains(c,StringComparison.Ordinal)?9.6:"ABCDEFGHKNOPQRSTUVXYZ0123456789".Contains(c,StringComparison.Ordinal)?7:5.8;}
            return n;
        }
        var flat=new List<string>();
        foreach(var value in lines)
            foreach(var raw in value.Replace("\r","").Split('\n'))
            {
                var line=raw;
                while(Width(line)>520)
                {
                    var at=1;while(at<line.Length&&Width(line[..(at+1)])<=520)at++;
                    var space=line.LastIndexOf(' ',Math.Min(at,line.Length-1));if(space>0)at=space;
                    flat.Add(line[..at]);line=line[at..].TrimStart();
                }
                flat.Add(line);
            }
        static string Hex(string value)
        {
            var sb=new StringBuilder();
            foreach(var r in value.EnumerateRunes())
            {
                int code=r.Value<=255?r.Value:r.Value is 0x2013 or 0x2014?45:r.Value==0x2019?39:63;
                sb.Append(code.ToString("x2",CultureInfo.InvariantCulture));
            }
            return sb.ToString();
        }
        var pages=new List<List<string>>();
        for(int i=0;i<flat.Count;i+=47)pages.Add(flat.Skip(i).Take(47).ToList());
        if(pages.Count==0)pages.Add([]);
        var objects=new List<string>{"","<< /Type /Catalog /Pages 2 0 R >>","","<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"};
        var refs=new List<string>();
        for(int index=0;index<pages.Count;index++)
        {
            int id=objects.Count,content=id+1;refs.Add(id+" 0 R");
            var stream="0.13 0.27 0.21 rg\nBT /F1 10 Tf 14 TL 40 750 Td\n"+string.Join("\n",pages[index].Select((line,i)=>(i>0?"T* ":"")+"<"+Hex(line)+"> Tj"))+"\nET\nBT /F1 9 Tf 40 30 Td <"+Hex("POS 365 · Página "+(index+1)+" de "+pages.Count)+"> Tj ET";
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents "+content+" 0 R >>");
            objects.Add("<< /Length "+stream.Length+" >>\nstream\n"+stream+"\nendstream");
        }
        objects[2]="<< /Type /Pages /Count "+pages.Count+" /Kids ["+string.Join(" ",refs)+"] >>";
        var pdf=new StringBuilder("%PDF-1.4\n");var offsets=new List<int>{0};
        for(int i=1;i<objects.Count;i++){offsets.Add(pdf.Length);pdf.Append(i).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");}
        var start=pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Count).Append("\n0000000000 65535 f \n");
        foreach(var o in offsets.Skip(1))pdf.Append(o.ToString("D10",CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Count).Append(" /Root 1 0 R >>\nstartxref\n").Append(start).Append("\n%%EOF");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }

    // ---- Queue upkeep. ----
    static async Task Audit(SqlConnection db,SqlTransaction? tx,string job,string action,string author,CancellationToken ct)
    {
        await using var cmd=Cmd(db,tx,"INSERT dbo.POS365_WhatsappAudit(Job,Action,Author,CreatedAt) VALUES(@job,@action,@author,SYSUTCDATETIME())",("@job",job.Length>200?job[..200]:job),("@action",action),("@author",author));
        await cmd.ExecuteNonQueryAsync(ct);
    }
    // whatsappExpand: each ready event becomes one job per mobile, or one blocked job when the contact can't receive.
    static async Task Expand(SqlConnection db,SqlTransaction tx,CancellationToken ct)
    {
        var events=new List<(string Id,string Payload)>();
        await using(var cmd=Cmd(db,tx,"SELECT TOP(12) EventId,Payload FROM dbo.POS365_WhatsappEvent WHERE State='ready' ORDER BY CreatedAt"))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))while(await rd.ReadAsync(ct))events.Add((rd.GetString(0),rd.GetString(1)));
        foreach(var (id,raw) in events)
        {
            var p=JsonNode.Parse(raw) as JsonObject??new JsonObject();
            var (targets,error)=Targets(p);
            var now=DateTime.UtcNow;
            foreach(var phone in error.Length>0?new List<string>{""}:targets)
            {
                await using var job=Cmd(db,tx,"""
                    IF NOT EXISTS(SELECT 1 FROM dbo.POS365_WhatsappJob WHERE EventId=@event AND ToPhone=@phone) AND EXISTS(SELECT 1 FROM dbo.POS365_WhatsappEvent WHERE EventId=@event AND State='ready')
                     INSERT dbo.POS365_WhatsappJob(JobId,EventId,ToPhone,State,CreatedAt,UpdatedAt,Error) VALUES(@id,@event,@phone,@state,@now,@now,@error)
                    """,("@id",Hash(id+"\n"+phone)),("@event",id),("@phone",phone),("@state",error.Length>0?"blocked":"pending"),("@now",now),("@error",error));
                await job.ExecuteNonQueryAsync(ct);
            }
            await using var done=Cmd(db,tx,"UPDATE dbo.POS365_WhatsappEvent SET State='expanded' WHERE EventId=@id AND State='ready'",("@id",id));
            await done.ExecuteNonQueryAsync(ct);
        }
    }
    static async Task<SqlTransaction?> Begin(SqlConnection db,CancellationToken ct)
    {
        var tx=(SqlTransaction)await db.BeginTransactionAsync(ct);
        await using var lk=Cmd(db,tx,"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.Whatsapp',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @r;");
        if(Convert.ToInt32(await lk.ExecuteScalarAsync(ct))<0){await tx.RollbackAsync(ct);await tx.DisposeAsync();return null;}
        return tx;
    }
    static async Task Housekeeping(SqlConnection db,SqlTransaction tx,CancellationToken ct)
    {
        await Expand(db,tx,ct);
        await using var cmd=Cmd(db,tx,"""
            UPDATE dbo.POS365_WhatsappJob SET State='pending',Attempt=NULL,Device=NULL,LeaseUntil=NULL WHERE State='leased' AND LeaseUntil<SYSUTCDATETIME();
            UPDATE dbo.POS365_WhatsappJob SET State='uncertain',Error=N'El servicio no confirmó el envío. Se conserva para revisar, sin repetirlo.',UpdatedAt=SYSUTCDATETIME() WHERE State='sending' AND UpdatedAt<DATEADD(second,-180,SYSUTCDATETIME());
            """);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // Times of the sender are compared with the SQL clock only (the database server's clock may differ from this
    // PC's); the screen receives them converted to this server's clock.
    sealed record Device(string TokenHash,string Name,string? Installation,long? AgeMs,string State,string? Qr,long? QrRemainingMs)
    {
        public bool Fresh=>AgeMs is long age&&age<=60000;
    }
    static async Task<Device?> ReadDevice(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        await using var cmd=Cmd(db,tx,"SELECT TokenHash,Name,Installation,CAST(DATEDIFF(second,LastSeen,SYSUTCDATETIME()) AS bigint)*1000,State,Qr,CASE WHEN QrExpires>SYSUTCDATETIME() THEN CAST(DATEDIFF(millisecond,SYSUTCDATETIME(),QrExpires) AS bigint) END FROM dbo.POS365_WhatsappDevice WHERE Id=1");
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(!await rd.ReadAsync(ct))return null;
        return new(rd.GetString(0),rd.GetString(1),rd.IsDBNull(2)?null:rd.GetString(2),rd.IsDBNull(3)?null:rd.GetInt64(3),rd.GetString(4),rd.IsDBNull(5)?null:rd.GetString(5),rd.IsDBNull(6)?null:rd.GetInt64(6));
    }
    static JsonObject PublicConfig(Setting s,Device? device,bool admin)=>new(){
        ["configured"]=device is not null,["deviceName"]=device?.Name??"",["enabled"]=s.Enabled,["paused"]=s.Paused,["types"]=s.Types.DeepClone(),["recipients"]=RecipientsJson(s),["version"]=s.Version,
        ["connection"]=device is null?"unconfigured":!device.Fresh?"offline":device.State,
        ["lastCheck"]=device?.AgeMs is long age?Ms(DateTime.UtcNow)-age:0,["mayConfigure"]=admin};
    static IResult Error(string message,int status)=>Results.Json(new {error=message},statusCode:status);
    static IResult Unavailable(WebApplication app,string where,Exception ex)
    {
        app.Logger.LogWarning(ex,"WhatsApp {Where}",where);
        return Error("Sin conexión con la cola de WhatsApp en SQL. La cola confirmada se conserva. Inicialice el esquema 31.",503);
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/whatsapp").RequireAuthorization();
        group.MapGet("",async Task<IResult> (HttpContext context,string? view,string? id,string? state,string? q,string? cursor,CancellationToken ct)=>{
            var admin=context.User.IsInRole("Admin");
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                if(view=="contacts")
                    return Results.Ok(new {contacts=(await Contacts(db,null,null,ct)).Where(IsClient).Select(c=>new {id=Str(c["id"]),name=Str(c["name"]),code=Str(c["code"]),phones=MobilesJson(Field(c,"telefono"))})});
                if(view=="audit")
                {
                    var history=new List<object>();
                    await using var cmd=Cmd(db,null,"SELECT TOP(100) Action,Author,CreatedAt FROM dbo.POS365_WhatsappAudit WHERE Job=@job ORDER BY Seq DESC",("@job",id??""));
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))history.Add(new {action=rd.GetString(0),author=rd.GetString(1),created_at=Ms(rd.GetDateTime(2))});
                    return Results.Ok(new {history});
                }
                await using(var tx=await Begin(db,ct))if(tx is not null){await Housekeeping(db,tx,ct);await tx.CommitAsync(ct);}
                var setting=await ReadSetting(db,null,ct)??throw new InvalidOperationException("Sin configuración");
                var device=await ReadDevice(db,null,ct);
                var filter=state??"";var search=(q??"").Length>200?q![..200]:q??"";
                long before=long.TryParse(cursor,out var c)&&c>0?c:long.MaxValue;
                var jobs=new List<JsonObject>();
                await using(var cmd=Cmd(db,null,"""
                    SELECT TOP(101) j.Seq,j.JobId,j.State,j.ToPhone,j.Attempts,j.UpdatedAt,j.CreatedAt,j.Error,e.Kind,e.Document,e.DocVersion,e.Payload
                    FROM dbo.POS365_WhatsappJob j JOIN dbo.POS365_WhatsappEvent e ON e.EventId=j.EventId
                    WHERE (@state='' OR j.State=@state) AND (@q='' OR CHARINDEX(LOWER(@q),LOWER(e.Document+N' '+e.Payload))>0) AND j.Seq<@cursor
                    ORDER BY j.Seq DESC
                    """,("@state",filter),("@q",search),("@cursor",before)))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        var p=JsonNode.Parse(rd.GetString(11)) as JsonObject??new JsonObject();var d=p["document"] as JsonObject;
                        jobs.Add(new JsonObject{["cursor"]=rd.GetInt64(0),["id"]=rd.GetString(1),["state"]=rd.GetString(2),["to_phone"]=rd.GetString(3),["attempts"]=rd.GetInt32(4),
                            ["updated_at"]=Ms(rd.GetDateTime(5)),["created_at"]=Ms(rd.GetDateTime(6)),["error"]=rd.GetString(7),["kind"]=rd.GetString(8),["document"]=rd.GetString(9),
                            ["version"]=rd.GetString(10),["contact"]=p["contact"]?["name"]?.DeepClone(),["number"]=d?["number"]?.DeepClone(),["sequence"]=d?["sequence"]?.DeepClone()});
                    }
                var counts=new List<object>();
                await using(var cmd=Cmd(db,null,"SELECT State,COUNT(*) FROM dbo.POS365_WhatsappJob GROUP BY State"))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))while(await rd.ReadAsync(ct))counts.Add(new {state=rd.GetString(0),count=rd.GetInt32(1)});
                return Results.Ok(new JsonObject{["config"]=PublicConfig(setting,device,admin),["jobs"]=new JsonArray(jobs.Take(100).Select(j=>(JsonNode?)j).ToArray()),
                    ["counts"]=JsonSerializer.SerializeToNode(counts),["next"]=jobs.Count>100?jobs[99]["cursor"]!.DeepClone():null});
            }catch(Exception ex) when (ex is SqlException or InvalidOperationException){return Unavailable(app,"GET",ex);}
        });
        group.MapPost("",async Task<IResult> (JsonElement raw,HttpContext context,CancellationToken ct)=>{
            if(raw.ValueKind!=JsonValueKind.Object||raw.GetRawText().Length>100000)return Error("Solicitud inválida.",400);
            var body=JsonNode.Parse(raw.GetRawText())!.AsObject();var action=Str(body["action"]);
            var admin=context.User.IsInRole("Admin");var user=context.User.Identity?.Name??"";
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=await Begin(db,ct);
                if(tx is null)return Error("La cola de WhatsApp está ocupada. Reintente.",409);
                var setting=await ReadSetting(db,tx,ct)??throw new InvalidOperationException("Sin configuración");
                var device=await ReadDevice(db,tx,ct);
                async Task<IResult> Done(object result){await tx.CommitAsync(ct);return Results.Ok(result);}
                if(action=="settings")
                {
                    if(!admin)return Error("Solo un administrador puede configurar WhatsApp.",403);
                    if(body["enabled"] is not JsonValue en||en.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)||body["paused"] is not JsonValue pa||pa.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False)||
                       body["types"] is not JsonObject types||types.Any(t=>!Kinds.ContainsKey(t.Key)||t.Value is not JsonValue tv||tv.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))||SafeInt(body["version"]) is not long version)
                        return Error("Revise los tipos de documento y la configuración.",400);
                    // Recipients (schema 52): optional; without them the saved ones stay.
                    var recipients=setting.Recipients;
                    if(body["recipients"] is JsonNode rnode)
                    {
                        if(rnode is not JsonObject given||given["groups"] is not JsonObject givenGroups||given["kinds"] is not JsonObject givenKinds||givenGroups.Any(g=>!Groups.ContainsKey(g.Key))||givenKinds.Any(k=>!Kinds.ContainsKey(k.Key)))
                            return Error("Revise a quién se envía cada tipo de documento.",400);
                        var groups=new JsonObject();var counts=new Dictionary<string,int>();
                        foreach(var (groupKey,groupLabel) in Groups)
                        {
                            var typed=Str(givenGroups[groupKey]);if(typed.Length>500)return Error("Los celulares del "+groupLabel+" son demasiado largos.",400);
                            var list=Mobiles(typed);
                            if(list.Invalid.Count>0)return Error("Revise los celulares del "+groupLabel+": "+string.Join(", ",list.Invalid)+". Use 8 dígitos (8888-8888) o el número con + y código de país; sepárelos con punto y coma.",400);
                            groups[groupKey]=list.Display;counts[groupKey]=list.Phones.Count;
                        }
                        var kinds=new JsonObject();
                        foreach(var (typeKey,label) in Kinds)
                        {
                            var dest=Str(givenKinds[typeKey]);if(dest!="contact"&&!Groups.ContainsKey(dest))dest=DefaultTo(typeKey);
                            if(dest!="contact"&&counts[dest]==0&&types[typeKey] is JsonValue on&&on.GetValueKind()==JsonValueKind.True)
                                return Error(label+" está activado y se envía al "+Groups[dest]+", pero ese grupo no tiene celulares. Escríbalos arriba.",400);
                            kinds[typeKey]=dest;
                        }
                        recipients=new JsonObject{["groups"]=groups,["kinds"]=kinds};
                    }
                    await using(var cmd=Cmd(db,tx,"UPDATE dbo.POS365_WhatsappSetting SET Enabled=@enabled,Paused=@paused,Types=@types,Recipients=@recipients,Version=Version+1,UpdatedBy=@user WHERE Id=1 AND Version=@version",
                        ("@enabled",en.GetValue<bool>()),("@paused",pa.GetValue<bool>()),("@types",types.ToJsonString()),("@recipients",recipients.ToJsonString()),("@user",user),("@version",version)))
                        if(await cmd.ExecuteNonQueryAsync(ct)!=1)return Error("Otro usuario cambió la configuración. Actualice antes de guardar.",409);
                    await Audit(db,tx,"settings","Configuración actualizada",user,ct);
                    return await Done(new {ok=true});
                }
                if(action=="pair")
                {
                    if(!admin||body["confirm"] is not JsonValue cf||cf.GetValueKind()!=JsonValueKind.True)return Error("Se requiere un administrador para configurar el servicio.",403);
                    var name=Str(body["name"]).Trim();if(name.Length==0)name="WhatsApp de POS 365";if(name.Length>80)name=name[..80];
                    await using(var busy=Cmd(db,tx,"SELECT TOP(1) 1 FROM dbo.POS365_WhatsappJob WHERE State IN ('leased','sending','uncertain','accepted')"))
                        if(await busy.ExecuteScalarAsync(ct) is not null)return Error("Revise los envíos en curso o sin confirmación antes de reemplazar el servicio.",409);
                    var token=Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
                    await using(var cmd=Cmd(db,tx,"""
                        IF EXISTS(SELECT 1 FROM dbo.POS365_WhatsappDevice WHERE Id=1)
                         UPDATE dbo.POS365_WhatsappDevice SET TokenHash=@hash,Name=@name,Installation=NULL,LastSeen=NULL,State='disconnected',Qr=NULL,QrExpires=NULL WHERE Id=1;
                        ELSE INSERT dbo.POS365_WhatsappDevice(Id,TokenHash,Name,State) VALUES(1,@hash,@name,'disconnected');
                        """,("@hash",Hash(token)),("@name",name)))
                        await cmd.ExecuteNonQueryAsync(ct);
                    await Audit(db,tx,"device","Nueva clave de conexión del servidor",user,ct);
                    return await Done(new {token,server=context.Request.Scheme+"://"+context.Request.Host,name});
                }
                if(action=="connection")return await Done(PublicConfig(setting,device,admin));
                if(action=="qr")
                {
                    if(!admin)return Error("Solo un administrador puede vincular WhatsApp.",403);
                    if(device?.Qr is null||device.QrRemainingMs is not long remaining||remaining<=0)return Error("El programa de envío todavía no tiene un QR disponible. Consulte la conexión y vuelva a intentarlo.",409);
                    return await Done(new {qr=device.Qr,expires=Ms(DateTime.UtcNow)+remaining});
                }
                if(action is "process" or "check"){await Housekeeping(db,tx,ct);return await Done(new {ok=true,connection=PublicConfig(setting,device,admin)["connection"]!.GetValue<string>()});}
                if(action=="test")
                {
                    if(!admin)return Error("Solo un administrador puede enviar pruebas.",403);
                    if(!setting.Enabled||setting.Paused)return Error("Active WhatsApp y reanude la cola antes de enviar la prueba.",409);
                    var operation=Str(body["operation"]);if(!Uuid().IsMatch(operation))return Error("Prueba inválida.",400);
                    var contact=(await Contacts(db,tx,Str(body["contactId"]),ct)).FirstOrDefault(IsClient);
                    if(contact is null)return Error("Seleccione un cliente activo de Contactos.",400);
                    var p=new JsonObject{["document"]=new JsonObject{["id"]="Prueba",["number"]="Prueba"},["contact"]=ContactJson(contact),["companyHeader"]=await CompanyHeader(db,tx,ct)};
                    var mobiles=Mobiles(Field(contact,"telefono"));if(mobiles.Phones.Count==0||mobiles.Invalid.Count>0)return Error("Revise Celular en Contactos antes de enviar la prueba.",400);
                    var eventId="test:"+user+":"+operation;
                    await using(var cmd=Cmd(db,tx,"IF NOT EXISTS(SELECT 1 FROM dbo.POS365_WhatsappEvent WHERE EventId=@id) INSERT dbo.POS365_WhatsappEvent(EventId,Kind,Document,DocVersion,Payload,State,Author,CreatedAt) VALUES(@id,'test',N'Prueba',@op,@payload,'ready',@user,SYSUTCDATETIME())",
                        ("@id",eventId.Length>200?eventId[..200]:eventId),("@op",operation),("@payload",p.ToJsonString()),("@user",user)))
                        await cmd.ExecuteNonQueryAsync(ct);
                    await Expand(db,tx,ct);await Audit(db,tx,eventId,"Prueba solicitada",user,ct);
                    return await Done(new {ok=true});
                }
                if(action is not ("pause" or "resume" or "retry" or "cancel" or "clear" or "pdf"))return Error("Acción inválida.",400);
                if(action=="clear")
                {
                    if(!admin||body["confirm"] is not JsonValue cf||cf.GetValueKind()!=JsonValueKind.True)return Error("Confirme la limpieza con un administrador.",403);
                    await using(var cmd=Cmd(db,tx,$"""
                        INSERT dbo.POS365_WhatsappAudit(Job,Action,Author,CreatedAt) SELECT JobId,N'Pendiente cancelado al limpiar cola',@user,SYSUTCDATETIME() FROM dbo.POS365_WhatsappJob WHERE State IN {WaitingSql};
                        UPDATE dbo.POS365_WhatsappJob SET State='cancelled',Error=N'Cancelado al limpiar cola',UpdatedAt=SYSUTCDATETIME() WHERE State IN {WaitingSql};
                        UPDATE dbo.POS365_WhatsappEvent SET State='cancelled' WHERE State='ready';
                        """,("@user",user)))
                        await cmd.ExecuteNonQueryAsync(ct);
                    return await Done(new {ok=true});
                }
                string jobId=Str(body["id"]),jobState="",kind="",eventKey="",payloadText="";
                await using(var cmd=Cmd(db,tx,"SELECT j.State,e.Kind,e.EventId,e.Payload FROM dbo.POS365_WhatsappJob j JOIN dbo.POS365_WhatsappEvent e ON e.EventId=j.EventId WHERE j.JobId=@id",("@id",jobId.Length==64?jobId:"")))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    if(await rd.ReadAsync(ct)){jobState=rd.GetString(0);kind=rd.GetString(1);eventKey=rd.GetString(2);payloadText=rd.GetString(3);}
                if(jobState.Length==0)return Error("No se encontró el envío.",404);
                if(action=="pdf")
                {
                    if(kind=="test")return Error("La prueba es un mensaje de texto.",400);
                    var docPayload=await SavedPurchase(db,tx,kind,JsonNode.Parse(payloadText) as JsonObject??new JsonObject(),ct);var doc=Present(kind,docPayload);
                    return await Done(new {filename=doc.Filename,pdf=Convert.ToBase64String(await DocumentPdf(db,tx,kind,docPayload,doc,ct))});
                }
                if(!admin)return Error("Solo un administrador puede administrar la cola.",403);
                var (from,to)=action switch{"pause"=>(new[]{"pending","leased"},"paused"),"resume"=>(new[]{"paused"},"pending"),"retry"=>(new[]{"failed","blocked"},"pending"),_=>(Waiting,"cancelled")};
                if(!from.Contains(jobState))return Error("Este envío ya está en curso o sin confirmación. Revise su estado; no se repetirá automáticamente.",409);
                if(action=="retry"&&jobState=="blocked")
                {
                    // The retry takes the recipients saved now for this type and the contact as it is now in Contactos.
                    var p=JsonNode.Parse(payloadText) as JsonObject??new JsonObject();var old=p["contact"] as JsonObject??new JsonObject();
                    var recipient=kind=="test"?new JsonObject{["to"]="contact",["phones"]=""}:RecipientFor(setting,kind);p["recipients"]=recipient;
                    if(Str(recipient["to"]) is "contact" or "both")
                    {
                        var contact=(await Contacts(db,tx,Str(old["id"]),ct)).FirstOrDefault();
                        if(contact is null&&Str(recipient["to"])=="contact")return Error("Corrija el contacto antes de reintentar.",400);
                        if(contact is not null)p["contact"]=ContactJson(contact);
                    }
                    var (retryPhones,retryError)=Targets(p);
                    if(retryPhones.Count==0)return Error(retryError.Length>0?retryError:"Revise Celular y el estado de Contactos.",400);
                    await using(var cmd=Cmd(db,tx,"""
                        UPDATE dbo.POS365_WhatsappEvent SET Payload=@payload,State='ready' WHERE EventId=@event AND EXISTS(SELECT 1 FROM dbo.POS365_WhatsappJob WHERE JobId=@job AND State='blocked');
                        UPDATE dbo.POS365_WhatsappJob SET State='cancelled',Error=N'Celular corregido; se generó el envío válido.',UpdatedAt=SYSUTCDATETIME() WHERE JobId=@job AND State='blocked';
                        """,("@payload",p.ToJsonString()),("@event",eventKey),("@job",jobId)))
                        await cmd.ExecuteNonQueryAsync(ct);
                    await Expand(db,tx,ct);
                }
                else
                    await using(var cmd=Cmd(db,tx,"UPDATE dbo.POS365_WhatsappJob SET State=@to,Due=NULL,UpdatedAt=SYSUTCDATETIME(),Error=@error WHERE JobId=@id AND State=@from",
                        ("@to",to),("@error",action=="cancel"?"Cancelado por el usuario.":""),("@id",jobId),("@from",jobState)))
                        await cmd.ExecuteNonQueryAsync(ct);
                await Audit(db,tx,jobId,action,user,ct);
                return await Done(new {ok=true});
            }catch(Exception ex) when (ex is SqlException or InvalidOperationException){return Unavailable(app,"POST",ex);}
        });

        // The sender program's own endpoint: a restricted key, only from this PC. It can only claim queued copies
        // and report what WhatsApp confirmed; it can't create, change, delete or pay any business document.
        app.MapPost("/api/whatsapp-device",async Task<IResult> (HttpContext context,CancellationToken ct)=>{
            if(context.Connection.RemoteIpAddress is not IPAddress ip||!IPAddress.IsLoopback(ip))return Results.Json(new {},statusCode:403);
            if(!(context.Request.ContentType??"").StartsWith("application/json",StringComparison.OrdinalIgnoreCase))return Results.Json(new {},statusCode:403);
            var token=(context.Request.Headers.Authorization.ToString()).Replace("Bearer ","");
            if(!TokenPattern().IsMatch(token))return Results.Json(new {},statusCode:403);
            JsonObject body;
            try{body=await JsonNode.ParseAsync(context.Request.Body,cancellationToken:ct) as JsonObject??throw new JsonException();}catch(JsonException){return Results.Json(new {},statusCode:400);}
            var installation=Str(body["installation"]);if(!Uuid().IsMatch(installation))return Results.Json(new {},statusCode:400);
            var action=Str(body["action"]);
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=await Begin(db,ct);
                if(tx is null)return Results.Json(new {error="Cola ocupada."},statusCode:409);
                var device=await ReadDevice(db,tx,ct);
                if(device is null||!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(device.TokenHash),Encoding.ASCII.GetBytes(Hash(token))))return Results.Json(new {},statusCode:403);
                if(device.Installation is null)
                {
                    await using var bind=Cmd(db,tx,"UPDATE dbo.POS365_WhatsappDevice SET Installation=@inst WHERE Id=1 AND Installation IS NULL",("@inst",installation));
                    await bind.ExecuteNonQueryAsync(ct);device=device with{Installation=installation};
                }
                if(device.Installation!=installation)return Results.Json(new {error="Esta clave ya está vinculada a otra instalación."},statusCode:409);
                var setting=await ReadSetting(db,tx,ct)??throw new InvalidOperationException("Sin configuración");
                async Task<IResult> Done(object result){await tx.CommitAsync(ct);return Results.Ok(result);}
                if(action=="heartbeat")
                {
                    var state=Str(body["state"]);var qr=body["qr"] is JsonValue qv&&qv.GetValueKind()==JsonValueKind.String?qv.GetValue<string>():null;
                    if(state is not ("ready" or "qr" or "connecting" or "disconnected" or "auth-failed")||qr is not null&&(qr.Length>300000||!Regex.IsMatch(qr,@"^data:image/png;base64,[A-Za-z0-9+/]+=*$")))return Results.Json(new {},statusCode:400);
                    var ttl=Math.Min(Math.Max(Num(body["qrTtl"]),0),40000);
                    await using(var cmd=Cmd(db,tx,"UPDATE dbo.POS365_WhatsappDevice SET State=@state,LastSeen=SYSUTCDATETIME(),Qr=@qr,QrExpires=CASE WHEN @withQr=1 THEN DATEADD(millisecond,@ttl,SYSUTCDATETIME()) END WHERE Id=1",
                        ("@state",state),("@qr",state=="qr"?qr:null),("@withQr",state=="qr"&&qr is not null?1:0),("@ttl",(int)ttl)))
                        await cmd.ExecuteNonQueryAsync(ct);
                    return await Done(new {ok=true,enabled=setting.Enabled,paused=setting.Paused});
                }
                if(action=="recover")
                {
                    // Restores delivery tracking after the sender restarts; never returns documents or phones.
                    var after=body["after"] is JsonValue av&&av.GetValueKind()==JsonValueKind.String&&av.GetValue<string>().Length<=200?av.GetValue<string>():"";
                    var rows=new List<object>();string last="";
                    await using(var cmd=Cmd(db,tx,"SELECT TOP(100) JobId,Attempt,State,ProviderId FROM dbo.POS365_WhatsappJob WHERE Device=@inst AND JobId>@after AND State IN ('accepted','sent','uncertain') AND ProviderId IS NOT NULL ORDER BY JobId",("@inst",installation),("@after",after)))
                    await using(var rd=await cmd.ExecuteReaderAsync(ct))
                        while(await rd.ReadAsync(ct)){last=rd.GetString(0);rows.Add(new {id=last,attempt=rd.IsDBNull(1)?null:rd.GetGuid(1).ToString(),state=rd.GetString(2),messageId=rd.GetString(3)});}
                    return await Done(new {jobs=rows,next=rows.Count==100?last:null});
                }
                if(action=="claim")
                {
                    await Housekeeping(db,tx,ct);
                    if(!setting.Enabled||setting.Paused||device.State!="ready"||!device.Fresh)return await Done(new {job=(object?)null});
                    var rows=new List<(string Id,string Phone,string Kind,string Payload)>();
                    await using(var cmd=Cmd(db,tx,"SELECT TOP(30) j.JobId,j.ToPhone,e.Kind,e.Payload FROM dbo.POS365_WhatsappJob j JOIN dbo.POS365_WhatsappEvent e ON e.EventId=j.EventId WHERE j.State='pending' AND (j.Due IS NULL OR j.Due<=SYSUTCDATETIME()) AND e.State='expanded' ORDER BY j.CreatedAt"))
                    await using(var rd=await cmd.ExecuteReaderAsync(ct))while(await rd.ReadAsync(ct))rows.Add((rd.GetString(0),rd.GetString(1),rd.GetString(2),rd.GetString(3)));
                    foreach(var j in rows)
                    {
                        if(j.Kind!="test"&&!TypeEnabled(setting,j.Kind))continue;
                        var jobPayload=await SavedPurchase(db,tx,j.Kind,JsonNode.Parse(j.Payload) as JsonObject??new JsonObject(),ct);
                        var doc=j.Kind=="test"?null:Present(j.Kind,jobPayload);
                        var pdf=doc is null?null:Convert.ToBase64String(await DocumentPdf(db,tx,j.Kind,jobPayload,doc,ct));
                        if(pdf is not null&&pdf.Length>10000000)
                        {
                            await using var fail=Cmd(db,tx,"UPDATE dbo.POS365_WhatsappJob SET State='failed',Error=N'El PDF excede el tamaño permitido.',UpdatedAt=SYSUTCDATETIME() WHERE JobId=@id AND State='pending'",("@id",j.Id));
                            await fail.ExecuteNonQueryAsync(ct);continue;
                        }
                        var attempt=Guid.NewGuid();
                        await using var claim=Cmd(db,tx,"UPDATE dbo.POS365_WhatsappJob SET State='leased',Attempt=@attempt,Device=@inst,LeaseUntil=DATEADD(second,60,SYSUTCDATETIME()),UpdatedAt=SYSUTCDATETIME() WHERE JobId=@id AND State='pending' AND EXISTS(SELECT 1 FROM dbo.POS365_WhatsappSetting WHERE Id=1 AND Enabled=1 AND Paused=0 AND Version=@version)",
                            ("@attempt",attempt),("@inst",installation),("@id",j.Id),("@version",setting.Version));
                        if(await claim.ExecuteNonQueryAsync(ct)!=1)continue;
                        return await Done(new {job=new {id=j.Id,attempt=attempt.ToString(),to=j.Phone,kind=j.Kind,filename=doc?.Filename,pdf,text=doc is not null?doc.Title+" "+doc.Number+" · POS 365":"Prueba de envío WhatsApp — POS 365."}});
                    }
                    return await Done(new {job=(object?)null});
                }
                var jobId=Str(body["id"]);var attemptText=Str(body["attempt"]);var at=Guid.TryParse(attemptText,out var parsedAttempt)?parsedAttempt:Guid.Empty;
                string jobState="",jobKind="",provider="";
                await using(var cmd=Cmd(db,tx,"SELECT j.State,e.Kind,j.ProviderId FROM dbo.POS365_WhatsappJob j JOIN dbo.POS365_WhatsappEvent e ON e.EventId=j.EventId WHERE j.JobId=@id AND j.Attempt=@attempt AND j.Device=@inst",
                    ("@id",jobId.Length==64?jobId:""),("@attempt",at),("@inst",installation)))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    if(await rd.ReadAsync(ct)){jobState=rd.GetString(0);jobKind=rd.GetString(1);provider=rd.IsDBNull(2)?"":rd.GetString(2);}
                if(jobState.Length==0)return Results.Json(new {error="El envío ya no está asignado a esta instalación."},statusCode:409);
                if(action=="begin")
                {
                    if(jobState=="sending")return await Done(new {ok=true});
                    if(!setting.Enabled||setting.Paused||(jobKind!="test"&&!TypeEnabled(setting,jobKind)))return Results.Json(new {error="El envío está pausado."},statusCode:409);
                    await using var cmd=Cmd(db,tx,"UPDATE dbo.POS365_WhatsappJob SET State='sending',Attempts=Attempts+1,UpdatedAt=SYSUTCDATETIME() WHERE JobId=@id AND Attempt=@attempt AND Device=@inst AND State='leased' AND LeaseUntil>=SYSUTCDATETIME()",
                        ("@id",jobId),("@attempt",at),("@inst",installation));
                    return await cmd.ExecuteNonQueryAsync(ct)==1?await Done(new {ok=true}):Results.Json(new {error="El envío fue cancelado, pausado o reasignado."},statusCode:409);
                }
                if(action=="status")return await Done(new {state=jobState});
                if(action=="report")
                {
                    var rank=new Dictionary<string,int>{["sending"]=0,["uncertain"]=1,["failed"]=1,["accepted"]=2,["sent"]=3,["delivered"]=4};
                    var next=Str(body["state"]);
                    if(next is not ("accepted" or "sent" or "delivered" or "uncertain" or "failed")||!rank.ContainsKey(jobState))return Results.Json(new {},statusCode:409);
                    if(next=="failed"&&jobState is not ("sending" or "failed"))return Results.Json(new {},statusCode:409);
                    if(rank[jobState]>rank[next])return await Done(new {ok=true});
                    var messageId=body["messageId"] is JsonValue mv&&mv.GetValueKind()==JsonValueKind.String&&mv.GetValue<string>().Length<=250?mv.GetValue<string>():provider.Length>0?provider:null;
                    var error=next=="uncertain"?"El envío no tiene confirmación. No se repetirá automáticamente.":next=="failed"?"El servicio confirmó que el documento no se envió. Revise el celular o la conexión.":"";
                    await using var cmd=Cmd(db,tx,"UPDATE dbo.POS365_WhatsappJob SET State=@next,ProviderId=@provider,Error=@error,UpdatedAt=SYSUTCDATETIME() WHERE JobId=@id AND Attempt=@attempt AND Device=@inst AND State=@state",
                        ("@next",next),("@provider",messageId),("@error",error),("@id",jobId),("@attempt",at),("@inst",installation),("@state",jobState));
                    await cmd.ExecuteNonQueryAsync(ct);
                    return await Done(new {ok=true});
                }
                return Results.Json(new {},statusCode:400);
            }catch(Exception ex) when (ex is SqlException or InvalidOperationException){app.Logger.LogWarning(ex,"WhatsApp device");return Results.Json(new {error="Sin conexión con la cola."},statusCode:503);}
        });
    }
}
