using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

// CXC receipts in SQL Server (schema 20), a port of the original manageCxcReceipts.
// GET returns clients (Contactos marked as client), their open invoices, balances, receipts and the
// next number; ?exclude= leaves a receipt out of the invoice balances (modifying it), ?history= lists
// its versions. POST includes, modifies or annuls a receipt. Invoices are the Facturación interna invoices
// on credit (schema 41) and the balances recorded in Contactos (pendingInvoices); the credit invoices and
// returns of the client add to its balance, as in 1.97. Notas
// Comercial Internos (schema 26) adjust the balances and appear in the ledger. Every write runs under one lock, so two receipts cannot pay the same balance twice.
internal static partial class CxcApi
{
    static readonly string[] Methods=["Efectivo","Cheque","Depósito","Transferencia","SINPE","Tarjeta"];
    [GeneratedRegex("^[a-f0-9-]{36}$",RegexOptions.IgnoreCase)] private static partial Regex OperationPattern();
    [GeneratedRegex(@"^[^\s@<>]+@[^\s@<>]+\.[^\s@<>]+$")] private static partial Regex EmailPattern();
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")] private static partial Regex DatePattern();

    sealed record Context(List<JsonObject> Clients,List<JsonObject> Invoices,List<JsonObject> Receipts,List<JsonObject> Balances);

    // JavaScript-like reading of the stored records.
    internal static bool Truthy(JsonNode? n)=>n is not null&&n.GetValueKind() switch{
        JsonValueKind.True=>true,JsonValueKind.False or JsonValueKind.Null or JsonValueKind.Undefined=>false,
        JsonValueKind.String=>n.GetValue<string>().Length>0,JsonValueKind.Number=>n.GetValue<double>()!=0,_=>true};
    internal static string Str(JsonNode? n)=>n is null?"":n.GetValueKind() switch{
        JsonValueKind.String=>n.GetValue<string>(),JsonValueKind.Number=>n.ToJsonString(),JsonValueKind.True=>"true",JsonValueKind.False=>"false",_=>""};
    internal static string Or(JsonNode? a,JsonNode? b)=>Truthy(a)?Str(a):Str(b);
    internal static long? SafeInt(JsonNode? n)
    {
        if(n is null||n.GetValueKind()!=JsonValueKind.Number)return null;
        if(n is JsonValue v&&v.TryGetValue<long>(out var whole))return Math.Abs(whole)<=9007199254740991?whole:null;
        var d=n.GetValue<double>();
        return Math.Floor(d)==d&&Math.Abs(d)<=9007199254740991d?(long)d:null;
    }
    internal static bool IsStr(JsonNode? n,int max,out string value)
    {
        value="";
        if(n is null||n.GetValueKind()!=JsonValueKind.String)return false;
        value=n.GetValue<string>();return value.Length<=max;
    }
    internal static JsonNode? FieldNode(JsonObject c,string name,int index)
    {
        if(c["fields"] is not JsonArray fields)return null;
        foreach(var f in fields)
            if(f is JsonArray a&&a.Count>0&&Str(a[0])==name)return a.Count>index?a[index]:null;
        return null;
    }
    static string Field(JsonObject c,string name)=>Truthy(FieldNode(c,name,1))?Str(FieldNode(c,name,1)):"";
    internal static bool IsClient(JsonObject c)
    {
        if(c["active"] is JsonNode a&&a.GetValueKind()==JsonValueKind.False)return false;
        if(Truthy(c["deleted"]))return false;
        bool Flag(string name){var node=FieldNode(c,name,2);return Truthy(node is null||node.GetValueKind()==JsonValueKind.Null?FieldNode(c,name,1):node);}
        return Truthy(c["customer"])||Truthy(c["client"])||Flag("esCliente")||Flag("esClienteInterno");
    }
    internal static string Currency(JsonNode? n)=>Str(n) is "USD" or "Dólar"?"USD":"CRC";
    internal static bool ValidDate(string v)=>DatePattern().IsMatch(v)&&DateTime.TryParseExact(v,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _);
    static long Cents(string raw)
    {
        if(raw.Trim().Length==0)return 0;
        return (long)Math.Floor(double.Parse(raw,NumberStyles.Float,CultureInfo.InvariantCulture)*100+0.5);
    }
    // parseInt of JavaScript: the leading whole number of the text, 0 when there is none.
    internal static int LeadingInt(string raw)
    {
        var m=Regex.Match(raw,@"^\s*([+-]?\d{1,6})");
        return m.Success?int.Parse(m.Groups[1].Value,CultureInfo.InvariantCulture):0;
    }
    static bool Numeric(string raw)=>raw.Trim().Length==0||double.TryParse(raw,NumberStyles.Float,CultureInfo.InvariantCulture,out var d)&&double.IsFinite(d);
    internal static JsonObject Row(string id,int version,string payload)
    {
        var o=JsonNode.Parse(payload)!.AsObject();o["id"]=id;o["number"]=id;o["version"]=version;return o;
    }

