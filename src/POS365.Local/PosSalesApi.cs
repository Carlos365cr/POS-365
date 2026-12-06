using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using static CxcApi;

// Facturación POS sales in SQL Server (schema 27). The original screen builds the receipt (lines, promotions,
// discounts, rounding, payment) and kept it in its trial snapshot; here it is posted to the server, which checks
// that the amounts add up, links every line to a SQL product, gives the next internal invoice number of the box
// under a lock and stores it. GET returns every sale so the screen keeps numbering, reports and returns lookup
// as before. Repeating a save with the same receipt id returns the sale already stored. Each sale takes its units
// out of the Bodega de facturación POS set in Configuración in the same transaction (stock may go below zero); the
// payload keeps stockPosted so its returns know to put them back.
internal static partial class PosSalesApi
{
    [GeneratedRegex("^(0[1-9]|[1-9][0-9])$")] private static partial Regex BoxPattern();
    [GeneratedRegex("^NC[0-9A-F]{24}$")] private static partial Regex VoucherPattern();
    static readonly string[] Methods=["Efectivo","Tarjeta","SINPE Móvil"];
    const string VoucherMethod="Nota de crédito comercial";

    static string Validate(JsonObject r)
    {
        const string bad="Revise los artículos, los montos y el pago de la venta.";
        if(!Guid.TryParse(Str(r["id"]),out _))return "La venta no tiene un identificador válido. Recargue la página.";
        if(!BoxPattern().IsMatch(Str(r["box"])))return "Revise la caja (01 a 99).";
        var voucher=SafeInt(r["voucherCents"])??-1;
        if(voucher<0||(voucher>0)!=VoucherPattern().IsMatch(Str(r["voucherCode"]))||(voucher==0&&Truthy(r["voucherCode"])))return "Revise la nota de crédito comercial aplicada.";
        if(!IsStr(r["invoiceDate"],10,out var day)||!ValidDate(day)||!IsStr(r["date"],40,out var date)||!date.StartsWith(day+"T",StringComparison.Ordinal))return "Revisá la fecha de la factura.";
        if(!IsStr(r["warehouse"],200,out _)||!IsStr(r["method"],60,out var method))return bad;
        if(voucher==0?!Methods.Contains(method):method!=VoucherMethod&&!Methods.Any(m=>method==m+" + "+VoucherMethod))return bad;
        if(r["lines"] is not JsonArray lines||lines.Count is <1 or >500)return bad;
        long sum=0;
        foreach(var item in lines)
        {
            if(item is not JsonObject l||!IsStr(l["barcode"],200,out var key)||key.Length==0)return bad;
            if(l["quantity"] is not JsonNode q||q.GetValueKind()!=JsonValueKind.Number||!(q.GetValue<double>()>0)||q.GetValue<double>()>99999)return bad;
            if(l["price"] is not JsonNode p||p.GetValueKind()!=JsonValueKind.Number||!(p.GetValue<double>()>=0))return bad;
            if(SafeInt(l["totalCents"]) is not long t||t<0||t>1000000000000)return bad;
            sum+=t;
        }
        var exact=SafeInt(r["exactTotalCents"]);var total=SafeInt(r["totalCents"]);var rounding=SafeInt(r["roundingCents"]);
        if(exact!=sum||total is not long tot||tot<0||rounding!=tot-sum||Math.Abs(tot-sum)>250)return "El total cambió. Regresá y revisá el monto.";
        // Cash may give change; card, SINPE and the credit note pay exactly. received = cash + other + note.
        var received=SafeInt(r["receivedCents"]);var change=SafeInt(r["changeCents"]);var cash=SafeInt(r["cashReceivedCents"])??0;var other=SafeInt(r["otherPaymentCents"])??0;
        if(voucher>tot)return "La compra debe cubrir el monto completo de la nota.";
        if(received is not long rc||rc<tot||change!=rc-tot||cash<0||other<0||cash+other+voucher!=rc||(other>0&&change!=0))
            return "El monto recibido debe cubrir el total de la venta.";
        return "";
    }

