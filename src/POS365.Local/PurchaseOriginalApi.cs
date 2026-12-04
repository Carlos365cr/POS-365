using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

// Compras with the screen of version 1.97 (schema 34), part 1: new purchases.
// GET /products gives the articles in the shape that screen reads (codes, CABYS, Precio 1, costs, units per box,
// stock by warehouse), searched in SQL instead of a catalog kept in the browser. POST saves the document the screen
// builds: the server checks the supplier, the lines and their amounts, gives the consecutive (C-00001), posts the
// stock, the replacement cost and the CXP balance through PurchasePosting, and keeps the complete document so
// Compras registradas, the PDF and Envío por Gmail show it as it was entered. GET lists the saved documents
// (purchases entered by Cargas XML -> Ingresar compras are shown too, built from their SQL lines).
internal static partial class PurchaseOriginalApi
{
    static readonly Dictionary<string,int> Credits=new(){["Contado"]=0,["8 días"]=8,["15 días"]=15,["30 días"]=30,["60 días"]=60};
    static readonly string[] HeavyKeys=["image","images","photo","photos","imagen","imagenes","foto","fotos"];
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")] private static partial Regex Day();

    static SqlCommand Cmd(SqlConnection db,SqlTransaction? tx,string sql,params (string Name,object? Value)[] args)
    {
        var c=new SqlCommand(sql,db,tx);
        foreach(var (name,value) in args)c.Parameters.AddWithValue(name,value??DBNull.Value);
        return c;
    }
    static string Iso(DateTime utc)=>DateTime.SpecifyKind(utc,DateTimeKind.Utc).ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
    static JsonArray Array(SqlDataReader rd,int i){if(rd.IsDBNull(i))return [];try{return JsonNode.Parse(rd.GetString(i)) as JsonArray??[];}catch(JsonException){return [];}}
    static string Str(JsonNode? n)=>n is JsonValue v&&v.GetValueKind()==JsonValueKind.String?v.GetValue<string>():"";
    static bool Bool(JsonNode? n)=>n is JsonValue v&&v.GetValueKind()==JsonValueKind.True;
    static double? Number(JsonNode? n)=>n is JsonValue v&&v.GetValueKind()==JsonValueKind.Number?double.Parse(v.ToJsonString(),CultureInfo.InvariantCulture):null;
    static long Cents(JsonNode? n,string what)
    {
        if(n is JsonValue v&&v.GetValueKind()==JsonValueKind.Number&&long.TryParse(v.ToJsonString(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var c)&&Math.Abs(c)<=100_000_000_000_000)return c;
        throw new ArgumentException("Revise el monto "+what+".");
    }

    // The article as the 1.97 screen keeps it in its catalog.
    static async Task<List<JsonObject>> Products(SqlConnection db,string filter,(string,object?)[] args,CancellationToken ct)
    {
        var list=new List<JsonObject>();
        await using var cmd=Cmd(db,null,"""
            SELECT TOP(100) p.ProductId,p.Code,p.Barcode,p.Name,p.Cabys,p.IncludesVAT,p.SourceJson,e.GeneralJson,e.CostsJson,e.PricesJson,r.Amount,r.Currency,
              CAST((SELECT i.Identifier AS c FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId ORDER BY i.Identifier FOR XML PATH(''),TYPE) AS nvarchar(max)),
              CAST((SELECT s.Warehouse AS w,s.Quantity AS q FROM dbo.POS365_ProductStock s WHERE s.ProductId=p.ProductId FOR XML PATH('s'),TYPE) AS nvarchar(max))
            FROM dbo.POS365_Product p
            LEFT JOIN dbo.POS365_ProductExtended e ON e.ProductId=p.ProductId
            LEFT JOIN dbo.POS365_ProductPrice r ON r.ProductId=p.ProductId AND r.ListNumber=0
            """+" "+filter,args);
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        while(await rd.ReadAsync(ct))
        {
            JsonObject o;
            try{o=JsonNode.Parse(rd.GetString(6)) as JsonObject??[];}catch(JsonException){o=[];}
            foreach(var key in HeavyKeys)o.Remove(key);
            var id=rd.GetGuid(0).ToString();
            o["id"]=id;o["sqlId"]=id;o["code"]=rd.GetString(1);o["barcode"]=rd.GetString(2);o["name"]=rd.GetString(3);o["cabys"]=rd.GetString(4);o["includesVAT"]=rd.GetBoolean(5);
            if(rd.IsDBNull(10))o.Remove("price");else o["price"]=(double)rd.GetDecimal(10);
            o["currency"]=rd.IsDBNull(11)?(Str(o["currency"]) is {Length:>0} c?c:"Colón"):rd.GetString(11);
            if(!rd.IsDBNull(12))o["codes"]=new JsonArray(System.Xml.Linq.XElement.Parse("<r>"+rd.GetString(12)+"</r>").Elements("c").Select(x=>(JsonNode?)JsonValue.Create(x.Value)).ToArray());
            o["details"]=new JsonObject{["general"]=Array(rd,7),["costs"]=Array(rd,8),["prices"]=Array(rd,9)};
            if(!rd.IsDBNull(13))
            {
                var stock=new JsonObject();double sum=0;
                foreach(var s in System.Xml.Linq.XElement.Parse("<r>"+rd.GetString(13)+"</r>").Elements("s"))
                {
                    var q=double.Parse(s.Element("q")!.Value,CultureInfo.InvariantCulture);stock[s.Element("w")!.Value]=q;sum+=q;
                }
                o["stockByWarehouse"]=stock;o["availableStock"]=sum;
            }
            list.Add(o);
        }
        return list;
    }

    // A purchase entered by Cargas XML -> Ingresar compras, in the shape of a 1.97 document.
    static async Task<JsonObject?> Built(SqlConnection db,Guid id,CancellationToken ct)
    {
        var (d,_,_,_)=await WhatsappApi.PurchaseDocument(db,null,id,ct);
        if(d is null)return null;
        await using var cmd=Cmd(db,null,"SELECT CreatedAt,PaymentType,CreditDays FROM dbo.POS365_Purchase WHERE PurchaseId=@id",("@id",id));
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(await rd.ReadAsync(ct))
        {
            d["date"]=Iso(rd.GetDateTime(0));
            d["credit"]=rd.GetString(1)=="Credit"?rd.GetInt32(2)+" días":"Contado";
        }
        d["documentKind"]="purchase";d["sequence"]=Str(d["invoice"]);d["receivedDate"]=d["invoiceDate"]?.DeepClone();d["currency"]=Str(d["currency"])=="USD"?"Dólar":"Colón";
        d["comment"]="Ingresada desde Cargas XML";d["status"]="active";
        return d;
    }
    internal static async Task<(JsonObject Document,string Version)?> Saved(SqlConnection db,Guid id,CancellationToken ct)
    {
        await using var cmd=Cmd(db,null,"SELECT Payload FROM dbo.POS365_PurchaseRecord WHERE PurchaseId=@id",("@id",id));
        if(await cmd.ExecuteScalarAsync(ct) is not string payload||JsonNode.Parse(payload) is not JsonObject d)return null;
        return (d,Str(d["modifiedAt"]) is {Length:>0} m?m:Str(d["date"]));
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/purchases/original").RequireAuthorization(p=>p.RequireRole("Admin"));
        group.MapGet("/products",async(string? code,string? q,CancellationToken ct)=>{
            code=code?.Trim()??"";q=q?.Trim()??"";
            if(code.Length>100||q.Length>100)return Results.BadRequest(new{error="Búsqueda demasiado larga."});
            if(code.Length==0&&q.Length==0)return Results.Ok(new{items=System.Array.Empty<object>()});
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            const string exact="""
                (p.Code=@v OR p.Barcode=@v OR EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId AND i.Identifier=@v)
                 OR EXISTS(SELECT 1 FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'referencia' AND f.FieldValue=@v))
                """;
            var items=code.Length>0
                ?await Products(db,"WHERE "+exact+" ORDER BY p.Code",[("@v",code)],ct)
                :await Products(db,"WHERE CHARINDEX(@v,p.Name)>0 OR "+exact+" ORDER BY CASE WHEN "+exact+" THEN 0 ELSE 1 END,p.Name",[("@v",q)],ct);
            return Results.Ok(new{items});
        });
        group.MapGet("",async(CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            var rows=new List<(Guid Id,string? Payload)>();
            await using(var cmd=Cmd(db,null,"SELECT TOP(2000) p.PurchaseId,r.Payload FROM dbo.POS365_Purchase p LEFT JOIN dbo.POS365_PurchaseRecord r ON r.PurchaseId=p.PurchaseId ORDER BY p.CreatedAt"))
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))rows.Add((rd.GetGuid(0),rd.IsDBNull(1)?null:rd.GetString(1)));
            var records=new JsonArray();
            foreach(var (id,payload) in rows)
            {
                var d=payload is not null?JsonNode.Parse(payload) as JsonObject:await Built(db,id,ct);
                if(d is not null)records.Add(d);
            }
            return Results.Ok(new{records});
        });
        group.MapPost("",async(HttpContext ctx,CancellationToken ct)=>{
            if(ctx.Request.ContentLength>4_000_000)return Results.BadRequest(new{error="La compra es demasiado grande."});
            JsonObject? record;
            try{record=await JsonNode.ParseAsync(ctx.Request.Body,cancellationToken:ct) as JsonObject;}catch(JsonException){record=null;}
            if(record is null)return Results.BadRequest(new{error="Compra inválida."});
            try{return Results.Ok(new{record=await Save(cs,record,ctx,ct)});}
            catch(ArgumentException ex){return Results.BadRequest(new{error=ex.Message});}
            catch(SqlException ex) when(ex.Number is 2601 or 2627){return Results.Conflict(new{error="Factura ya existe para este proveedor. Revise Compras registradas."});}
            catch(SqlException ex){app.Logger.LogError(ex,"Error SQL guardando compra");return Results.Json(new{error="No se pudo confirmar la compra en SQL Server. No se guardó nada."},statusCode:500);}
        });
    }

    static async Task<JsonObject> Save(string cs,JsonObject record,HttpContext ctx,CancellationToken ct)
    {
        await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
        await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var saved=await Save(db,tx,record,ctx,ct);
        await tx.CommitAsync(ct);
        return saved;
    }
    internal static async Task<JsonObject> Save(SqlConnection db,SqlTransaction tx,JsonObject record,HttpContext ctx,CancellationToken ct)
    {
        // Part 1 covers new purchases typed or searched on the screen.
        if(Str(record["documentKind"])!="purchase")throw new ArgumentException("Las devoluciones llegan en la parte 2. No se guardó nada.");
        if(record["xmlDocument"] is not null)throw new ArgumentException("Por ahora las compras con XML se ingresan desde Cargas XML → Ingresar compras. No se guardó nada.");
        if(record["orderSequence"] is JsonNode order&&order.GetValueKind()!=JsonValueKind.Null)throw new ArgumentException("Las órdenes de compra llegan en la parte 2. No se guardó nada.");
        if(record["changeHistory"] is not null||record["modifiedAt"] is not null)throw new ArgumentException("La modificación de compras llega en la parte 2. No se guardó nada.");
        var invoice=Str(record["invoice"]).Trim();
        if(invoice.Length is 0 or >100)throw new ArgumentException("Revise el número de factura (máximo 100 caracteres).");
        var invoiceDate=Str(record["invoiceDate"]);var received=Str(record["receivedDate"]);
        foreach(var day in new[]{invoiceDate,received})
            if(!Day().IsMatch(day)||!DateOnly.TryParseExact(day,"yyyy-MM-dd",out _))throw new ArgumentException("Completá Fecha de factura y Fecha recibido.");
        var warehouse=Str(record["warehouse"]).Trim();
        if(warehouse.Length is 0 or >100)throw new ArgumentException("Seleccione la bodega.");
        if(Str(record["currency"])!="Colón")throw new ArgumentException("El procesamiento está habilitado en colones.");
        if(!Credits.TryGetValue(Str(record["credit"]),out var days))throw new ArgumentException("Seleccione el tipo de crédito.");
        if(Str(record["comment"]).Length>300)throw new ArgumentException("El comentario supera 300 caracteres.");
        var supplierId=Str((record["supplier"] as JsonObject)?["id"]);
        if(record["lines"] is not JsonArray lines||lines.Count is 0 or >1000)throw new ArgumentException("Agregá al menos un artículo con cantidad y costo.");

        // The supplier must be an active supplier saved in Contactos.
        JsonObject supplier;
        await using(var read=Cmd(db,tx,"SELECT Code,Name,Cedula,RecordJson FROM dbo.POS365_Contact WHERE ContactId=@id AND IsSupplier=1 AND IsActive=1 AND Status='saved'",("@id",supplierId)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
        {
            if(!await rd.ReadAsync(ct))throw new ArgumentException("Seleccioná un proveedor activo guardado en Contactos.");
            var email="";
            if(JsonNode.Parse(rd.GetString(3)) is JsonObject c&&c["fields"] is JsonArray fields)
                foreach(var f in fields)if(f is JsonArray field&&field.Count>1&&Str(field[0])=="correo"){email=Str(field[1]);break;}
            supplier=new JsonObject{["id"]=supplierId,["cedula"]=rd.GetString(2),["code"]=rd.GetString(0),["name"]=rd.GetString(1),["email"]=email};
        }
        var supplierKey=Regex.Replace(Str(supplier["cedula"]),@"[\s-]","") is {Length:>0} cedula?cedula:supplierId;
        if(supplierKey.Length>50)throw new ArgumentException("La cédula del proveedor es demasiado larga.");

        // Each line: its article in SQL and amounts that add up the way the screen calculates them.
        var items=new List<PurchasePosting.Item>();long subtotal=0,discount=0,charges=0,vat=0,total=0;var number=0;
        foreach(var node in lines)
        {
            number++;
            if(node is not JsonObject line)throw new ArgumentException("Línea "+number+" inválida.");
            if(!Guid.TryParse(Str(line["lotProductKey"]),out var product))throw new ArgumentException("Línea "+number+": el código no corresponde a un artículo de SQL.");
            await using(var exists=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_Product WHERE ProductId=@id",("@id",product)))
                if((int)(await exists.ExecuteScalarAsync(ct))! == 0)throw new ArgumentException("Línea "+number+": el artículo ya no existe en SQL.");
            var qty=Number(line["quantity"]);var cost=Number(line["cost"]);var d1=Number(line["discount1"])??0;var d2=Number(line["discount2"])??0;var rate=Number(line["vatRate"]);
            if(qty is not > 0||qty>1_000_000_000||cost is not >= 0||d1 is < 0 or > 100||d2 is < 0 or > 100||rate is not (>= 0 and <= 1))throw new ArgumentException("Línea "+number+": revisá cantidad, costo, descuentos y tarifa de IVA.");
            long s=Cents(line["subtotalCents"],"subtotal"),dc=Cents(line["discountCents"],"de descuento"),oc=Cents(line["otherChargesCents"],"de otros cargos"),tax=Cents(line["vatCents"],"de IVA"),t=Cents(line["totalCents"],"total");
            // Same formula as calculatePurchaseLine; one cent of margin for the browser's rounding.
            var es=Math.Round((decimal)qty!.Value*(decimal)cost!.Value*100m,MidpointRounding.AwayFromZero);
            var e1=Math.Round(s*(decimal)d1/100m,MidpointRounding.AwayFromZero);var e2=Math.Round((s-e1)*(decimal)d2/100m,MidpointRounding.AwayFromZero);
            var et=Math.Round((s-dc+oc)*(decimal)rate!.Value,MidpointRounding.AwayFromZero);
            if(s<0||dc<0||oc<0||tax<0||Math.Abs(es-s)>1||Math.Abs(e1+e2-dc)>1||Math.Abs(et-tax)>1||t!=s-dc+oc+tax||s-dc<0)
                throw new ArgumentException("Línea "+number+": los montos no coinciden. Revisá costo sin IVA, descuentos, OC y tarifa.");
            var lot=Str(line["lot"]).Trim();if(lot.Length>100)throw new ArgumentException("El lote debe tener como máximo 100 caracteres.");
            var q=Math.Round((decimal)qty.Value,5);
            items.Add(new(number,product,q,1,q,s/100m,dc/100m,(s-dc+oc)/100m,tax/100m,t/100m,lot));
            subtotal+=s;discount+=dc;charges+=oc;vat+=tax;total+=t;
        }
        if(Cents(record["totalCents"],"total de la compra")!=total||Cents(record["subtotalCents"],"subtotal")!=subtotal||Cents(record["discountCents"],"de descuento")!=discount
           ||Cents(record["otherChargesCents"],"de otros cargos")!=charges||Cents(record["vatCents"],"de IVA")!=vat)
            throw new ArgumentException("Los totales de la compra no coinciden con sus líneas.");

        // Consecutive of the screen, given here so two people never get the same one.
        int next=1;
        await using(var seq=Cmd(db,tx,"SELECT [Sequence] FROM dbo.POS365_PurchaseRecord WITH(UPDLOCK,HOLDLOCK) WHERE Kind='purchase'"))
        await using(var rd=await seq.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))if(int.TryParse(rd.GetString(0).Replace("C-",""),out var n)&&n>=next)next=n+1;
        if(next>999_999_999)throw new ArgumentException("Se agotaron los consecutivos.");
        var sequence="C-"+next.ToString("D5",CultureInfo.InvariantCulture);

        var issued=new DateTimeOffset(DateOnly.ParseExact(invoiceDate,"yyyy-MM-dd").ToDateTime(TimeOnly.MinValue),TimeSpan.FromHours(-6));
        var h=new PurchasePosting.Header(null,supplierKey,Str(supplier["name"]) is {Length:>250} name?name[..250]:Str(supplier["name"]),invoice,issued,"CRC",1,days==0?"Cash":"Credit",days,warehouse,0,total/100m);
        var id=await PurchasePosting.Post(db,tx,h,items.ToArray(),ctx,ct);
        DateTime created;
        await using(var read=Cmd(db,tx,"SELECT CreatedAt FROM dbo.POS365_Purchase WHERE PurchaseId=@id",("@id",id)))created=(DateTime)(await read.ExecuteScalarAsync(ct))!;
        record["id"]=id.ToString();record["sequence"]=sequence;record["date"]=Iso(created);
        record["systemDate"]=created.AddHours(-6).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
        record["supplier"]=supplier;record["invoice"]=invoice;record["status"]="active";record["inventoryPostingVersion"]=1;
        record.Remove("articleEffects");
        await using(var save=Cmd(db,tx,"INSERT dbo.POS365_PurchaseRecord(PurchaseId,Kind,[Sequence],Payload,CreatedBy) VALUES(@id,'purchase',@sequence,@payload,@user)",
            ("@id",id),("@sequence",sequence),("@payload",record.ToJsonString()),("@user",ctx.User.Identity?.Name??"")))
            await save.ExecuteNonQueryAsync(ct);
        return record;
    }
}
