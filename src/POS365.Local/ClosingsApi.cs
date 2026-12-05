using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using static CxcApi;

// Cierre de cajas in SQL Server (schema 29), a port of the original manageClosings. GET /api/closings lists
// the SQL POS sales and returns as closing documents (day, user, warehouse, box and the closing that already
// holds them), the last 500 closings, the company name and the warehouses; ?id= returns one saved closing.
// POST saves a closing of one day and user: the documents still open for that filter must be exactly the ones
// the screen showed, the totals and expected cash are calculated here, and each document can be closed once.
// Repeating the same request returns the closing already saved.
internal static partial class ClosingsApi
{
    [GeneratedRegex("^[a-f0-9-]{36}$",RegexOptions.IgnoreCase)] private static partial Regex IdPattern();
    static readonly TimeSpan CostaRica=TimeSpan.FromHours(-6);

    static string ClosingDay(JsonObject r)
    {
        var invoice=Str(r["invoiceDate"]);
        if(Regex.IsMatch(invoice,@"^\d{4}-\d{2}-\d{2}$"))return invoice;
        return DateTimeOffset.TryParse(Str(r["date"]),CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)?d.ToOffset(CostaRica).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):"";
    }
    static string Or3(params JsonNode?[] nodes){foreach(var n in nodes)if(Truthy(n))return Str(n);return "";}

    static async Task<List<JsonObject>> Documents(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var closed=new Dictionary<string,string>();
        await using(var cmd=new SqlCommand("SELECT Kind,CONVERT(varchar(36),RecordId),CONVERT(varchar(36),ClosingId) FROM dbo.POS365_PosClosingItem",db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))closed[rd.GetString(0)+":"+rd.GetString(1).ToLowerInvariant()]=rd.GetString(2).ToLowerInvariant();
        var docs=new List<JsonObject>();
        foreach(var (kind,sql) in new[]{("sale","SELECT Payload FROM dbo.POS365_PosSale WHERE Status='completed' ORDER BY CreatedAt,InvoiceNumber"),
                                        ("return","SELECT Payload FROM dbo.POS365_PosReturn WHERE Status='recorded' ORDER BY CreatedAt,ReturnId")})
        {
            await using var cmd=new SqlCommand(sql,db,tx);
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            var seen=new HashSet<string>();
            while(await rd.ReadAsync(ct))
            {
                if(JsonNode.Parse(rd.GetString(0)) is not JsonObject r)continue;
                var id=Str(r["id"]).ToLowerInvariant();
                if(id.Length==0||!seen.Add(id))continue;
                var cashier=r["cashier"] as JsonObject;
                r["kind"]=kind;r["day"]=ClosingDay(r);
                r["userKey"]=Or3(r["user"],cashier?["id"]) is var u&&u.Length>0?u:"_unknown";
                r["userName"]=Or3(r["userName"],cashier?["name"],r["user"]) is var n&&n.Length>0?n:"Sin identificar";
                r["warehouse"]=Truthy(r["warehouse"])?Str(r["warehouse"]):"_unknown";
                r["box"]=Or3(r["box"],cashier?["box"]) is var b&&b.Length>0?b:"_unknown";
                r["closingId"]=closed.TryGetValue(kind+":"+id,out var c)?c:null;
                docs.Add(r);
            }
        }
        return docs;
    }

    // Port of closingTotals(documents).
    static JsonObject Totals(List<JsonObject> docs)
    {
        long invoices=0,returns=0,subtotal=0,discount=0,vat=0,rounding=0,sales=0,refunds=0,cash=0,card=0,sinpe=0,other=0,unknown=0,
             voucherUsed=0,voucherIssued=0,cashRefund=0,otherRefund=0,usedCount=0,issuedCount=0;
        long C(JsonNode? v)=>SafeInt(v)??0;
        long Sum(JsonObject r,string k)=>(r["lines"] as JsonArray??[]).OfType<JsonObject>().Sum(l=>C(l[k]));
        foreach(var r in docs)
        {
            if(SafeInt(r["totalCents"]) is not long total)throw new InvalidOperationException("Un documento no tiene un total válido.");
            var method=Str(r["method"]);
            if(Str(r["kind"])=="sale")
            {
                invoices++;sales+=total;subtotal+=Sum(r,"subtotalCents");vat+=Sum(r,"vatCents");discount+=Sum(r,"discountCents");rounding+=C(r["roundingCents"]);
                var voucher=C(r["voucherCents"]);voucherUsed+=voucher;if(voucher!=0)usedCount++;
                var remaining=total-voucher;
                if(method.StartsWith("Efectivo",StringComparison.Ordinal))cash+=remaining;
                else if(method.StartsWith("Tarjeta",StringComparison.Ordinal))card+=remaining;
                else if(method.StartsWith("SINPE",StringComparison.Ordinal))sinpe+=remaining;
                else if(remaining!=0)unknown+=remaining;
            }
            else
            {
                var amount=-total;returns++;refunds+=amount;
                if(method=="Efectivo")cashRefund+=amount;
                else if(method=="Nota de crédito comercial"){voucherIssued+=amount;issuedCount++;}
                else otherRefund+=amount;
            }
        }
        return new JsonObject{["invoices"]=invoices,["returns"]=returns,["subtotal"]=subtotal,["discount"]=discount,["vat"]=vat,["rounding"]=rounding,["sales"]=sales,
            ["refunds"]=refunds,["cash"]=cash,["card"]=card,["sinpe"]=sinpe,["other"]=other,["unknown"]=unknown,["voucherUsed"]=voucherUsed,["voucherIssued"]=voucherIssued,
            ["cashRefund"]=cashRefund,["otherRefund"]=otherRefund,["vouchersUsedCount"]=usedCount,["vouchersIssuedCount"]=issuedCount,
            ["netSales"]=sales-refunds,["cashNet"]=cash-cashRefund,["breakdownDifference"]=sales-subtotal-vat-rounding};
    }

    internal static async Task<string> Company(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("SELECT Json FROM dbo.POS365_AppState WHERE StateKey='companyHeader'",db,tx);
        if(await cmd.ExecuteScalarAsync(ct) is not string json)return "";
        try{var h=JsonNode.Parse(json) as JsonObject;return Or3(h?["tradeName"],h?["legalName"]);}catch(JsonException){return "";}
    }
    static long Ms(DateTime utc)=>new DateTimeOffset(DateTime.SpecifyKind(utc,DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    static async Task<JsonObject?> Saved(SqlConnection db,SqlTransaction? tx,Guid id,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("SELECT CONVERT(char(10),Day,23),UserKey,Warehouse,Box,Author,CreatedAt,Payload FROM dbo.POS365_PosClosing WHERE ClosingId=@id",db,tx);
        cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(!await rd.ReadAsync(ct))return null;
        return new JsonObject{["id"]=id.ToString(),["day"]=rd.GetString(0),["user_key"]=rd.GetString(1),["warehouse"]=rd.GetString(2),["box"]=rd.GetString(3),
            ["author"]=rd.GetString(4),["created_at"]=Ms(rd.GetDateTime(5)),["payload"]=JsonNode.Parse(rd.GetString(6))};
    }
    static IResult Unavailable(WebApplication app,string where,SqlException ex)
    {
        app.Logger.LogWarning("Closings {Where} SQL {Number}",where,ex.Number);
        return Results.Json(new {error="No se pudo consultar o confirmar el cierre. Intente de nuevo. Inicialice el esquema 29."},statusCode:503);
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/closings").RequireAuthorization();
        group.MapGet("",async Task<IResult> (string? id,CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                if(id is not null)
                {
                    var record=Guid.TryParse(id,out var g)?await Saved(db,null,g,ct):null;
                    return record is null?Results.NotFound(new {error="Cierre no encontrado."}):Results.Text(record.ToJsonString(),"application/json");
                }
                var docs=await Documents(db,null,ct);
                var history=new JsonArray();
                await using(var cmd=new SqlCommand("SELECT TOP(500) CONVERT(varchar(36),ClosingId),CONVERT(char(10),Day,23),UserKey,Warehouse,Box,Author,CreatedAt FROM dbo.POS365_PosClosing ORDER BY CreatedAt DESC",db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                        history.Add(new JsonObject{["id"]=rd.GetString(0).ToLowerInvariant(),["day"]=rd.GetString(1),["user_key"]=rd.GetString(2),["warehouse"]=rd.GetString(3),
                            ["box"]=rd.GetString(4),["author"]=rd.GetString(5),["created_at"]=Ms(rd.GetDateTime(6))});
                var warehouses=new JsonArray();
                await using(var cmd=new SqlCommand("SELECT Name FROM dbo.POS365_Warehouse WHERE IsActive=1 ORDER BY SortOrder",db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))warehouses.Add(new JsonObject{["name"]=rd.GetString(0)});
                var result=new JsonObject{["documents"]=new JsonArray(docs.Select(d=>(JsonNode)d).ToArray()),["history"]=history,["company"]=await Company(db,null,ct),["warehouses"]=warehouses};
                return Results.Text(result.ToJsonString(),"application/json");
            }catch(SqlException ex){return Unavailable(app,"GET",ex);}
        });

        group.MapPost("",async Task<IResult> (JsonElement raw,HttpContext context,CancellationToken ct)=>{
            const string bad="Revise fecha, usuario y valores del arqueo.";
            if(raw.ValueKind!=JsonValueKind.Object||raw.GetRawText().Length>2000000)return Results.BadRequest(new {error=bad});
            var body=JsonNode.Parse(raw.GetRawText())!.AsObject();
            var author=context.User.Identity?.Name??"";
            if(author.Length==0)return Results.Forbid();
            if(!IdPattern().IsMatch(Str(body["id"]))||!Guid.TryParse(Str(body["id"]),out var closingId)||!IsStr(body["day"],10,out var day)||!ValidDate(day)||
               !IsStr(body["user"],256,out var user)||user.Length==0||user=="all"||!IsStr(body["warehouse"],200,out var warehouse)||!IsStr(body["box"],20,out var box)||
               !IsStr(body["note"],1000,out _)||new[]{"fund","counted","cashIn","cashOut"}.Any(k=>SafeInt(body[k]) is not long v||v<0||v>1000000000000)||body["ids"] is not JsonArray sentIds)
                return Results.BadRequest(new {error=bad});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
                await using(var lk=new SqlCommand("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.Closings',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000; SELECT @r;",db,tx))
                    if(Convert.ToInt32(await lk.ExecuteScalarAsync(ct))<0)return Results.Json(new {error="Otro cierre se está guardando. Reintente."},statusCode:503);
                if(await Saved(db,tx,closingId,ct) is JsonObject existing)
                {
                    var same=Str(existing["author"])==author&&JsonNode.DeepEquals(existing["payload"]?["request"],body);
                    await tx.CommitAsync(ct);
                    return same?Results.Text(existing.ToJsonString(),"application/json"):Results.Conflict(new {error="El intento corresponde a otro cierre."});
                }
                var docs=(await Documents(db,tx,ct)).Where(r=>Str(r["day"])==day&&Str(r["userKey"])==user&&
                    (warehouse.Length==0||warehouse=="all"||Str(r["warehouse"])==warehouse)&&(box.Length==0||box=="all"||Str(r["box"])==box)&&r["closingId"] is null).ToList();
                var ids=docs.Select(r=>Str(r["kind"])+":"+Str(r["id"])).OrderBy(x=>x,StringComparer.Ordinal).ToList();
                var sent=sentIds.Select(x=>Str(x)).OrderBy(x=>x,StringComparer.Ordinal).ToList();
                if(ids.Count==0||!ids.SequenceEqual(sent))return Results.Conflict(new {error="Las ventas cambiaron o ya están cerradas. Vuelva a Mostrar antes de aceptar."});
                JsonObject totals;
                try{totals=Totals(docs);}catch(InvalidOperationException ex){return Results.Conflict(new {error=ex.Message});}
                var expected=SafeInt(body["fund"])!.Value+SafeInt(totals["cashNet"])!.Value+SafeInt(body["cashIn"])!.Value-SafeInt(body["cashOut"])!.Value;
                foreach(var d in docs)d.Remove("closingId");
                var payload=new JsonObject{["request"]=body.DeepClone(),["documents"]=new JsonArray(docs.Select(d=>(JsonNode)d).ToArray()),["totals"]=totals,
                    ["expected"]=expected,["difference"]=SafeInt(body["counted"])!.Value-expected,["company"]=await Company(db,tx,ct),["userName"]=Str(docs[0]["userName"])};
                await using(var ins=new SqlCommand("INSERT dbo.POS365_PosClosing(ClosingId,Day,UserKey,Warehouse,Box,Author,CreatedAt,Payload) VALUES(@id,@day,@user,@warehouse,@box,@author,SYSUTCDATETIME(),@payload)",db,tx))
                {
                    ins.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=closingId;
                    ins.Parameters.Add("@day",SqlDbType.Date).Value=DateTime.ParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture);
                    ins.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=user;ins.Parameters.Add("@warehouse",SqlDbType.NVarChar,200).Value=warehouse;
                    ins.Parameters.Add("@box",SqlDbType.NVarChar,20).Value=box;ins.Parameters.Add("@author",SqlDbType.NVarChar,256).Value=author;
                    ins.Parameters.Add("@payload",SqlDbType.NVarChar,-1).Value=payload.ToJsonString();
                    await ins.ExecuteNonQueryAsync(ct);
                }
                foreach(var d in docs)
                {
                    await using var item=new SqlCommand("INSERT dbo.POS365_PosClosingItem(Kind,RecordId,ClosingId) VALUES(@kind,@record,@id)",db,tx);
                    item.Parameters.Add("@kind",SqlDbType.VarChar,6).Value=Str(d["kind"]);
                    item.Parameters.Add("@record",SqlDbType.UniqueIdentifier).Value=Guid.Parse(Str(d["id"]));
                    item.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=closingId;
                    await item.ExecuteNonQueryAsync(ct);
                }
                var saved=await Saved(db,tx,closingId,ct);
                await tx.CommitAsync(ct);
                return Results.Text(saved!.ToJsonString(),"application/json");
            }catch(SqlException ex) when (ex.Number is 2627 or 2601){return Results.Conflict(new {error="No se confirmó el cierre. Si otra caja cerró esos documentos, vuelva a Mostrar."});}
            catch(SqlException ex){return Unavailable(app,"POST",ex);}
        });
    }
}