    static async Task<Context> Load(SqlConnection db,SqlTransaction? tx,string exclude,CancellationToken ct)
    {
        var contacts=new List<JsonObject>();
        await using(var cmd=new SqlCommand("SELECT RecordJson FROM dbo.POS365_Contact ORDER BY Code",db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
                if(JsonNode.Parse(rd.GetString(0)) is JsonObject c&&IsClient(c))contacts.Add(c);
        var receipts=new List<JsonObject>();
        await using(var cmd=new SqlCommand("SELECT Id,Version,Payload FROM dbo.POS365_CxcReceipt ORDER BY Seq DESC",db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))receipts.Add(Row(rd.GetString(0),rd.GetInt32(1),rd.GetString(2)));
        var clients=contacts.Select(c=>new JsonObject{["id"]=Str(c["id"]),["code"]=Str(c["code"]),["name"]=Truthy(c["name"])?Str(c["name"]):Str(c["code"]),
            ["cedula"]=Str(c["cedula"]),["phone"]=Field(c,"telefono"),["email"]=Field(c,"correo"),["collector"]=Field(c,"cobrador")}).ToList();
        // Facturación interna: each invoice on credit is an invoice to collect, due after its days of credit.
        var documents=(await InternalDocumentsApi.Records(db,tx,ct)).OfType<JsonObject>().Where(b=>SafeInt(b["inventoryPostingVersion"])==1&&Str(b["status"])!="annulled"&&b["header"] is JsonObject h&&Str(h["credito"])=="Crédito").ToList();
        var invoices=new List<JsonObject>();
        foreach(var bill in documents)
        {
            var header=(JsonObject)bill["header"]!;
            if(Str(bill["documentKind"])=="return")continue;
            var amount=(SafeInt(bill["gross"])??0)-(SafeInt(bill["discount"])??0);if(amount<=0)continue;
            var date=Or(header["fecha"],bill["recordedAt"]);if(date.Length>10)date=date[..10];
            var due=ValidDate(date)?DateTime.ParseExact(date,"yyyy-MM-dd",CultureInfo.InvariantCulture).AddDays(LeadingInt(Or(header["plazo"],header["diasCredito"]))).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):"";
            invoices.Add(new JsonObject{["id"]="internal:"+Str(bill["number"]),["number"]=Str(bill["number"]),["clientId"]=Str(header["clientId"]),["currency"]=Currency(header["moneda"]),
                ["date"]=date,["due"]=due,["warehouse"]=Str(header["bodega"]),["original"]=amount,["opening"]=amount,["source"]="Facturación interna"});
        }
        // Balances recorded in Contactos (the original's "Saldo registrado"), unless the internal invoice is already listed.
        foreach(var contact in contacts)
        {
            var seen=new HashSet<string>();var cid=Str(contact["id"]);
            if(contact["pendingInvoices"] is not JsonArray pending)continue;
            foreach(var item in pending)
            {
                if(item is not JsonObject b)continue;
                var key=Or(b["id"],b["account"]);var original=SafeInt(b["original"]);var balance=SafeInt(b["balance"]);
                if(key.Length==0||seen.Contains(key)||original is null||balance is null||balance<0)continue;
                seen.Add(key);
                if(invoices.Any(i=>Str(i["clientId"])==cid&&Str(i["number"])==Str(b["account"])))continue;
                invoices.Add(new JsonObject{["id"]="legacy:"+cid+":"+key,["number"]=Truthy(b["account"])?Str(b["account"]):key,["clientId"]=cid,
                    ["currency"]=Currency(b["currency"]),["date"]=Or(b["date"],null),["due"]=Or(b["due"],null),["warehouse"]=Or(b["warehouse"],null),
                    ["original"]=original,["opening"]=balance,["source"]="Saldo registrado"});
            }
        }
        var active=receipts.Where(r=>Str(r["state"])=="Activa").ToList();
        foreach(var bill in invoices)
        {
            var id=Str(bill["id"]);long paid=0;
            foreach(var r in active.Where(r=>Str(r["id"])!=exclude))
                if(r["allocations"] is JsonArray list)
                    foreach(var a in list.OfType<JsonObject>())if(Str(a["invoice"])==id)paid+=SafeInt(a["amount"])??0;
            bill["paid"]=paid;bill["balance"]=SafeInt(bill["opening"])!.Value-paid;
        }
        // Notas Comercial Internos (schema 26) adjust the client balance: credits lower it, debits raise it.
        var notes=new Dictionary<(string,string),long>();
        await using(var cmd=new SqlCommand("SELECT Party,Currency,SUM(Amount) FROM dbo.POS365_CommercialNoteLedger WHERE Account='CXC' GROUP BY Party,Currency",db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))notes[(rd.GetString(0),rd.GetString(1))]=rd.GetInt64(2);
        var balances=new List<JsonObject>();
        foreach(var contact in contacts)
        foreach(var currency in new[]{"CRC","USD"})
        {
            var cid=Str(contact["id"]);
            var legacy=invoices.Where(i=>Str(i["clientId"])==cid&&Str(i["currency"])==currency&&Str(i["source"])=="Saldo registrado").ToList();
            var raw=currency=="CRC"?Field(contact,"saldoCliente"):Field(contact,"saldoClienteUSD");
            long? explicitOpening=raw!=""&&Numeric(raw)?Cents(raw):null;
            var opening=explicitOpening??legacy.Sum(i=>SafeInt(i["opening"])??0);
            var paid=active.Where(r=>Str(r["clientId"])==cid&&Str(r["currency"])==currency).Sum(r=>SafeInt(r["amount"])??0);
            var internalTotal=documents.Where(b=>Str(b["header"]!["clientId"])==cid&&Currency(b["header"]!["moneda"])==currency).Sum(b=>(SafeInt(b["gross"])??0)-(SafeInt(b["discount"])??0));
            balances.Add(new JsonObject{["clientId"]=cid,["currency"]=currency,["openingKnown"]=explicitOpening is not null||legacy.Count>0,
                ["opening"]=opening,["documents"]=internalTotal,["notes"]=notes.GetValueOrDefault((cid,currency)),["paid"]=paid,["balance"]=opening+internalTotal+notes.GetValueOrDefault((cid,currency))-paid});
        }
        return new Context(clients,invoices,receipts,balances);
    }

    static string Validate(JsonObject? d)
    {
        const string bad="Revise el cliente, la fecha, la moneda, el monto y las facturas.";
        if(d is null||!IsStr(d["clientId"],200,out var client)||client.Length==0||!IsStr(d["warehouse"],200,out var warehouse)||warehouse.Length==0||
           !IsStr(d["date"],10,out var date)||!ValidDate(date)||!IsStr(d["currency"],3,out var currency)||currency is not ("CRC" or "USD"))return bad;
        if(d["rate"] is not JsonNode rate||rate.GetValueKind()!=JsonValueKind.Number||!(rate.GetValue<double>()>0))return bad;
        if(!IsStr(d["kind"],20,out var kind)||kind is not ("Abono" or "Adelanto")||!IsStr(d["method"],20,out var method)||!Methods.Contains(method))return bad;
        var amount=SafeInt(d["amount"]);
        if(amount is null||amount<=0||amount>1000000000000)return bad;
        if(!IsStr(d["reference"],300,out _)||!IsStr(d["comment"],4000,out _)||!IsStr(d["email"],254,out var email)||!IsStr(d["collector"],200,out _))return bad;
        if(d["allocations"] is not JsonArray allocations||allocations.Count>200)return bad;
        var invoices=new HashSet<string>();long total=0;
        foreach(var item in allocations)
        {
            if(item is not JsonObject a||!IsStr(a["invoice"],450,out var invoice)||SafeInt(a["amount"]) is not long part||part<=0||!invoices.Add(invoice))return bad;
            total+=part;
        }
        if(kind=="Abono"&&total!=amount)return "El monto del abono debe coincidir con el total aplicado a las facturas.";
        if(kind=="Adelanto"&&allocations.Count>0)return "Un adelanto se registra a favor del cliente, sin aplicar a facturas.";
        if(email.Length>0&&!EmailPattern().IsMatch(email))return "Revise el correo del cliente.";
        return "";
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/cxc-receipts").RequireAuthorization();
        group.MapGet("",async Task<IResult> (string? exclude,string? history,HttpContext context,CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                if(history is not null)
                {
                    var list=new List<JsonObject>();
                    await using var cmd=new SqlCommand("SELECT Version,Payload FROM dbo.POS365_CxcReceiptHistory WHERE Id=@id ORDER BY Version",db);
                    cmd.Parameters.Add("@id",SqlDbType.VarChar,9).Value=history.Length<=9?history:"";
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct)){var o=JsonNode.Parse(rd.GetString(1))!.AsObject();o["version"]=rd.GetInt32(0);list.Add(o);}
                    return Results.Ok(new {history=list});
                }
                var c=await Load(db,null,exclude??"",ct);
                var last=c.Receipts.Select(r=>int.TryParse(Str(r["id"]).AsSpan(2),out var n)?n:0).DefaultIfEmpty(0).Max();
                return Results.Ok(new {clients=c.Clients,invoices=c.Invoices,balances=c.Balances,records=c.Receipts,
                    user=context.User.Identity?.Name??"",nextNumber="R-"+(last+1).ToString("D7")});
            }catch(SqlException ex){app.Logger.LogWarning("CXC GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar los saldos CXC. Inicialice el esquema 26."},statusCode:503);}
        });
        // Receipt entries for the commercial ledger (the original adds them to the notes ledger).
        group.MapGet("/ledger",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var entries=await CommercialNotesApi.LedgerEntries(db,ct);
                // Facturación interna on credit: invoices raise the balance and returns lower it.
                foreach(var bill in (await InternalDocumentsApi.Records(db,null,ct)).OfType<JsonObject>())
                {
                    if(SafeInt(bill["inventoryPostingVersion"])!=1||bill["header"] is not JsonObject h||Str(h["credito"])!="Crédito")continue;
                    var amount=(SafeInt(bill["gross"])??0)-(SafeInt(bill["discount"])??0);
                    entries.Add(new {note=Str(bill["number"]),account="CXC",party=Str(h["clientId"]),partyName=Str(h["clienteNombre"]),currency=Str(h["moneda"])=="Dólar"?"USD":"CRC",
                        reference=Str(bill["number"]),amount,originalAmount=amount,state="Activa",source=Str(bill["documentKind"])=="return"?"Devolución interna":"Factura interna",
                        date=Str(h["fecha"]),user=Str(bill["user"])});
                }
                await using var cmd=new SqlCommand("SELECT Id,Version,Payload FROM dbo.POS365_CxcReceipt ORDER BY Seq DESC",db);
                await using var rd=await cmd.ExecuteReaderAsync(ct);
                while(await rd.ReadAsync(ct))
                {
                    var r=Row(rd.GetString(0),rd.GetInt32(1),rd.GetString(2));var amount=SafeInt(r["amount"])??0;var state=Str(r["state"]);
                    entries.Add(new {note=Str(r["id"]),account="CXC",party=Str(r["clientId"]),partyName=Str(r["clientName"]),currency=Str(r["currency"]),
                        reference=Truthy(r["reference"])?Str(r["reference"]):Str(r["id"]),amount=state=="Anulado"?0:-amount,originalAmount=-amount,state,
                        source="Recibo CXC",date=Str(r["date"]),user=Str(r["user"])});
                }
                return Results.Ok(new {entries});
            }catch(SqlException ex){app.Logger.LogWarning("CXC ledger SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar los movimientos CXC y CXP. Inicialice el esquema 26."},statusCode:503);}
        });
        group.MapPost("",async Task<IResult> (JsonElement raw,HttpContext context,CancellationToken ct)=>{
            if(raw.ValueKind!=JsonValueKind.Object||raw.GetRawText().Length>1000000)return Results.BadRequest(new {error="Operación de recibo inválida."});
            var body=JsonNode.Parse(raw.GetRawText())!.AsObject();
            var operation=Str(body["operation"]);var action=Str(body["action"]);
            if(!OperationPattern().IsMatch(operation)||action is not ("inclusion" or "modificacion" or "exclusion"))
                return Results.BadRequest(new {error="Operación de recibo inválida."});
            var encoded=body.ToJsonString();var user=context.User.Identity?.Name??"";
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                await using(var gate=new SqlCommand("DECLARE @r int;EXEC @r=sys.sp_getapplock @Resource=N'POS365.Cxc',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;SELECT @r;",db,tx))
                    if(Convert.ToInt32(await gate.ExecuteScalarAsync(ct))<0)
                        return Results.Json(new {error="CXC está ocupado. Reintente con los mismos datos; no cree otro recibo."},statusCode:503);
                await using(var seen=new SqlCommand("SELECT Author,Request,Response FROM dbo.POS365_CxcReceiptOperation WHERE OperationId=@op",db,tx))
                {
                    seen.Parameters.Add("@op",SqlDbType.VarChar,36).Value=operation;
                    await using var rd=await seen.ExecuteReaderAsync(ct);
                    if(await rd.ReadAsync(ct))
                        return rd.GetString(0)==user&&rd.GetString(1)==encoded
                            ?Results.Content(rd.GetString(2),"application/json")
                            :Results.Conflict(new {error="Este intento ya corresponde a otro recibo. Consulte antes de repetir."});
                }
                JsonObject? previous=null;
                if(action!="inclusion")
                    await using(var old=new SqlCommand("SELECT Id,Version,Payload FROM dbo.POS365_CxcReceipt WHERE Id=@id",db,tx))
                    {
                        var id=Str(body["id"]);
                        old.Parameters.Add("@id",SqlDbType.VarChar,9).Value=id.Length<=9?id:"";
                        await using var rd=await old.ExecuteReaderAsync(ct);
                        if(await rd.ReadAsync(ct))previous=Row(rd.GetString(0),rd.GetInt32(1),rd.GetString(2));
                    }
                if(action!="inclusion"&&(previous is null||SafeInt(previous["version"])!=SafeInt(body["version"])||Str(previous["state"])!="Activa"))
                    return Results.Conflict(new {error="El recibo cambió o ya está anulado. Vuelva a consultarlo."});
                var source=action=="exclusion"?previous:body["receipt"] as JsonObject;
                var error=Validate(source);
                if(error.Length>0)return Results.BadRequest(new {error});
                if(previous is not null&&(Str(previous["clientId"])!=Str(source!["clientId"])||Str(previous["currency"])!=Str(source["currency"])))
                    return Results.BadRequest(new {error="Para cambiar cliente o moneda, anule el recibo y registre uno nuevo."});
                var c=await Load(db,tx,previous is null?"":Str(previous["id"]),ct);
                var clientId=Str(source!["clientId"]);var currency=Str(source["currency"]);
                var client=c.Clients.FirstOrDefault(x=>Str(x["id"])==clientId);
                if(action!="exclusion"&&client is null)return Results.Conflict(new {error="El cliente no existe o está inactivo."});
                var allocations=new JsonArray();
                if(action!="exclusion")
                    foreach(var item in ((JsonArray)source["allocations"]!).OfType<JsonObject>())
                    {
                        var amount=SafeInt(item["amount"])!.Value;
                        var bill=c.Invoices.FirstOrDefault(b=>Str(b["id"])==Str(item["invoice"])&&Str(b["clientId"])==clientId&&Str(b["currency"])==currency);
                        var balance=bill is null?0:SafeInt(bill["balance"])!.Value;
                        if(bill is null||amount>balance)
                            return Results.Conflict(new {error="Una factura cambió de saldo o no corresponde al cliente y moneda. Vuelva a revisar Facturas."});
                        allocations.Add(new JsonObject{["invoice"]=Str(bill["id"]),["number"]=Str(bill["number"]),["amount"]=amount,
                            ["original"]=SafeInt(bill["original"]),["balanceBefore"]=balance,["balanceAfter"]=balance-amount});
                    }
                var now=DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
                var d=new JsonObject();
                foreach(var key in new[]{"clientId","currency","warehouse","date","rate","kind","method","amount","reference","comment","email","collector"})
                    d[key]=source[key]?.DeepClone();
                d["allocations"]=action=="exclusion"?previous!["allocations"]?.DeepClone():allocations;
                d["clientName"]=client is not null?Str(client["name"]):Str(previous!["clientName"]);
                d["identification"]=client is not null&&Truthy(client["cedula"])?Str(client["cedula"]):Str(previous?["identification"]);
                d["state"]=action=="exclusion"?"Anulado":"Activa";
                d["createdAt"]=previous is not null?Str(previous["createdAt"]):now;
                d["createdBy"]=previous is not null?Str(previous["createdBy"]):user;
                d["updatedAt"]=now;d["user"]=user;d["userId"]=user;d["action"]=action;
                var payload=d.ToJsonString();string receiptId;int version;
                if(previous is null)
                {
                    await using var insert=new SqlCommand("""
                        DECLARE @seq int=(SELECT COALESCE(MAX(Seq),0)+1 FROM dbo.POS365_CxcReceipt);
                        IF @seq>9999999 THROW 51010,'Serie agotada',1;
                        INSERT dbo.POS365_CxcReceipt(Seq,Id,Version,Payload,LastOperation)
                        VALUES(@seq,'R-'+RIGHT('0000000'+CAST(@seq AS varchar(7)),7),1,@payload,@op);
                        SELECT 'R-'+RIGHT('0000000'+CAST(@seq AS varchar(7)),7);
                        """,db,tx);
                    insert.Parameters.Add("@payload",SqlDbType.NVarChar,-1).Value=payload;
                    insert.Parameters.Add("@op",SqlDbType.VarChar,36).Value=operation;
                    receiptId=(string)(await insert.ExecuteScalarAsync(ct))!;version=1;
                }
                else
                {
                    receiptId=Str(previous["id"]);version=(int)SafeInt(previous["version"])!.Value+1;
                    await using var update=new SqlCommand("UPDATE dbo.POS365_CxcReceipt SET Version=@version,Payload=@payload,LastOperation=@op WHERE Id=@id AND Version=@version-1",db,tx);
                    update.Parameters.Add("@version",SqlDbType.Int).Value=version;
                    update.Parameters.Add("@payload",SqlDbType.NVarChar,-1).Value=payload;
                    update.Parameters.Add("@op",SqlDbType.VarChar,36).Value=operation;
                    update.Parameters.Add("@id",SqlDbType.VarChar,9).Value=receiptId;
                    if(await update.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new {error="El recibo cambió o ya está anulado. Vuelva a consultarlo."});
                }
                var record=JsonNode.Parse(payload)!.AsObject();record["id"]=receiptId;record["number"]=receiptId;record["version"]=version;
                var response=new JsonObject{["ok"]=true,["record"]=record}.ToJsonString();
                await using(var save=new SqlCommand("""
                    INSERT dbo.POS365_CxcReceiptHistory(Id,Version,Payload) VALUES(@id,@version,@payload);
                    INSERT dbo.POS365_CxcReceiptOperation(OperationId,Author,Request,Response) VALUES(@op,@user,@request,@response);
                    """,db,tx))
                {
                    save.Parameters.Add("@id",SqlDbType.VarChar,9).Value=receiptId;save.Parameters.Add("@version",SqlDbType.Int).Value=version;
                    save.Parameters.Add("@payload",SqlDbType.NVarChar,-1).Value=payload;save.Parameters.Add("@op",SqlDbType.VarChar,36).Value=operation;
                    save.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=user;save.Parameters.Add("@request",SqlDbType.NVarChar,-1).Value=encoded;
                    save.Parameters.Add("@response",SqlDbType.NVarChar,-1).Value=response;
                    await save.ExecuteNonQueryAsync(ct);
                }
                // Envío por WhatsApp (schema 31): the receipt copy is queued with it.
                await WhatsappApi.TryEnqueue(app.Logger,db,tx,"cxc-receipt",receiptId,version.ToString(CultureInfo.InvariantCulture),record,clientId,Str(record["identification"]),Str(record["clientName"]),user,ct);
                await tx.CommitAsync(ct);
                return Results.Content(response,"application/json");
            }catch(SqlException ex){app.Logger.LogWarning("CXC POST SQL {Number}",ex.Number);return Results.Json(new {error="No se confirmó el recibo. Reintente con los mismos datos; no cree otro recibo."},statusCode:503);}
        });
    }
}