    static SqlCommand Cmd(SqlConnection db,SqlTransaction? tx,string sql,params (string Name,SqlDbType Type,int Size,object? Value)[] ps)
    {
        var cmd=new SqlCommand(sql,db,tx);
        foreach(var p in ps)cmd.Parameters.Add(p.Name,p.Type,p.Size).Value=p.Value??DBNull.Value;
        return cmd;
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/pos/sales").RequireAuthorization();
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var sales=new List<JsonNode>();var returns=new List<JsonNode>();
                await using(var cmd=Cmd(db,null,"SELECT Payload FROM dbo.POS365_PosSale ORDER BY CreatedAt,InvoiceNumber"))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))sales.Add(JsonNode.Parse(rd.GetString(0))!);
                await using(var cmd=Cmd(db,null,"SELECT Payload FROM dbo.POS365_PosReturn ORDER BY CreatedAt,ReturnId"))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))returns.Add(JsonNode.Parse(rd.GetString(0))!);
                return Results.Ok(new {sales,returns});
            }catch(SqlException ex){app.Logger.LogWarning("POS sales GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar las ventas en SQL Server. Inicialice el esquema 28."},statusCode:503);}
        });

        group.MapPost("",async Task<IResult> (JsonElement raw,HttpContext context,CancellationToken ct)=>{
            if(raw.ValueKind!=JsonValueKind.Object||raw.GetRawText().Length>2000000)return Results.BadRequest(new {error="Venta inválida."});
            var receipt=JsonNode.Parse(raw.GetRawText())!.AsObject();
            var error=Validate(receipt);if(error.Length>0)return Results.BadRequest(new {error});
            var saleId=Guid.Parse(Str(receipt["id"]));var box=Str(receipt["box"]);
            // A box login (Cajeros, schema 40) sells only in its own box, as currentPosBox in 1.97.
            var cashierBox=context.User.FindFirstValue("POS365CashierBox");
            if(cashierBox is not null&&box!=cashierBox)return Results.BadRequest(new {error="Esta sesión es de CAJA"+cashierBox+": la venta debe hacerse en Caja-"+cashierBox+"."});
            var user=context.User.Identity?.Name??"";
            if(user.Length==0)return Results.Forbid();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
                await using(var lk=Cmd(db,tx,"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.PosSales',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000; SELECT @r;"))
                    if(Convert.ToInt32(await lk.ExecuteScalarAsync(ct))<0)return Results.Json(new {error="Otra venta se está guardando. Reintente."},statusCode:503);
                // A retry of a sale whose answer was lost gets the sale already stored, never a second invoice.
                await using(var seen=Cmd(db,tx,"SELECT Payload FROM dbo.POS365_PosSale WHERE SaleId=@id",("@id",SqlDbType.UniqueIdentifier,0,saleId)))
                    if(await seen.ExecuteScalarAsync(ct) is string stored)
                    {
                        await tx.CommitAsync(ct);
                        return Results.Ok(new {sale=JsonNode.Parse(stored),alreadySaved=true});
                    }
                // The warehouse is the Bodega de facturación POS of Configuración (Facturación tab); when it is not set or
                // is switched off, the Bodega principal (ID-BODEGA-002), else the first active one. The screen only shows it.
                string configured="";
                await using(var cfg=Cmd(db,tx,"SELECT Json FROM dbo.POS365_AppState WHERE StateKey='configuration'"))
                    if(await cfg.ExecuteScalarAsync(ct) is string json)try{configured=JsonNode.Parse(json)?["posWarehouse"]?.GetValue<string>()??"";}catch(Exception e) when (e is JsonException or InvalidOperationException){}
                string warehouse;
                await using(var wh=Cmd(db,tx,"SELECT TOP(1) [Key] FROM dbo.POS365_Warehouse WHERE IsActive=1 ORDER BY CASE WHEN [Key]=@w THEN 0 WHEN WarehouseId='ID-BODEGA-002' THEN 1 ELSE 2 END,SortOrder",("@w",SqlDbType.NVarChar,60,configured)))
                    if(await wh.ExecuteScalarAsync(ct) is string key)warehouse=key;else return Results.BadRequest(new {error="No hay una bodega activa para facturar. Active una en Bodegas."});
                receipt["warehouse"]=warehouse;
                // Every line must be a SQL product: by its id (what the screen sends) or else by barcode or code.
                var lines=(JsonArray)receipt["lines"]!;var products=new List<(Guid Id,string Code)>();
                foreach(var l in lines.Cast<JsonObject>())
                {
                    var key=Str(l["barcode"]);
                    await using var find=Cmd(db,tx,"""
                        SELECT TOP(1) ProductId,ISNULL(Barcode,N''),ISNULL(Code,N'') FROM dbo.POS365_Product
                        WHERE DeletedAt IS NULL AND (ProductId=TRY_CONVERT(uniqueidentifier,@key) OR Barcode=@key OR Code=@key)
                        ORDER BY CASE WHEN ProductId=TRY_CONVERT(uniqueidentifier,@key) THEN 0 WHEN Barcode=@key THEN 1 ELSE 2 END
                        """,("@key",SqlDbType.NVarChar,200,key));
                    await using var rd=await find.ExecuteReaderAsync(ct);
                    if(!await rd.ReadAsync(ct))return Results.BadRequest(new {error="El artículo "+Str(l["name"])+" no existe en SQL Server. Vuelva a escanearlo."});
                    var id=rd.GetGuid(0);var barcode=rd.GetString(1);var code=rd.GetString(2);
                    l["productId"]=id.ToString();if(barcode.Length>0)l["barcode"]=barcode;
                    products.Add((id,code.Length>0?code:Str(l["code"])));
                }
                long seq;
                await using(var next=Cmd(db,tx,"SELECT ISNULL(MAX(Seq),0)+1 FROM dbo.POS365_PosSale WITH(UPDLOCK,HOLDLOCK) WHERE Box=@box",("@box",SqlDbType.Char,2,box)))
                    seq=Convert.ToInt64(await next.ExecuteScalarAsync(ct));
                if(seq>9999999999)return Results.Conflict(new {error="Revise la caja (01 a 99) o el consecutivo: la serie puede estar agotada."});
                var number=box+seq.ToString("D10",CultureInfo.InvariantCulture);
                string display=user;
                if(Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier),out var me))
                    await using(var name=Cmd(db,tx,"SELECT CASE WHEN LTRIM(RTRIM(DisplayName))<>N'' THEN LTRIM(RTRIM(DisplayName)) ELSE Username END FROM dbo.POS365_User WHERE UserId=@id",("@id",SqlDbType.UniqueIdentifier,0,me)))
                        if(await name.ExecuteScalarAsync(ct) is string n)display=n;
                receipt["invoiceNumber"]=number;receipt["sequence"]=number[2..];receipt["box"]=box;
                if(!Truthy(receipt["user"]))receipt["user"]=user;
                if(!Truthy(receipt["userName"]))receipt["userName"]=display;
                receipt["stockPosted"]=true;
                if(cashierBox is not null)receipt["cashier"]=new JsonObject{["id"]=context.User.FindFirstValue(ClaimTypes.NameIdentifier),["name"]=display,["box"]=cashierBox};
                var payload=receipt.ToJsonString();
                await using(var ins=Cmd(db,tx,"""
                    INSERT dbo.POS365_PosSale(SaleId,Box,Seq,InvoiceNumber,SaleDay,Warehouse,Method,TotalCents,Status,Payload,CreatedAt,CreatedBy)
                    VALUES(@id,@box,@seq,@number,@day,@warehouse,@method,@total,'completed',@payload,SYSUTCDATETIME(),@user)
                    """,("@id",SqlDbType.UniqueIdentifier,0,saleId),("@box",SqlDbType.Char,2,box),("@seq",SqlDbType.BigInt,0,seq),("@number",SqlDbType.Char,12,number),
                    ("@day",SqlDbType.Date,0,DateTime.ParseExact(Str(receipt["invoiceDate"]),"yyyy-MM-dd",CultureInfo.InvariantCulture)),("@warehouse",SqlDbType.NVarChar,200,Str(receipt["warehouse"])),
                    ("@method",SqlDbType.NVarChar,60,Str(receipt["method"])),("@total",SqlDbType.BigInt,0,SafeInt(receipt["totalCents"])!.Value),("@payload",SqlDbType.NVarChar,-1,payload),("@user",SqlDbType.NVarChar,256,user)))
                    await ins.ExecuteNonQueryAsync(ct);
                for(var i=0;i<lines.Count;i++)
                {
                    var l=(JsonObject)lines[i]!;
                    await using var line=Cmd(db,tx,"INSERT dbo.POS365_PosSaleLine(SaleId,LineNumber,ProductId,Code,Quantity,TotalCents) VALUES(@id,@n,@product,@code,@qty,@total)",
                        ("@id",SqlDbType.UniqueIdentifier,0,saleId),("@n",SqlDbType.Int,0,i+1),("@product",SqlDbType.UniqueIdentifier,0,products[i].Id),
                        ("@code",SqlDbType.NVarChar,100,products[i].Code.Length>100?products[i].Code[..100]:products[i].Code),
                        ("@qty",SqlDbType.Decimal,0,Math.Round((decimal)l["quantity"]!.GetValue<double>(),6)),("@total",SqlDbType.BigInt,0,SafeInt(l["totalCents"])!.Value));
                    line.Parameters["@qty"].Precision=19;line.Parameters["@qty"].Scale=6;
                    await line.ExecuteNonQueryAsync(ct);
                }
                // Existencia: the units leave the sale's warehouse; a negative result is kept as it is.
                var deltas=new Dictionary<Guid,decimal>();
                for(var i=0;i<lines.Count;i++)deltas[products[i].Id]=deltas.GetValueOrDefault(products[i].Id)-Math.Round((decimal)lines[i]!["quantity"]!.GetValue<double>(),6);
                try{foreach(var (product,delta) in deltas)await PurchasePosting.UpdateStock(db,tx,product,warehouse,delta,new(false,null,null),ct);}
                catch(ArgumentException ex){return Results.Conflict(new {error=ex.Message});}
                var voucherCents=SafeInt(receipt["voucherCents"])!.Value;
                if(voucherCents>0)
                {
                    await using var redeem=Cmd(db,tx,"UPDATE dbo.POS365_PosVoucher SET RedeemedSaleId=@sale,RedeemedAt=SYSUTCDATETIME() WHERE Code=@code AND Cents=@cents AND RedeemedSaleId IS NULL AND ExpiresAt>SYSUTCDATETIME()",
                        ("@sale",SqlDbType.UniqueIdentifier,0,saleId),("@code",SqlDbType.Char,26,Str(receipt["voucherCode"])),("@cents",SqlDbType.BigInt,0,voucherCents));
                    if(await redeem.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new {error="La nota de crédito comercial no está disponible, venció o ya fue utilizada."});
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new {sale=receipt,alreadySaved=false});
            }catch(SqlException ex){app.Logger.LogWarning("POS sales POST SQL {Number}",ex.Number);return Results.Json(new {error="No se confirmó la venta en SQL Server. Reintente: no se duplicará."},statusCode:503);}
        });
    }
}
