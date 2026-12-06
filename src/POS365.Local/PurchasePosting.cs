using Microsoft.Data.SqlClient;
using System.Data;
using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;

internal static class PurchasePosting
{
    internal sealed record Match(int LineNumber, Guid ProductId, decimal ConversionFactor = 1, string? Lot = null);
    internal sealed record XmlRequest(string Warehouse, Match[] Lines);
    internal sealed record Item(int Number, Guid ProductId, decimal InvoiceQuantity, decimal Factor, decimal Quantity, decimal Gross, decimal Discount, decimal Net, decimal Tax, decimal Total, string Lot = "");
    // Optional lot of a purchase line (Lotes): up to 100 characters, empty when the line has none.
    static string LotText(string? x) => (x?.Trim()??"") is var t && t.Length<=100 ? t : throw new ArgumentException("El lote debe tener como máximo 100 caracteres.");
    internal sealed record Header(string? Key, string SupplierId, string SupplierName, string Reference, DateTimeOffset Date, string Currency, decimal Rate, string Payment, int Days, string Warehouse, decimal Charges, decimal Total);
    static decimal R(decimal x) => Math.Round(x,5,MidpointRounding.AwayFromZero);
    static decimal Money(decimal x) => x>=0 && x<100000000000000m && R(x)==x ? x : throw new ArgumentException("Monto fuera de rango o con mas de cinco decimales.");
    static decimal Positive(decimal x) => Money(x)>0 ? x : throw new ArgumentException("Cantidad o conversion invalida.");
    static string Text(string? x,int max) => !string.IsNullOrWhiteSpace(x) && x.Trim().Length<=max ? x.Trim() : throw new ArgumentException("Campo requerido o demasiado largo.");
    static string V(XElement? x,string name) => x?.Elements().FirstOrDefault(e=>e.Name.LocalName==name)?.Value.Trim()??"";
    static XElement? E(XElement? x,string name) => x?.Elements().FirstOrDefault(e=>e.Name.LocalName==name);
    static decimal N(string x) => decimal.Parse(x,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
    static decimal Optional(string x) => string.IsNullOrEmpty(x)?0:N(x);
    static SqlCommand Cmd(SqlConnection db,SqlTransaction? tx,string query,params (string Name,object? Value)[] args)
    {
        var c=new SqlCommand(query,db,tx);
        foreach(var (name,value) in args) c.Parameters.AddWithValue(name,value??DBNull.Value);
        return c;
    }
    static async Task Run(SqlConnection db,SqlTransaction tx,string sql,CancellationToken ct,params (string,object?)[] args)
    {
        await using var c=Cmd(db,tx,sql,args);await c.ExecuteNonQueryAsync(ct);
    }
    static async Task<IResult> Guard(Func<Task<IResult>> fn,WebApplication app)
    {
        try{return await fn();}
        catch(ArgumentException ex){return Results.BadRequest(new{error=ex.Message});}
        catch(FormatException){return Results.BadRequest(new{error="Formato XML o numerico invalido."});}
        catch(OverflowException){return Results.BadRequest(new{error="Importe o cantidad fuera de rango."});}
        catch(XmlException){return Results.BadRequest(new{error="XML invalido."});}
        catch(SqlException ex) when(ex.Number is 2601 or 2627){return Results.Conflict(new{error="Factura o referencia duplicada."});}
        catch(SqlException ex){app.Logger.LogError(ex,"Error SQL registrando compra");return Results.Json(new{error="No se pudo confirmar la transaccion SQL. Revise el registro del servidor."},statusCode:500);}
    }
    internal static void Map(RouteGroupBuilder group,string cs,WebApplication app)
    {
        group.MapPost("/xml/{key}",(string key,XmlRequest request,HttpContext ctx,CancellationToken ct)=>Guard(async()=>{
            if(key.Length!=50||key.Any(c=>c<'0'||c>'9'))throw new ArgumentException("Clave invalida.");
            if(request.Lines is null||request.Lines.Length is <1 or >1000||request.Lines.Any(x=>x is null||x.ProductId==Guid.Empty)||request.Lines.Select(x=>x.LineNumber).Distinct().Count()!=request.Lines.Length)throw new ArgumentException("Conciliacion invalida.");
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
            string xml,supplier,name,currency;DateTimeOffset date;decimal total;
            await using(var cmd=Cmd(db,tx,"SELECT XmlContent,SupplierId,SupplierName,IssuedAt,Currency,Total FROM dbo.POS365_PurchaseInbox WITH(UPDLOCK,HOLDLOCK) WHERE DocumentKey=@key AND DocumentType=N'FacturaElectronica' AND Status=N'Pending' AND IsActive=1",("@key",key)))
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
            {
                if(!await rd.ReadAsync(ct))return Results.Conflict(new{error="Factura no pendiente o ya registrada."});
                xml=rd.GetString(0);supplier=rd.GetString(1);name=rd.GetString(2);date=rd.GetFieldValue<DateTimeOffset>(3);currency=rd.GetString(4).Trim();total=rd.GetDecimal(5);
            }
            using var sr=new StringReader(xml);
            using var xr=XmlReader.Create(sr,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5000000});
            var root=XDocument.Load(xr).Root??throw new ArgumentException("XML vacio.");
            var summary=E(root,"ResumenFactura");
            var reference=Text(V(root,"NumeroConsecutivo"),100);
            var condition=V(root,"CondicionVenta");
            if(condition is not ("01" or "02"))throw new ArgumentException("Condicion de venta XML no compatible con contado/credito.");
            var days=condition=="02"?int.Parse(V(root,"PlazoCredito"),CultureInfo.InvariantCulture):0;
            var fx=V(E(summary,"CodigoTipoMoneda"),"TipoCambio");
            var rate=currency=="CRC"?1:N(fx.Length>0?fx:V(summary,"TipoCambio"));
            if(rate<=0||rate>1000000||Math.Round(rate,6)!=rate||days<0||days>3650)throw new ArgumentException("Tipo de cambio o plazo invalido.");
            var mappings=request.Lines.ToDictionary(x=>x.LineNumber);var items=new List<Item>();
            foreach(var row in E(root,"DetalleServicio")?.Elements().Where(x=>x.Name.LocalName=="LineaDetalle")??Enumerable.Empty<XElement>())
            {
                int num=int.Parse(V(row,"NumeroLinea"),CultureInfo.InvariantCulture);
                if(num<=0||!mappings.TryGetValue(num,out var m))throw new ArgumentException("Falta conciliar linea "+num);
                var qty=Positive(N(V(row,"Cantidad")));var factor=Positive(m.ConversionFactor);var units=Positive(qty*factor);
                var gross=Money(N(V(row,"MontoTotal")));
                var discount=Money(row.Elements().Where(x=>x.Name.LocalName=="Descuento").Sum(x=>N(V(x,"MontoDescuento"))));
                var net=Money(N(V(row,"SubTotal")));var lineTotal=Money(N(V(row,"MontoTotalLinea")));var tax=Money(lineTotal-net);
                if(gross-discount!=net||Math.Abs(R(qty*N(V(row,"PrecioUnitario")))-gross)>0.00001m)throw new ArgumentException("Montos XML inconsistentes en linea "+num);
                var t=V(row,"ImpuestoNeto");if(t.Length>0&&N(t)!=tax)throw new ArgumentException("Impuesto neto inconsistente en linea "+num);
                items.Add(new(num,m.ProductId,qty,factor,units,gross,discount,net,tax,lineTotal,LotText(m.Lot)));
            }
            if(items.Count!=mappings.Count||items.Select(x=>x.Number).Distinct().Count()!=items.Count)throw new ArgumentException("La conciliacion no corresponde al XML.");
            var charges=Money(Optional(V(summary,"TotalOtrosCargos")));
            if(items.Sum(x=>x.Total)+charges!=total)throw new ArgumentException("Total XML no concilia con lineas y cargos.");
            var h=new Header(key,supplier,name,reference,date,currency,rate,condition=="01"?"Cash":"Credit",days,Text(request.Warehouse,100),charges,Money(total));
            var id=await Post(db,tx,h,items.ToArray(),ctx,ct);await tx.CommitAsync(ct);return Results.Ok(new{purchaseId=id,total,warehouse=h.Warehouse});
        },app));
        group.MapGet("/history",async(CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=Cmd(db,null,"SELECT TOP(500) p.PurchaseId,p.Reference,p.SupplierName,p.IssuedAt,p.Currency,p.Total,p.PaymentType,p.Warehouse,a.Balance,a.DueDate FROM dbo.POS365_Purchase p LEFT JOIN dbo.POS365_PurchasePayable a ON a.PurchaseId=p.PurchaseId WHERE p.Status='active' ORDER BY p.CreatedAt DESC");
            var rows=new List<object>();await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))rows.Add(new{id=rd.GetGuid(0),reference=rd.GetString(1),supplier=rd.GetString(2),date=rd.GetFieldValue<DateTimeOffset>(3),currency=rd.GetString(4).Trim(),total=rd.GetDecimal(5),payment=rd.GetString(6),warehouse=rd.GetString(7),balance=rd.IsDBNull(8)?(decimal?)null:rd.GetDecimal(8),dueDate=rd.IsDBNull(9)?(DateTime?)null:rd.GetDateTime(9)});
            return Results.Ok(rows);
        });
        group.MapGet("/history/{id:guid}",async(Guid id,CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=Cmd(db,null,"SELECT l.LineNumber,p.Code,p.Name,l.Quantity,l.UnitCost,l.Discount,l.Tax,l.Total,l.Lot FROM dbo.POS365_PurchaseLine l JOIN dbo.POS365_Product p ON p.ProductId=l.ProductId WHERE l.PurchaseId=@id ORDER BY l.LineNumber",("@id",id));
            var rows=new List<object>();await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))rows.Add(new{number=rd.GetInt32(0),code=rd.GetString(1),name=rd.GetString(2),quantity=rd.GetDecimal(3),cost=rd.GetDecimal(4),discount=rd.GetDecimal(5),tax=rd.GetDecimal(6),total=rd.GetDecimal(7),lot=rd.GetString(8)});
            return Results.Ok(rows);
        });
        group.MapGet("/stock/{id:guid}",async(Guid id,CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=Cmd(db,null,"SELECT Warehouse,Quantity FROM dbo.POS365_ProductStock WHERE ProductId=@id ORDER BY Warehouse",("@id",id));
            var rows=new List<object>();await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))rows.Add(new{warehouse=rd.GetString(0),quantity=rd.GetDecimal(1)});
            return Results.Ok(rows);
        });
    }
    internal static Task<IResult> Manual(string cs,PurchaseRegistrationApi.Request req,HttpContext ctx,CancellationToken ct,WebApplication app)=>Guard(async()=>{
        if(!string.IsNullOrWhiteSpace(req.DocumentKey)||req.Lines is null||req.Lines.Length is <1 or >1000||req.Lines.Any(x=>x is null||x.ProductId==Guid.Empty)||req.PaymentType is not ("Cash" or "Credit")||req.Currency is not ("CRC" or "USD")||req.IssuedAt==default||req.CreditDays<0||req.CreditDays>3650||req.ExchangeRate<=0||req.ExchangeRate>1000000||Math.Round(req.ExchangeRate,6)!=req.ExchangeRate||(req.Currency=="CRC"&&req.ExchangeRate!=1))throw new ArgumentException("Datos de compra invalidos.");
        var items=req.Lines.Select((x,i)=>{
            var qty=Positive(x.Quantity);var gross=Money(R(qty*Money(x.UnitCost)));var discount=Money(x.Discount);var net=Money(gross-discount);var tax=Money(x.Tax);
            return new Item(i+1,x.ProductId,qty,1,qty,gross,discount,net,tax,Money(net+tax),LotText(x.Lot));
        }).ToArray();
        var h=new Header(null,Text(req.SupplierId,50),Text(req.SupplierName,250),Text(req.Reference,100),req.IssuedAt,req.Currency,req.ExchangeRate,req.PaymentType,req.PaymentType=="Cash"?0:req.CreditDays,Text(req.Warehouse,100),0,Money(items.Sum(x=>x.Total)));
        await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
        await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var id=await Post(db,tx,h,items,ctx,ct);await tx.CommitAsync(ct);return Results.Ok(new{purchaseId=id,total=h.Total,warehouse=h.Warehouse});
    },app);
    internal static async Task<Guid> Post(SqlConnection db,SqlTransaction tx,Header h,Item[] items,HttpContext ctx,CancellationToken ct)
    {
        var id=Guid.NewGuid();
        await Run(db,tx,"UPDATE dbo.POS365_PurchaseSupplier SET SupplierName=@name WHERE SupplierId=@supplier; IF @@ROWCOUNT=0 INSERT dbo.POS365_PurchaseSupplier(SupplierId,SupplierName) VALUES(@supplier,@name);",ct,("@supplier",h.SupplierId),("@name",h.SupplierName));
        await Run(db,tx,"INSERT dbo.POS365_Purchase(PurchaseId,DocumentKey,SupplierId,SupplierName,Reference,IssuedAt,Currency,PaymentType,Total,CreatedBy,Warehouse,ExchangeRate,OtherCharges,CreditDays) VALUES(@id,@key,@supplier,@name,@reference,@date,@currency,@payment,@total,@user,@warehouse,@rate,@charges,@days)",ct,("@id",id),("@key",h.Key),("@supplier",h.SupplierId),("@name",h.SupplierName),("@reference",h.Reference),("@date",h.Date),("@currency",h.Currency),("@payment",h.Payment),("@total",h.Total),("@user",ctx.User.Identity?.Name??"Admin"),("@warehouse",h.Warehouse),("@rate",h.Rate),("@charges",h.Charges),("@days",h.Days));
        await InsertLines(db,tx,id,items,ct);
        foreach(var (product,qty,net,taxed) in Groups(items,h.Rate))
        {
            var previous=await UpdateStock(db,tx,product,h.Warehouse,qty,new CostChange(true,net,taxed),ct);
            await InsertMovement(db,tx,id,product,h.Warehouse,qty,net,taxed,previous,ct);
        }
        if(h.Payment=="Credit")await Run(db,tx,"INSERT dbo.POS365_PurchasePayable(PurchaseId,SupplierId,Currency,OriginalAmount,Balance,DueDate) VALUES(@id,@supplier,@currency,@total,@total,@due)",ct,("@id",id),("@supplier",h.SupplierId),("@currency",h.Currency),("@total",h.Total),("@due",h.Date.Date.AddDays(h.Days)));
        if(h.Key is not null)await Run(db,tx,"UPDATE dbo.POS365_PurchaseInbox SET Status=N'Registered' WHERE DocumentKey=@key AND Status=N'Pending'; IF @@ROWCOUNT<>1 THROW 51000,'XML no pendiente',1;",ct,("@key",h.Key));
        // Envío por WhatsApp (schema 31): the purchase copy is queued with it.
        await WhatsappApi.EnqueuePurchase(ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("WhatsApp"),db,tx,id,ct);
        return id;
    }
    static decimal JsonNumber(JsonNode? node)
    {
        if(node is null||string.IsNullOrWhiteSpace(node.ToString()))return 0;
        return decimal.Parse(node.ToString(),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture);
    }
    static JsonArray Fields(JsonNode? node) => node is JsonArray a?(JsonArray)a.DeepClone():new JsonArray();
    static void PutField(JsonArray array,string field,decimal value)
    {
        foreach(var entry in array.OfType<JsonArray>())if(entry.Count>=3&&entry[0]?.ToString()==field){entry[1]=value.ToString(CultureInfo.InvariantCulture);return;}
        array.Add(new JsonArray(JsonValue.Create(field),JsonValue.Create(value.ToString(CultureInfo.InvariantCulture)),null));
    }
    // The replacement cost to write with a stock change: Apply=false leaves it as it is; a null value leaves that field empty.
    internal readonly record struct CostChange(bool Apply,decimal? Net,decimal? Taxed);
    internal static async Task InsertLines(SqlConnection db,SqlTransaction tx,Guid id,Item[] items,CancellationToken ct)
    {
        foreach(var item in items.OrderBy(x=>x.ProductId).ThenBy(x=>x.Number))
            await Run(db,tx,"INSERT dbo.POS365_PurchaseLine(PurchaseId,LineNumber,ProductId,Quantity,UnitCost,Discount,Tax,Total,InvoiceQuantity,ConversionFactor,NetAmount,GrossAmount,Lot) VALUES(@id,@line,@product,@quantity,@cost,@discount,@tax,@total,@invoiceQty,@factor,@net,@gross,@lot)",ct,("@lot",item.Lot),("@id",id),("@line",item.Number),("@product",item.ProductId),("@quantity",item.Quantity),("@cost",Money(R(item.Gross/item.Quantity))),("@discount",item.Discount),("@tax",item.Tax),("@total",item.Total),("@invoiceQty",item.InvoiceQuantity),("@factor",item.Factor),("@net",item.Net),("@gross",item.Gross));
    }
    // One stock entry per article: quantity and unit cost in colones without and with VAT.
    internal static IEnumerable<(Guid Product,decimal Qty,decimal Net,decimal Taxed)> Groups(Item[] items,decimal rate)
    {
        foreach(var g in items.GroupBy(x=>x.ProductId).OrderBy(x=>x.Key))
        {
            // Only a Servicio can add up to zero or less (negative lines); it has no stock or cost to move.
            if(g.Sum(x=>x.Quantity)<=0&&g.Any(x=>x.Quantity<0))continue;
            var qty=Positive(g.Sum(x=>x.Quantity));
            yield return (g.Key,qty,Money(R(g.Sum(x=>x.Net)*rate/qty)),Money(R(g.Sum(x=>x.Total)*rate/qty)));
        }
    }
    internal static Task InsertMovement(SqlConnection db,SqlTransaction tx,Guid purchase,Guid product,string warehouse,decimal qty,decimal net,decimal taxed,(decimal? Net,decimal? Taxed)? previous,CancellationToken ct)=>
        Run(db,tx,"INSERT dbo.POS365_PurchaseStockMovement(PurchaseId,ProductId,Warehouse,Quantity,NetCostCRC,TaxedCostCRC,PreviousKnown,PreviousNetCostCRC,PreviousTaxedCostCRC) VALUES(@purchase,@id,@warehouse,@qty,@net,@taxed,@known,@pnet,@ptaxed)",ct,
            ("@purchase",purchase),("@id",product),("@warehouse",warehouse),("@qty",qty),("@net",net),("@taxed",taxed),("@known",previous is null?null:true),("@pnet",previous?.Net),("@ptaxed",previous?.Taxed));
    static decimal? FieldNumber(JsonArray array,string field)
    {
        foreach(var entry in array.OfType<JsonArray>())
            if(entry.Count>=2&&entry[0]?.ToString()==field&&decimal.TryParse(entry[1]?.ToString(),NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var value))return value;
        return null;
    }
    static void SetField(JsonArray array,string field,decimal? value)
    {
        if(value is decimal v){PutField(array,field,v);return;}
        foreach(var entry in array.OfType<JsonArray>())if(entry.Count>=2&&entry[0]?.ToString()==field)entry[1]="";
    }
    // Tipo y estado → Servicio checked (General field "tipo", value "Servicio").
    internal static bool IsService(JsonArray general)=>general.OfType<JsonArray>().Any(x=>x.Count>=3&&x[0]?.ToString()=="tipo"&&x[1]?.ToString()=="Servicio"&&x[2] is JsonValue v&&v.TryGetValue<bool>(out var on)&&on);
    // SQL test of the same rule, for the stock lists and reports (p = POS365_Product).
    internal const string ServiceSql="EXISTS(SELECT 1 FROM dbo.POS365_ProductField sf WHERE sf.ProductId=p.ProductId AND sf.Section=N'General' AND sf.FieldName=N'tipo' AND sf.FieldValue=N'Servicio' AND sf.IsChecked=1)";
    // Adds qty (negative takes stock out) to the article in the warehouse and returns the replacement cost it had before.
    internal static async Task<(decimal? Net,decimal? Taxed)> UpdateStock(SqlConnection db,SqlTransaction tx,Guid product,string warehouse,decimal qty,CostChange cost,CancellationToken ct)
    {
        JsonObject source;JsonArray general,costs;string prices,other;
        await using(var cmd=Cmd(db,tx,"SELECT p.SourceJson,e.GeneralJson,e.CostsJson,e.PricesJson,e.OtherJson FROM dbo.POS365_Product p WITH(UPDLOCK,HOLDLOCK) LEFT JOIN dbo.POS365_ProductExtended e ON e.ProductId=p.ProductId WHERE p.ProductId=@id",("@id",product)))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
        {
            if(!await rd.ReadAsync(ct))throw new ArgumentException("Articulo no encontrado.");
            source=JsonNode.Parse(rd.GetString(0)) as JsonObject??new JsonObject();
            general=rd.IsDBNull(1)?Fields((source["details"] as JsonObject)?["general"]):Fields(JsonNode.Parse(rd.GetString(1)));
            costs=rd.IsDBNull(2)?Fields((source["details"] as JsonObject)?["costs"]):Fields(JsonNode.Parse(rd.GetString(2)));
            prices=rd.IsDBNull(3)?((source["details"] as JsonObject)?["prices"]?.ToJsonString()??"[]"):rd.GetString(3);
            other=rd.IsDBNull(4)?"{}":rd.GetString(4);
        }
        // A Servicio never has stock: its purchases, invoices and returns are recorded as movements only
        // (FMG → Servicios) and the warehouses are not touched.
        var service=IsService(general);
        var stocks=new Dictionary<string,decimal>(StringComparer.OrdinalIgnoreCase);
        if(!service)
        {
        await using(var cmd=Cmd(db,tx,"SELECT Warehouse,Quantity FROM dbo.POS365_ProductStock WITH(UPDLOCK,HOLDLOCK) WHERE ProductId=@id",("@id",product)))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))stocks.Add(rd.GetString(0),rd.GetDecimal(1));
        if(stocks.Count==0)
        {
            if(source["stockByWarehouse"] is JsonObject existing)
                foreach(var entry in existing){var amount=JsonNumber(entry.Value);if(R(amount)!=amount)throw new ArgumentException("Existencia inicial con precision no soportada.");stocks.Add(Text(entry.Key,100),amount);}
            var field=general.OfType<JsonArray>().FirstOrDefault(x=>x.Count>=2&&x[0]?.ToString()=="disponible");
            var recorded=field is not null&&!string.IsNullOrWhiteSpace(field[1]?.ToString())?field[1]:source["availableStock"];
            if(recorded is not null&&!string.IsNullOrWhiteSpace(recorded.ToString())&&JsonNumber(recorded)!=stocks.Values.Sum())throw new ArgumentException("Distribuya la existencia inicial del articulo "+product+" por bodega.");
            foreach(var entry in stocks)await Run(db,tx,"INSERT dbo.POS365_ProductStock(ProductId,Warehouse,Quantity) VALUES(@id,@warehouse,@qty)",ct,("@id",product),("@warehouse",entry.Key),("@qty",entry.Value));
        }
        var actualWarehouse=stocks.Keys.FirstOrDefault(x=>string.Equals(x,warehouse,StringComparison.OrdinalIgnoreCase))??warehouse;
        stocks[actualWarehouse]=stocks.GetValueOrDefault(actualWarehouse)+qty;
        await Run(db,tx,"UPDATE dbo.POS365_ProductStock SET Quantity=@qty WHERE ProductId=@id AND Warehouse=@warehouse; IF @@ROWCOUNT=0 INSERT dbo.POS365_ProductStock(ProductId,Warehouse,Quantity) VALUES(@id,@warehouse,@qty);",ct,("@id",product),("@warehouse",actualWarehouse),("@qty",stocks[actualWarehouse]));
        }
        var previous=(FieldNumber(costs,"crc_reposicion"),FieldNumber(costs,"crc_reposicion_con_iva"));
        if(cost.Apply){SetField(costs,"crc_reposicion",cost.Net);SetField(costs,"crc_reposicion_con_iva",cost.Taxed);}
        if(!service)
        {
            var sum=stocks.Values.Sum();PutField(general,"disponible",sum);
            var stockJson=new JsonObject();foreach(var entry in stocks)stockJson[entry.Key]=entry.Value;
            source["stockByWarehouse"]=stockJson;source["availableStock"]=sum;
        }
        var details=source["details"] as JsonObject;if(details is null){details=new JsonObject();source["details"]=details;}
        details["general"]=general.DeepClone();details["costs"]=costs.DeepClone();
        await Run(db,tx,"UPDATE dbo.POS365_Product SET SourceJson=@source,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id; UPDATE dbo.POS365_ProductExtended SET GeneralJson=@general,CostsJson=@costs,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id; IF @@ROWCOUNT=0 INSERT dbo.POS365_ProductExtended(ProductId,GeneralJson,CostsJson,PricesJson,OtherJson) VALUES(@id,@general,@costs,@prices,@other); DELETE dbo.POS365_ProductField WHERE ProductId=@id AND Section IN(N'General',N'Costos');",ct,("@id",product),("@source",source.ToJsonString()),("@general",general.ToJsonString()),("@costs",costs.ToJsonString()),("@prices",prices),("@other",other));
        var rows=new List<(string Section,int Index,string Name,string Value,bool? Checked)>();
        foreach(var (section,fields) in new[]{("General",general),("Costos",costs)})
            for(var i=0;i<fields.Count;i++)
            {
                if(fields[i] is not JsonArray f||f.Count<3||string.IsNullOrWhiteSpace(f[0]?.ToString()))throw new ArgumentException("Campos de articulo invalidos.");
                bool? check=f[2] is JsonValue v&&v.TryGetValue<bool>(out var b)?b:null;
                rows.Add((section,i,f[0]!.ToString(),f[1]?.ToString()??"",check));
            }
        await CatalogApi.InsertFields(db,tx,product,rows,ct);
        return previous;
    }
}
