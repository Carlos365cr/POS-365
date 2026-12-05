using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using static CxcApi;

// Devoluciones POS and Nota de crédito comercial in SQL Server (schema 28). POST /api/pos/returns records a
// return of a SQL POS sale. The server recalculates the returned lines with the original posReturnTotals rules
// (the sale total, rounding included, is spread over its lines; every return takes its proportional part and
// cannot exceed what is left to return), so the screen's amounts must match. A refund by credit note issues a
// single-use voucher valid for 12 hours; GET /api/pos/vouchers?code= checks one before a sale uses it. Repeating
// the same return id returns the return already stored. A return puts its units back in the sale's warehouse when
// that sale took them out (stockPosted); sales saved before that never moved stock, so their returns do not either.
internal static partial class PosReturnsApi
{
    [GeneratedRegex("^NC[0-9A-F]{24}$")] private static partial Regex VoucherPattern();
    const string VoucherMethod="Nota de crédito comercial";

    // JavaScript Math.round (halves go up).
    static double JsRound(double v)=>Math.Floor(v+0.5);

    // Port of posReturnTotals(sale,returns,selections) of the original screen.
    static (JsonArray Lines,long Total) Totals(JsonObject sale,List<JsonObject> returns,List<(int Line,double Qty)> selections)
    {
        var saleTotal=SafeInt(sale["totalCents"]);
        if(sale["lines"] is not JsonArray original||original.Count==0||saleTotal is not long total||total<0||Str(sale["status"]) is "annulled" or "cancelled" or "void")
            throw new InvalidOperationException("La factura original no está disponible para devolución.");
        var lines=original.Select(x=>x as JsonObject??throw new InvalidOperationException("La factura no conserva cantidades y montos suficientes para calcular la devolución.")).ToList();
        double Num(JsonObject o,string k)=>o[k] is JsonNode n&&n.GetValueKind()==JsonValueKind.Number?n.GetValue<double>():double.NaN;
        if(lines.Any(l=>!(Num(l,"quantity")>0)||!(Num(l,"price")>=0)||SafeInt(l["totalCents"]) is not long t||t<0))
            throw new InvalidOperationException("La factura no conserva cantidades y montos suficientes para calcular la devolución.");
        var gross=lines.Sum(l=>SafeInt(l["totalCents"])!.Value);
        if(gross==0&&total!=0)throw new InvalidOperationException("Revise los importes de la factura original.");
        var allocation=lines.Select(l=>gross!=0?(double)total*SafeInt(l["totalCents"])!.Value/gross:0d).ToArray();
        var paid=allocation.Select(v=>(long)Math.Floor(v)).ToArray();
        var remainder=total-paid.Sum();
        foreach(var p in allocation.Select((v,i)=>(i,f:v-Math.Floor(v))).OrderByDescending(x=>x.f).ThenBy(x=>x.i))
        {if(remainder==0)break;paid[p.i]++;remainder--;}
        var previous=new double[lines.Count];
        foreach(var record in returns)
        {
            if(Str(record["status"])=="annulled")continue;
            foreach(var line in (record["lines"] as JsonArray??[]).OfType<JsonObject>())
            {
                var i=SafeInt(line["originalLine"]);var q=Num(line,"quantity");
                if(i is not long idx||idx<0||idx>=lines.Count||!(q<0))throw new InvalidOperationException("Hay una devolución anterior inválida.");
                previous[idx]+=Math.Abs(q);
            }
        }
        var remaining=lines.Select((l,i)=>Math.Max(0,JsRound((Num(l,"quantity")-previous[i])*1e6)/1e6)).ToArray();
        var seen=new HashSet<int>();var result=new JsonArray();long sum=0;
        foreach(var (i,qty) in selections)
        {
            if(i<0||i>=lines.Count||!seen.Add(i)||!(qty>0)||Math.Abs(qty*1e6-JsRound(qty*1e6))>0.00001||qty>remaining[i]+1e-9)
                throw new InvalidOperationException("La cantidad supera el saldo pendiente de devolver o no es válida.");
            var l=lines[i];var lq=Num(l,"quantity");
            long Prorate(long cents)=>(long)(JsRound(cents*(previous[i]+qty)/lq)-JsRound(cents*previous[i]/lq));
            var subtotal=SafeInt(l["subtotalCents"]) is long sc?Prorate(sc):Prorate(SafeInt(l["totalCents"])!.Value);
            var vat=SafeInt(l["vatCents"]) is long vc?Prorate(vc):0;
            var lineTotal=Prorate(paid[i]);
            var o=(JsonObject)l.DeepClone();
            o["originalLine"]=i;o["quantity"]=-qty;o["totalCents"]=-lineTotal;o["subtotalCents"]=-subtotal;o["vatCents"]=-vat;
            o["discountCents"]=-Prorate(SafeInt(l["discountCents"])??0);o["saleDiscountCents"]=-Prorate(SafeInt(l["saleDiscountCents"])??0);
            o["roundingCents"]=-(lineTotal-subtotal-vat);
            result.Add(o);sum-=lineTotal;
        }
        // Re-read as parsed JSON so later reads of these numbers behave like the stored ones.
        return ((JsonArray)JsonNode.Parse(result.ToJsonString())!,sum);
    }

