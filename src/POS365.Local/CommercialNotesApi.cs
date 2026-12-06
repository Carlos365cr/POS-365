using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using static CxcApi;

// Notas Comercial Internos in SQL Server (schema 26), a port of the original manageCommercialNotes.
// GET ?catalog=1 gives the clients and suppliers (Contactos, plus the suppliers of the SQL purchases) and
// the invoices a note can point to (SQL purchases for suppliers, balances recorded in Contactos for
// clients); ?designs=1 the print designs; ?history=1&after= and ?after= page the history and the notes.
// POST includes, modifies or annuls a note, or saves a print design. Every write runs under one lock and
// is idempotent by its operation id: repeating the same request returns the first answer. Amounts are
// integer cents; a credit note is negative, a debit note positive, an annulled note moves 0.
internal static partial class CommercialNotesApi
{
    [GeneratedRegex("^[a-f0-9-]{36}$",RegexOptions.IgnoreCase)] private static partial Regex OperationPattern();
    static readonly string[] Keys=["type","noteType","party","currency","warehouse","reference","reason","comment","date","term","rate","subtotal","tax","other","invoice","fmg"];
    sealed record Catalog(Dictionary<string,List<(string Id,string Name)>> Parties,List<JsonObject> Invoices);

    static bool IsSupplier(JsonObject c)
    {
        if(c["active"] is JsonNode a&&a.GetValueKind()==JsonValueKind.False)return false;
        if(Truthy(c["deleted"]))return false;
        var node=FieldNode(c,"esProveedor",2);
        return Truthy(c["supplier"])||Truthy(node is null||node.GetValueKind()==JsonValueKind.Null?FieldNode(c,"esProveedor",1):node);
    }
    static string Now()=>DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
    static JsonObject Record(string id,int version,string payload)
    {
        var o=JsonNode.Parse(payload)!.AsObject();o["id"]=id;o["version"]=version;return o;
    }