    static SqlCommand Cmd(SqlConnection db,SqlTransaction? tx,string sql,params (string Name,SqlDbType Type,int Size,object? Value)[] ps)
    {
        var cmd=new SqlCommand(sql,db,tx);
        foreach(var p in ps)cmd.Parameters.Add(p.Name,p.Type,p.Size).Value=p.Value??DBNull.Value;
        return cmd;
    }
    static long Ms(DateTime utc)=>new DateTimeOffset(DateTime.SpecifyKind(utc,DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    static async Task<object?> Voucher(SqlConnection db,SqlTransaction? tx,string code,CancellationToken ct)
    {
        await using var cmd=Cmd(db,tx,"SELECT Code,Cents,IssuedAt,ExpiresAt,RedeemedSaleId FROM dbo.POS365_PosVoucher WHERE Code=@code",("@code",SqlDbType.Char,26,code));
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(!await rd.ReadAsync(ct))return null;
        return new {code=rd.GetString(0),cents=rd.GetInt64(1),issued=Ms(rd.GetDateTime(2)),expires=Ms(rd.GetDateTime(3)),used=!rd.IsDBNull(4)};
    }

    internal static void Map(WebApplication app,string cs)
    {
        app.MapGet("/api/pos/vouchers",async Task<IResult> (string? code,CancellationToken ct)=>{
            code=(code??"").Trim().ToUpperInvariant();
            if(!VoucherPattern().IsMatch(code))return Results.BadRequest(new {error="Código de nota de crédito comercial inválido."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var cmd=Cmd(db,null,"SELECT Cents,IssuedAt,ExpiresAt,RedeemedSaleId,CASE WHEN ExpiresAt>SYSUTCDATETIME() THEN 1 ELSE 0 END FROM dbo.POS365_PosVoucher WHERE Code=@code",("@code",SqlDbType.Char,26,code));
                await using var rd=await cmd.ExecuteReaderAsync(ct);
                if(!await rd.ReadAsync(ct))return Results.NotFound(new {error="La nota de crédito comercial no existe."});
                if(!rd.IsDBNull(3))return Results.Conflict(new {error="La nota de crédito comercial ya fue utilizada."});
                if(rd.GetInt32(4)==0)return Results.Json(new {error="La nota de crédito comercial venció."},statusCode:410);
                return Results.Ok(new {code,cents=rd.GetInt64(0),issued=Ms(rd.GetDateTime(1)),expires=Ms(rd.GetDateTime(2)),used=false});
            }catch(SqlException ex){app.Logger.LogWarning("POS voucher SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo consultar la nota de crédito comercial. Inicialice el esquema 28."},statusCode:503);}
        }).RequireAuthorization();

        app.MapPost("/api/pos/returns",async Task<IResult> (JsonElement raw,HttpContext context,CancellationToken ct)=>{
            if(raw.ValueKind!=JsonValueKind.Object||raw.GetRawText().Length>2000000)return Results.BadRequest(new {error="Devolución inválida."});
            var record=JsonNode.Parse(raw.GetRawText())!.AsObject();
            var user=context.User.Identity?.Name??"";
            if(user.Length==0)return Results.Forbid();
            if(!Guid.TryParse(Str(record["id"]),out var returnId)||!Guid.TryParse(Str(record["originalSaleId"]),out var saleId))
                return Results.BadRequest(new {error="La devolución no tiene un identificador válido. Vuelva a abrirla."});
            var method=Str(record["method"]);var code=Str(record["voucherCode"]);
            if(method!="Efectivo"&&!(method==VoucherMethod&&VoucherPattern().IsMatch(code)))return Results.BadRequest(new {error="Revise la forma de devolución."});
            if(!IsStr(record["comment"],1000,out _)||!IsStr(record["date"],40,out var date)||!DateTimeOffset.TryParse(date,CultureInfo.InvariantCulture,DateTimeStyles.None,out var when))
                return Results.BadRequest(new {error="Revise el motivo y la fecha de la devolución."});
            if(record["lines"] is not JsonArray sent||sent.Count is <1 or >500)return Results.BadRequest(new {error="La devolución está vacía."});
            var selections=new List<(int,double)>();
            foreach(var item in sent)
            {
                if(item is not JsonObject l||SafeInt(l["originalLine"]) is not long i||i is <0 or >499||l["quantity"] is not JsonNode q||q.GetValueKind()!=JsonValueKind.Number)
                    return Results.BadRequest(new {error="La cantidad supera el saldo pendiente de devolver o no es válida."});
                selections.Add(((int)i,-q.GetValue<double>()));
            }
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
                await using(var lk=Cmd(db,tx,"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.PosSales',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000; SELECT @r;"))
                    if(Convert.ToInt32(await lk.ExecuteScalarAsync(ct))<0)return Results.Json(new {error="Otra venta o devolución se está guardando. Reintente."},statusCode:503);
                // A retry of a return whose answer was lost gets the return already stored.
                await using(var seen=Cmd(db,tx,"SELECT Payload,VoucherCode FROM dbo.POS365_PosReturn WHERE ReturnId=@id",("@id",SqlDbType.UniqueIdentifier,0,returnId)))
                await using(var rd=await seen.ExecuteReaderAsync(ct))
                    if(await rd.ReadAsync(ct))
                    {
                        var stored=JsonNode.Parse(rd.GetString(0));var storedCode=rd.IsDBNull(1)?null:rd.GetString(1);await rd.DisposeAsync();
                        var existing=storedCode is null?null:await Voucher(db,tx,storedCode,ct);
                        await tx.CommitAsync(ct);
                        return Results.Ok(new {record=stored,voucher=existing,alreadySaved=true});
                    }
                JsonObject sale;
                await using(var read=Cmd(db,tx,"SELECT Payload,Status FROM dbo.POS365_PosSale WHERE SaleId=@id",("@id",SqlDbType.UniqueIdentifier,0,saleId)))
                await using(var rd=await read.ExecuteReaderAsync(ct))
                {
                    if(!await rd.ReadAsync(ct)||rd.GetString(1)!="completed")return Results.Conflict(new {error="La factura original ya no está disponible."});
                    sale=JsonNode.Parse(rd.GetString(0))!.AsObject();
                }
                var earlier=new List<JsonObject>();
                await using(var read=Cmd(db,tx,"SELECT Payload FROM dbo.POS365_PosReturn WHERE OriginalSaleId=@id AND Status='recorded'",("@id",SqlDbType.UniqueIdentifier,0,saleId)))
                await using(var rd=await read.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))earlier.Add(JsonNode.Parse(rd.GetString(0))!.AsObject());
                JsonArray lines;long total;
                try{(lines,total)=Totals(sale,earlier,selections);}
                catch(InvalidOperationException ex){return Results.Conflict(new {error=ex.Message});}
                if(total>=0)return Results.BadRequest(new {error="La devolución está vacía."});
                if(SafeInt(record["totalCents"])!=total)return Results.Conflict(new {error="Los montos cambiaron. Vuelva a abrir la devolución y revise las cantidades."});
                var productIds=new List<Guid>();
                foreach(var l in lines.Cast<JsonObject>())
                {
                    if(!Guid.TryParse(Str(l["productId"]),out var pid))return Results.Conflict(new {error="La factura original no conserva el artículo de una línea."});
                    productIds.Add(pid);
                }
                // The original sale decides warehouse, customer and box; the server decides lines and amounts.
                var box=Str(record["box"]);if(box.Length>2)box="";
                // A box login records its returns in its own box (Cajeros, schema 40).
                if(context.User.FindFirst("POS365CashierBox")?.Value is string cashierBox){box=cashierBox;record["box"]=box;}
                record["lines"]=lines;record["totalCents"]=total;record["refundCents"]=-total;
                record["originalInvoiceNumber"]=Str(sale["invoiceNumber"]);record["originalDate"]=sale["date"]?.DeepClone();
                record["originalBox"]=Truthy(sale["box"])?Str(sale["box"]):"01";record["warehouse"]=Str(sale["warehouse"]);record["customer"]=sale["customer"]?.DeepClone();
                var stockPosted=sale["stockPosted"]?.GetValueKind()==JsonValueKind.True;
                record["stockPosted"]=stockPosted;
                record["kind"]="pos-return";record["status"]="recorded";record["fiscalStatus"]="not-issued";
                if(!Truthy(record["user"]))record["user"]=user;
                if(method!=VoucherMethod)record.Remove("voucherCode");
                var payload=record.ToJsonString();
                var day=DateOnly.FromDateTime(when.ToOffset(TimeSpan.FromHours(-6)).DateTime);
                await using(var ins=Cmd(db,tx,"""
                    INSERT dbo.POS365_PosReturn(ReturnId,OriginalSaleId,Box,ReturnDay,Method,RefundCents,VoucherCode,Status,Payload,CreatedAt,CreatedBy)
                    VALUES(@id,@sale,@box,@day,@method,@refund,@code,'recorded',@payload,SYSUTCDATETIME(),@user)
                    """,("@id",SqlDbType.UniqueIdentifier,0,returnId),("@sale",SqlDbType.UniqueIdentifier,0,saleId),("@box",SqlDbType.VarChar,2,box),
                    ("@day",SqlDbType.Date,0,day.ToDateTime(TimeOnly.MinValue)),("@method",SqlDbType.NVarChar,60,method),("@refund",SqlDbType.BigInt,0,-total),
                    ("@code",SqlDbType.Char,26,method==VoucherMethod?code:null),("@payload",SqlDbType.NVarChar,-1,payload),("@user",SqlDbType.NVarChar,256,user)))
                    await ins.ExecuteNonQueryAsync(ct);
                for(var n=0;n<lines.Count;n++)
                {
                    var l=(JsonObject)lines[n]!;
                    await using var line=Cmd(db,tx,"INSERT dbo.POS365_PosReturnLine(ReturnId,LineNumber,OriginalLine,ProductId,Quantity,TotalCents) VALUES(@id,@n,@orig,@product,@qty,@total)",
                        ("@id",SqlDbType.UniqueIdentifier,0,returnId),("@n",SqlDbType.Int,0,n+1),("@orig",SqlDbType.Int,0,(int)SafeInt(l["originalLine"])!.Value),
                        ("@product",SqlDbType.UniqueIdentifier,0,productIds[n]),("@qty",SqlDbType.Decimal,0,Math.Round((decimal)-l["quantity"]!.GetValue<double>(),6)),
                        ("@total",SqlDbType.BigInt,0,SafeInt(l["totalCents"])!.Value));
                    line.Parameters["@qty"].Precision=19;line.Parameters["@qty"].Scale=6;
                    await line.ExecuteNonQueryAsync(ct);
                }
                if(stockPosted)
                {
                    var deltas=new Dictionary<Guid,decimal>();
                    for(var n=0;n<lines.Count;n++)deltas[productIds[n]]=deltas.GetValueOrDefault(productIds[n])+Math.Round((decimal)-lines[n]!["quantity"]!.GetValue<double>(),6);
                    try{foreach(var (product,delta) in deltas)await PurchasePosting.UpdateStock(db,tx,product,Str(sale["warehouse"]),delta,new(false,null,null),ct);}
                    catch(ArgumentException ex){return Results.Conflict(new {error=ex.Message});}
                }
                object? voucher=null;
                if(method==VoucherMethod)
                {
                    await using(var exists=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_PosVoucher WHERE Code=@code",("@code",SqlDbType.Char,26,code)))
                        if(Convert.ToInt32(await exists.ExecuteScalarAsync(ct))>0)return Results.Conflict(new {error="Esta nota de crédito comercial ya existe."});
                    await using(var issue=Cmd(db,tx,"INSERT dbo.POS365_PosVoucher(Code,ReturnId,Cents,IssuedAt,ExpiresAt) VALUES(@code,@id,@cents,SYSUTCDATETIME(),DATEADD(hour,12,SYSUTCDATETIME()))",
                        ("@code",SqlDbType.Char,26,code),("@id",SqlDbType.UniqueIdentifier,0,returnId),("@cents",SqlDbType.BigInt,0,-total)))
                        await issue.ExecuteNonQueryAsync(ct);
                    voucher=await Voucher(db,tx,code,ct);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new {record,voucher,alreadySaved=false});
            }catch(SqlException ex){app.Logger.LogWarning("POS return SQL {Number}",ex.Number);return Results.Json(new {error="No se confirmó la devolución en SQL Server. Reintente: no se duplicará."},statusCode:503);}
        }).RequireAuthorization();
    }
}