    static async Task<Catalog> LoadCatalog(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var parties=new Dictionary<string,List<(string,string)>>{["cliente"]=[],["proveedor"]=[]};
        var invoices=new List<JsonObject>();
        await using(var cmd=new SqlCommand("SELECT RecordJson FROM dbo.POS365_Contact ORDER BY Code",db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
            {
                if(JsonNode.Parse(rd.GetString(0)) is not JsonObject c)continue;
                var id=Str(c["id"]);if(id.Length==0)continue;
                var name=Truthy(c["name"])?Str(c["name"]):Truthy(c["code"])?Str(c["code"]):id;
                if(IsClient(c))
                {
                    parties["cliente"].Add((id,name));
                    // Balances recorded in Contactos, the same invoices CXC collects.
                    if(c["pendingInvoices"] is JsonArray pending)
                    {
                        var seen=new HashSet<string>();
                        foreach(var item in pending.OfType<JsonObject>())
                        {
                            var key=Or(item["id"],item["account"]);var original=SafeInt(item["original"]);var balance=SafeInt(item["balance"]);
                            if(key.Length==0||!seen.Add(key)||original is null||balance is null||balance<0)continue;
                            invoices.Add(new JsonObject{["id"]="legacy:"+id+":"+key,["number"]=Truthy(item["account"])?Str(item["account"]):key,["party"]=id,["type"]="cliente",
                                ["currency"]=Currency(item["currency"]),["date"]=Or(item["date"],null),["total"]=original,["source"]="Saldo registrado"});
                        }
                    }
                }
                if(IsSupplier(c))parties["proveedor"].Add((id,name));
            }
        // Suppliers of the SQL purchases that are not in Contactos (registered from XML).
        await using(var cmd=new SqlCommand("SELECT SupplierId,SupplierName FROM dbo.POS365_PurchaseSupplier ORDER BY SupplierName",db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
            {
                var id=rd.GetString(0);
                if(id.Length>0&&!parties["proveedor"].Any(p=>p.Item1==id))parties["proveedor"].Add((id,rd.GetString(1).Length>0?rd.GetString(1):id));
            }
        await using(var cmd=new SqlCommand("""
            SELECT CONVERT(varchar(36),PurchaseId),SupplierId,Reference,Currency,CONVERT(char(10),CONVERT(date,IssuedAt),23),CONVERT(bigint,ROUND(Total*100,0))
            FROM dbo.POS365_Purchase WHERE SupplierId<>N'' AND Status='active' ORDER BY IssuedAt,PurchaseId
            """,db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
            {
                var id=rd.GetString(0).ToLowerInvariant();var reference=rd.GetString(2);
                invoices.Add(new JsonObject{["id"]="purchase:"+id,["number"]=reference.Length>0?reference:id,["party"]=rd.GetString(1),["type"]="proveedor",
                    ["currency"]=rd.GetString(3).Trim()=="USD"?"USD":"CRC",["date"]=rd.GetString(4),["total"]=rd.GetInt64(5),["source"]="Compras"});
            }
        // Facturación interna (schema 41): the invoices of each client, as 1.97 lists them for a note.
        foreach(var bill in (await InternalDocumentsApi.Records(db,tx,ct)).OfType<JsonObject>())
        {
            if(Str(bill["documentKind"])=="return"||bill["header"] is not JsonObject h||!Truthy(h["clientId"]))continue;
            var date=Or(h["fecha"],h["date"]);if(date.Length>10)date=date[..10];
            invoices.Add(new JsonObject{["id"]="internal:"+Str(bill["number"]),["number"]=Str(bill["number"]),["party"]=Str(h["clientId"]),["type"]="cliente",
                ["currency"]=Currency(Truthy(h["moneda"])?h["moneda"]:h["currency"]),["date"]=date,["total"]=(SafeInt(bill["gross"])??0)-(SafeInt(bill["discount"])??0),["source"]="Facturación interna"});
        }
        return new Catalog(parties,invoices);
    }

    static string Validate(JsonObject? d)
    {
        const string bad="Revise los campos, las fechas, los importes y el tipo de nota.";
        if(d is null)return bad;
        if(!IsStr(d["type"],20,out var type)||type is not ("cliente" or "proveedor")||!IsStr(d["noteType"],20,out var noteType)||noteType is not ("credito" or "debito"))return bad;
        if(!IsStr(d["party"],200,out var party)||party.Length==0||!IsStr(d["currency"],3,out var currency)||currency is not ("CRC" or "USD"))return bad;
        if(!IsStr(d["warehouse"],200,out var warehouse)||warehouse.Length==0||!IsStr(d["reference"],300,out _)||!IsStr(d["reason"],200,out var reason)||reason.Length==0||!IsStr(d["comment"],4000,out _))return bad;
        if(!IsStr(d["date"],10,out var date)||!ValidDate(date))return bad;
        if(SafeInt(d["term"]) is not long term||term is not (10 or 15 or 30 or 45 or 60))return bad;
        if(d["rate"] is not JsonNode rate||rate.GetValueKind()!=JsonValueKind.Number||!(rate.GetValue<double>()>0)||!double.IsFinite(rate.GetValue<double>()))return bad;
        var amounts=new[]{SafeInt(d["subtotal"]),SafeInt(d["tax"]),SafeInt(d["other"])};
        if(amounts.Any(v=>v is null||Math.Abs(v.Value)>1000000000000))return bad;
        if(amounts.Any(v=>noteType=="credito"?v>0:v<0))return bad;
        var invoice=d["invoice"];
        if(invoice is not null&&invoice.GetValueKind()!=JsonValueKind.Null&&!IsStr(invoice,200,out _))return bad;
        // "Aplicado en FMG": the note is listed in FMG › Servicios.
        if(d["fmg"] is JsonNode fmg&&fmg.GetValueKind() is not (JsonValueKind.Null or JsonValueKind.True or JsonValueKind.False))return bad;
        return "";
    }

    static string ValidateDesign(JsonObject body)
    {
        const string bad="Diseño de carta inválido.";
        if(!IsStr(body["kind"],10,out var kind)||kind is not ("cliente" or "proveedor")||SafeInt(body["version"]) is null)return bad;
        if(body["fields"] is not JsonArray fields||fields.Count!=26)return bad;
        var keys=new HashSet<string>();
        foreach(var item in fields)
        {
            if(item is not JsonObject f||!IsStr(f["key"],100,out var key)||!keys.Add(key))return bad;
            double? Num(string k)=>f[k] is JsonNode n&&n.GetValueKind()==JsonValueKind.Number&&double.IsFinite(n.GetValue<double>())?n.GetValue<double>():null;
            if(Num("x") is not double x||Num("y") is not double y||Num("w") is not double w||Num("size") is not double size)return bad;
            if(x<0||y<0||x+w>215.9||y>279.4||w<1||size<7||size>32)return bad;
            if(Str(f["font"]) is not ("helvetica" or "times" or "courier")||Str(f["align"]) is not ("left" or "center" or "right"))return bad;
            foreach(var k in new[]{"visible","bold","italic"})
                if(f[k] is not JsonNode b||b.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))return bad;
        }
        return "";
    }

    static SqlCommand Cmd(SqlConnection db,SqlTransaction? tx,string sql,params (string Name,SqlDbType Type,int Size,object? Value)[] ps)
    {
        var cmd=new SqlCommand(sql,db,tx);
        foreach(var p in ps)cmd.Parameters.Add(p.Name,p.Type,p.Size).Value=p.Value??DBNull.Value;
        return cmd;
    }
    static IResult Unavailable(WebApplication app,string where,SqlException ex)
    {
        app.Logger.LogWarning("Commercial notes {Where} SQL {Number}",where,ex.Number);
        return Results.Json(new {error="No se confirmó la operación de Notas comerciales en SQL. Puede reintentar con los mismos datos. Inicialice el esquema 26."},statusCode:503);
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/commercial-notes").RequireAuthorization();
        group.MapGet("",async Task<IResult> (string? catalog,string? designs,string? history,string? after,HttpContext context,CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                if(catalog=="1")
                {
                    var c=await LoadCatalog(db,null,ct);
                    return Results.Ok(new {parties=c.Parties.ToDictionary(p=>p.Key,p=>p.Value.Select(x=>new[]{x.Id,x.Name}).ToList()),invoices=c.Invoices,user=context.User.Identity?.Name??""});
                }
                if(designs=="1")
                {
                    var list=new List<object>();
                    await using var cmd=Cmd(db,null,"SELECT Kind,Version,Payload,Author FROM dbo.POS365_CommercialNoteDesign ORDER BY Kind");
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))list.Add(new {kind=rd.GetString(0),version=rd.GetInt32(1),payload=rd.GetString(2),author=rd.GetString(3)});
                    return Results.Ok(new {designs=list});
                }
                if(history=="1")
                {
                    var rows=new List<(long Cursor,string Note,int Version,string Payload)>();
                    await using var cmd=Cmd(db,null,"SELECT TOP(201) HistoryId,Note,Version,Payload FROM dbo.POS365_CommercialNoteHistory WHERE HistoryId>@after ORDER BY HistoryId",
                        ("@after",SqlDbType.BigInt,0,long.TryParse(after,out var a)&&a>0?a:0L));
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))rows.Add((rd.GetInt64(0),rd.GetString(1),rd.GetInt32(2),rd.GetString(3)));
                    var page=rows.Take(200).Select(r=>new {cursor=r.Cursor,note=r.Note,version=r.Version,payload=r.Payload}).ToList();
                    return Results.Ok(new {history=page,next=rows.Count>200?rows[199].Cursor.ToString(CultureInfo.InvariantCulture):null});
                }
                {
                    var rows=new List<JsonObject>();
                    await using var cmd=Cmd(db,null,"SELECT TOP(201) Id,Version,Payload FROM dbo.POS365_CommercialNote WHERE Id>@after ORDER BY Id",
                        ("@after",SqlDbType.VarChar,20,(after??"").Length<=20?after??"":""));
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))rows.Add(Record(rd.GetString(0),rd.GetInt32(1),rd.GetString(2)));
                    var records=rows.Take(200).ToList();
                    return Results.Ok(new {records,next=rows.Count>200?Str(records[^1]["id"]):null});
                }
            }catch(SqlException ex){return Unavailable(app,"GET",ex);}
        });

        group.MapPost("",async Task<IResult> (JsonElement raw,HttpContext context,CancellationToken ct)=>{
            var request=raw.GetRawText();
            if(raw.ValueKind!=JsonValueKind.Object||request.Length>200000)return Results.BadRequest(new {error="Intento de guardado inválido."});
            var body=JsonNode.Parse(request)!.AsObject();
            var operation=Str(body["operation"]);var action=Str(body["action"]);
            if(!OperationPattern().IsMatch(operation))return Results.BadRequest(new {error="Intento de guardado inválido."});
            operation=operation.ToLowerInvariant();
            var user=context.User.Identity?.Name??"";var userId=context.User.FindFirstValue(ClaimTypes.NameIdentifier)??user;
            if(user.Length==0)return Results.Forbid();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
                await using(var lk=Cmd(db,tx,"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.CommercialNotes',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000; SELECT @r;"))
                    if(Convert.ToInt32(await lk.ExecuteScalarAsync(ct))<0)return Results.Json(new {error="Otra nota se está guardando. Reintente con los mismos datos."},statusCode:503);
                // The same operation repeated (a lost answer) returns the first answer.
                await using(var seen=Cmd(db,tx,"SELECT Author,Request,Response FROM dbo.POS365_CommercialNoteOperation WHERE Id=@id",("@id",SqlDbType.Char,36,operation)))
                await using(var rd=await seen.ExecuteReaderAsync(ct))
                    if(await rd.ReadAsync(ct))
                        return rd.GetString(0)==user&&rd.GetString(1)==request?Results.Text(rd.GetString(2),"application/json"):Results.Json(new {error="El intento de guardado corresponde a otros datos."},statusCode:409);

                async Task<IResult> Finish(string response)
                {
                    await using(var op=Cmd(db,tx,"INSERT dbo.POS365_CommercialNoteOperation(Id,Author,Request,Response,CreatedAt) VALUES(@id,@author,@request,@response,SYSUTCDATETIME())",
                        ("@id",SqlDbType.Char,36,operation),("@author",SqlDbType.NVarChar,256,user),("@request",SqlDbType.NVarChar,-1,request),("@response",SqlDbType.NVarChar,-1,response)))
                        await op.ExecuteNonQueryAsync(ct);
                    await tx.CommitAsync(ct);
                    return Results.Text(response,"application/json");
                }

                if(action=="design")
                {
                    var error=ValidateDesign(body);if(error.Length>0)return Results.BadRequest(new {error});
                    var kind=Str(body["kind"]);var designVersion=SafeInt(body["version"])!.Value;
                    int? current=null;
                    await using(var read=Cmd(db,tx,"SELECT Version FROM dbo.POS365_CommercialNoteDesign WITH(UPDLOCK,HOLDLOCK) WHERE Kind=@kind",("@kind",SqlDbType.VarChar,10,kind)))
                        if(await read.ExecuteScalarAsync(ct) is int v)current=v;
                    if((current??0)!=designVersion)return Results.Json(new {error="El diseño cambió en otra sesión. Vuelva a abrir Diseños."},statusCode:409);
                    var fieldsJson=body["fields"]!.ToJsonString();
                    await using(var write=Cmd(db,tx,current is null
                        ?"INSERT dbo.POS365_CommercialNoteDesign(Kind,Version,Payload,Author) VALUES(@kind,1,@payload,@author)"
                        :"UPDATE dbo.POS365_CommercialNoteDesign SET Version=Version+1,Payload=@payload,Author=@author WHERE Kind=@kind",
                        ("@kind",SqlDbType.VarChar,10,kind),("@payload",SqlDbType.NVarChar,-1,fieldsJson),("@author",SqlDbType.NVarChar,256,user)))
                        await write.ExecuteNonQueryAsync(ct);
                    return await Finish(new JsonObject{["ok"]=true,["version"]=designVersion+1}.ToJsonString());
                }
                if(action is not ("inclusion" or "modificacion" or "exclusion"))return Results.BadRequest(new {error="Operación inválida."});

                JsonObject? previous=null;int oldVersion=0;string oldId="";
                if(Truthy(body["id"]))
                {
                    await using var read=Cmd(db,tx,"SELECT Id,Version,Payload FROM dbo.POS365_CommercialNote WITH(UPDLOCK,HOLDLOCK) WHERE Id=@id",("@id",SqlDbType.VarChar,20,Str(body["id"]).Length<=20?Str(body["id"]):""));
                    await using var rd=await read.ExecuteReaderAsync(ct);
                    if(await rd.ReadAsync(ct)){oldId=rd.GetString(0);oldVersion=rd.GetInt32(1);previous=Record(oldId,oldVersion,rd.GetString(2));}
                }
                if(action!="inclusion"&&(previous is null||SafeInt(body["version"])!=oldVersion||Str(previous["state"])!="Activa"))
                    return Results.Json(new {error="La nota cambió o ya está anulada. Vuelva a consultarla."},statusCode:409);
                var source=action=="exclusion"?previous:body["note"] as JsonObject;
                var invalid=Validate(source);if(invalid.Length>0)return Results.BadRequest(new {error=invalid});
                if(previous is not null&&new[]{"type","noteType","party","currency"}.Any(k=>Str(source![k])!=Str(previous[k])))
                    return Results.BadRequest(new {error="No se puede cambiar destinatario, moneda o tipo de una nota procesada. Anúlela y cree otra."});
                var catalog=await LoadCatalog(db,tx,ct);
                var type=Str(source!["type"]);var party=Str(source["party"]);var currency=Str(source["currency"]);
                var invoice=source["invoice"] is JsonNode i&&i.GetValueKind()==JsonValueKind.String&&i.GetValue<string>().Length>0?i.GetValue<string>():null;
                if(action!="exclusion"&&!catalog.Parties[type].Any(p=>p.Id==party))
                    return Results.Json(new {error="El cliente o proveedor no existe o está inactivo."},statusCode:409);
                if(action!="exclusion"&&invoice is not null&&!catalog.Invoices.Any(b=>Str(b["id"])==invoice&&Str(b["party"])==party&&Str(b["type"])==type&&Str(b["currency"])==currency))
                    return Results.Json(new {error="La factura no pertenece al destinatario o a la moneda elegida."},statusCode:409);

                var d=new JsonObject();
                foreach(var k in Keys)d[k]=source[k] is JsonNode n&&n.GetValueKind()!=JsonValueKind.Null?n.DeepClone():null;
                var now=Now();var state=action=="exclusion"?"Anulado":"Activa";
                d["invoiceNumber"]=d["invoice"] is null?"":catalog.Invoices.FirstOrDefault(b=>Str(b["id"])==Str(d["invoice"])) is JsonObject found?Str(found["number"])
                    :previous is not null&&Str(previous["invoice"])==Str(d["invoice"])?Str(previous["invoiceNumber"]):"";
                d["state"]=state;d["user"]=user;d["userId"]=userId;
                d["createdBy"]=previous is not null&&Truthy(previous["createdBy"])?Str(previous["createdBy"]):user;
                d["createdAt"]=previous is not null&&Truthy(previous["createdAt"])?Str(previous["createdAt"]):now;
                d["processedAt"]=now;d["operation"]=action;
                d["partyName"]=catalog.Parties[type].FirstOrDefault(p=>p.Id==party).Name is string name&&name.Length>0?name
                    :previous is not null&&Truthy(previous["partyName"])?Str(previous["partyName"]):party;
                var noteType=Str(d["noteType"]);var series=(noteType=="credito"?"NC":"ND")+"-"+(type=="cliente"?"C":"P");
                var amount=SafeInt(d["subtotal"])!.Value+SafeInt(d["tax"])!.Value+SafeInt(d["other"])!.Value;
                var data=d.ToJsonString();
                string id;int version;
                if(action=="inclusion")
                {
                    long seq;
                    await using(var next=Cmd(db,tx,"SELECT ISNULL(MAX(Seq),0)+1 FROM dbo.POS365_CommercialNote WITH(UPDLOCK,HOLDLOCK) WHERE Series=@series",("@series",SqlDbType.Char,4,series)))
                        seq=Convert.ToInt64(await next.ExecuteScalarAsync(ct));
                    if(seq>9999999999)return Results.Json(new {error="Se agotó el consecutivo de esta serie de notas."},statusCode:409);
                    id=series+"-"+seq.ToString("D10",CultureInfo.InvariantCulture);version=1;
                    await using var ins=Cmd(db,tx,"INSERT dbo.POS365_CommercialNote(Id,Series,Seq,Version,Payload,LastOperation) VALUES(@id,@series,@seq,1,@payload,@op)",
                        ("@id",SqlDbType.VarChar,20,id),("@series",SqlDbType.Char,4,series),("@seq",SqlDbType.BigInt,0,seq),("@payload",SqlDbType.NVarChar,-1,data),("@op",SqlDbType.Char,36,operation));
                    await ins.ExecuteNonQueryAsync(ct);
                }
                else
                {
                    id=oldId;version=oldVersion+1;
                    await using var upd=Cmd(db,tx,"UPDATE dbo.POS365_CommercialNote SET Version=Version+1,Payload=@payload,LastOperation=@op WHERE Id=@id AND Version=@version",
                        ("@id",SqlDbType.VarChar,20,id),("@version",SqlDbType.Int,0,oldVersion),("@payload",SqlDbType.NVarChar,-1,data),("@op",SqlDbType.Char,36,operation));
                    if(await upd.ExecuteNonQueryAsync(ct)!=1)return Results.Json(new {error="La nota cambió en otra sesión. Vuelva a consultarla."},statusCode:409);
                }
                await using(var ledger=Cmd(db,tx,"""
                    UPDATE dbo.POS365_CommercialNoteLedger SET Account=@account,Party=@party,Currency=@currency,Invoice=@invoice,Amount=@amount,Version=@version WHERE Note=@id;
                    IF @@ROWCOUNT=0 INSERT dbo.POS365_CommercialNoteLedger(Note,Account,Party,Currency,Invoice,Amount,Version) VALUES(@id,@account,@party,@currency,@invoice,@amount,@version);
                    INSERT dbo.POS365_CommercialNoteHistory(Note,Version,Payload) VALUES(@id,@version,@payload);
                    """,("@id",SqlDbType.VarChar,20,id),("@account",SqlDbType.Char,3,type=="cliente"?"CXC":"CXP"),("@party",SqlDbType.NVarChar,200,party),("@currency",SqlDbType.Char,3,currency),
                    ("@invoice",SqlDbType.NVarChar,200,invoice),("@amount",SqlDbType.BigInt,0,state=="Anulado"?0L:amount),("@version",SqlDbType.Int,0,version),("@payload",SqlDbType.NVarChar,-1,data)))
                    await ledger.ExecuteNonQueryAsync(ct);
                // Envío por WhatsApp (schema 31): the note copy is queued with it.
                await WhatsappApi.TryEnqueue(app.Logger,db,tx,"note-"+(type=="cliente"?"client":"supplier")+"-"+(noteType=="credito"?"credit":"debit"),id,version.ToString(CultureInfo.InvariantCulture),
                    Record(id,version,data),party,"",Str(d["partyName"]),user,ct);
                return await Finish(new JsonObject{["ok"]=true,["record"]=Record(id,version,data)}.ToJsonString());
            }catch(SqlException ex){return Unavailable(app,"POST",ex);}
        });
    }

    // Note movements for the CXC and CXP ledgers (the original's ?ledger=1 entries for notes).
    internal static async Task<List<object>> LedgerEntries(SqlConnection db,CancellationToken ct)
    {
        var entries=new List<object>();
        await using var cmd=new SqlCommand("SELECT l.Note,l.Account,l.Party,l.Currency,l.Invoice,l.Amount,l.Version,n.Payload FROM dbo.POS365_CommercialNoteLedger l JOIN dbo.POS365_CommercialNote n ON n.Id=l.Note ORDER BY l.Note",db);
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        while(await rd.ReadAsync(ct))
        {
            var note=JsonNode.Parse(rd.GetString(7))!.AsObject();
            var reference=string.Join(" - ",new[]{Str(note["reference"]).Trim(),Truthy(note["invoice"])?Str(note["invoiceNumber"]):""}.Where(x=>x.Length>0));
            var original=(SafeInt(note["subtotal"])??0)+(SafeInt(note["tax"])??0)+(SafeInt(note["other"])??0);
            entries.Add(new {note=rd.GetString(0),account=rd.GetString(1),party=rd.GetString(2),currency=rd.GetString(3),invoice=rd.IsDBNull(4)?null:rd.GetString(4),
                amount=rd.GetInt64(5),version=rd.GetInt32(6),reference,partyName=Truthy(note["partyName"])?Str(note["partyName"]):rd.GetString(2),state=Str(note["state"]),originalAmount=original,
                source="Nota comercial",date=Str(note["date"]),user=Str(note["user"])});
        }
        return entries;
    }
}
