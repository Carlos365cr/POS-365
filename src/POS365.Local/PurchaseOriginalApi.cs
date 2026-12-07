using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

// Compras with the screen of version 1.97 (schemas 34 and 35): purchases, returns (D-00001), Modificación and Exclusión.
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
    // Bonif.: units the supplier gives free with a purchase line. They enter stock with the paid quantity and lower
    // the unit cost; the line amounts (what the invoice charges) do not change. Kept as "bonus" in the line.
    static decimal Bonus(JsonObject line,int number)
    {
        if(line["bonus"] is null)return 0;
        var b=Number(line["bonus"]);
        if(b is not (>= 0 and <= 1_000_000_000))throw new ArgumentException("Línea "+number+": revisá la bonificación (Bonif.).");
        return Math.Round((decimal)b.Value,5);
    }
    static long Cents(JsonNode? n,string what)
    {
        if(n is JsonValue v&&v.GetValueKind()==JsonValueKind.Number&&long.TryParse(v.ToJsonString(),NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var c)&&Math.Abs(c)<=100_000_000_000_000)return c;
        throw new ArgumentException("Revise el monto "+what+".");
    }

    // The article as the 1.97 screen keeps it in its catalog.
    internal static async Task<List<JsonObject>> Products(SqlConnection db,string filter,(string,object?)[] args,CancellationToken ct,int top=100)
    {
        var list=new List<JsonObject>();
        await using var cmd=Cmd(db,null,"SELECT TOP("+top+") "+"""
            p.ProductId,p.Code,p.Barcode,p.Name,p.Cabys,p.IncludesVAT,p.SourceJson,e.GeneralJson,e.CostsJson,e.PricesJson,r.Amount,r.Currency,
              CAST((SELECT i.Identifier AS c FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId ORDER BY i.Identifier FOR XML PATH(''),TYPE) AS nvarchar(max)),
              CAST((SELECT s.Warehouse AS w,s.Quantity AS q FROM dbo.POS365_ProductStock s WHERE s.ProductId=p.ProductId AND NOT EXISTS(SELECT 1 FROM dbo.POS365_ProductField sf WHERE sf.ProductId=p.ProductId AND sf.Section=N'General' AND sf.FieldName=N'tipo' AND sf.FieldValue=N'Servicio' AND sf.IsChecked=1) FOR XML PATH('s'),TYPE) AS nvarchar(max)),
              (SELECT TOP(1) ps.SupplierName FROM dbo.POS365_ProductField f JOIN dbo.POS365_PurchaseSupplier ps ON ps.SupplierId=f.FieldValue WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'proveedor')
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
            // Name of the supplier of the old list (CSV-… key), so an XML from that supplier finds its articles.
            if(!rd.IsDBNull(14))o["sqlSupplierName"]=rd.GetString(14);
            list.Add(o);
        }
        return list;
    }

    // A purchase entered by Cargas XML -> Ingresar compras, in the shape of a 1.97 document.
    internal static async Task<JsonObject?> Built(SqlConnection db,Guid id,CancellationToken ct)
    {
        var (d,_,_,_)=await WhatsappApi.PurchaseDocument(db,null,id,ct);
        if(d is null)return null;
        await using var cmd=Cmd(db,null,"SELECT CreatedAt,PaymentType,CreditDays,Status,AnnulledAt FROM dbo.POS365_Purchase WHERE PurchaseId=@id",("@id",id));
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(await rd.ReadAsync(ct))
        {
            d["date"]=Iso(rd.GetDateTime(0));
            d["credit"]=rd.GetString(1)=="Credit"?rd.GetInt32(2)+" días":"Contado";
            d["status"]=rd.GetString(3);
            if(!rd.IsDBNull(4))d["annulledAt"]=Iso(rd.GetDateTime(4));
        }
        d["documentKind"]="purchase";d["sequence"]=Str(d["invoice"]);d["receivedDate"]=d["invoiceDate"]?.DeepClone();d["currency"]=Str(d["currency"])=="USD"?"Dólar":"Colón";
        d["comment"]="Ingresada desde Cargas XML";
        return d;
    }
    static string Version(JsonObject d)=>Str(d["modifiedAt"]) is {Length:>0} m?m:Str(d["date"]);
    internal static async Task<(JsonObject Document,string Version)?> Saved(SqlConnection db,Guid id,CancellationToken ct)
    {
        await using var cmd=Cmd(db,null,"SELECT Payload FROM dbo.POS365_PurchaseRecord WHERE PurchaseId=@id UNION ALL SELECT Payload FROM dbo.POS365_PurchaseReturn WHERE ReturnId=@id",("@id",id));
        if(await cmd.ExecuteScalarAsync(ct) is not string payload||JsonNode.Parse(payload) is not JsonObject d)return null;
        return (d,Version(d));
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/purchases/original").RequireAuthorization(p=>p.RequireRole("Admin"));
        // Seleccione un archivo (schema 54): each file goes up before Procesar and waits without a document until the
        // purchase is saved (then it carries the document's id, type and number).
        group.MapPost("/attachments",async(HttpContext ctx,CancellationToken ct)=>{
            if(!ctx.Request.HasFormContentType||ctx.Request.ContentLength>30_000_000)return Results.BadRequest(new{error="El archivo supera 25 MB."});
            var form=await ctx.Request.ReadFormAsync(ct);
            var file=form.Files.GetFile("file");
            if(file is null||file.Length==0)return Results.BadRequest(new{error="Seleccione un archivo."});
            if(file.Length>25_000_000)return Results.BadRequest(new{error="El archivo "+file.FileName+" supera 25 MB."});
            var name=Path.GetFileName(file.FileName??"").Trim();if(name.Length==0)name="archivo";if(name.Length>200)name=name[^200..];
            var type=(file.ContentType??"").Trim();if(type.Length is 0 or >150)type="application/octet-stream";
            using var content=new MemoryStream();await file.CopyToAsync(content,ct);
            var id=Guid.NewGuid();var user=ctx.User.Identity?.Name??"";
            return await Guard(app,async()=>{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var cmd=Cmd(db,null,"""
                    DELETE dbo.POS365_PurchaseAttachment WHERE DocumentId IS NULL AND CreatedAt<DATEADD(day,-2,SYSUTCDATETIME());
                    INSERT dbo.POS365_PurchaseAttachment(AttachmentId,FileName,ContentType,Size,Content,CreatedBy) VALUES(@id,@name,@type,@size,@content,@user);
                    """,("@id",id),("@name",name),("@type",type),("@size",(int)content.Length),("@content",content.ToArray()),("@user",user));
                cmd.Parameters["@content"].SqlDbType=SqlDbType.VarBinary;
                await cmd.ExecuteNonQueryAsync(ct);
                return Results.Ok(new{id=id.ToString(),name,type,size=content.Length});
            });
        });
        // Descargar in Consulta: the file exactly as it was chosen, its name starting with the document number.
        group.MapGet("/attachments/{id}",async(string id,CancellationToken ct)=>{
            if(!Guid.TryParse(id,out var key))return Results.NotFound();
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            await using var cmd=Cmd(db,null,"SELECT FileName,ContentType,Content,DocumentNumber FROM dbo.POS365_PurchaseAttachment WHERE AttachmentId=@id AND DocumentId IS NOT NULL",("@id",key));
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            if(!await rd.ReadAsync(ct))return Results.NotFound(new{error="El archivo ya no existe."});
            return Results.File((byte[])rd[2],rd.GetString(1),AttachmentName(rd.IsDBNull(3)?"":rd.GetString(3),rd.GetString(0)));
        });
        group.MapGet("/products",async(string? code,string? q,string? ids,CancellationToken ct)=>{
            code=code?.Trim()??"";q=q?.Trim()??"";ids=ids?.Trim()??"";
            if(code.Length>100||q.Length>100||ids.Length>40_000)return Results.BadRequest(new{error="Búsqueda demasiado larga."});
            await using var db=new SqlConnection(cs);
            // The articles of a saved purchase, by their SQL id, when it is opened for Modificación.
            if(ids.Length>0)
            {
                var list=new List<Guid>();
                foreach(var part in ids.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries))
                    if(Guid.TryParse(part,out var g)&&!list.Contains(g))list.Add(g);
                if(list.Count is 0 or >1000)return Results.BadRequest(new{error="Artículos inválidos."});
                await db.OpenAsync(ct);
                var found=new List<JsonObject>();
                foreach(var chunk in list.Chunk(100))
                    found.AddRange(await Products(db,"WHERE p.DeletedAt IS NULL AND p.ProductId IN("+string.Join(",",chunk.Select((_,i)=>"@g"+i))+")",chunk.Select((g,i)=>("@g"+i,(object?)g)).ToArray(),ct));
                return Results.Ok(new{items=found});
            }
            if(code.Length==0&&q.Length==0)return Results.Ok(new{items=System.Array.Empty<object>()});
            await db.OpenAsync(ct);
            // One indexed search per kind of code, joined with UNION: OR across the tables read every article (seconds).
            const string exact="""
                p.ProductId IN(SELECT ProductId FROM dbo.POS365_Product WHERE Code=@v UNION SELECT ProductId FROM dbo.POS365_Product WHERE Barcode=@v
                 UNION SELECT ProductId FROM dbo.POS365_ProductIdentifier WHERE Identifier=@v
                 UNION SELECT ProductId FROM dbo.POS365_ProductField WHERE Section=N'General' AND FieldName=N'referencia' AND FieldValue=@v)
                """;
            var items=code.Length>0
                ?await Products(db,"WHERE p.DeletedAt IS NULL AND "+exact+" ORDER BY p.Code",[("@v",code)],ct)
                :await Products(db,"WHERE p.DeletedAt IS NULL AND (CHARINDEX(@v,p.Name)>0 OR "+exact+") ORDER BY CASE WHEN "+exact+" THEN 0 ELSE 1 END,p.Name",[("@v",q)],ct);
            return Results.Ok(new{items});
        });
        // Archivo… (Excel): the articles of every code of the sheet in one request, before the rows are matched.
        group.MapPost("/products/lookup",async(Lookup req,CancellationToken ct)=>{
            var codes=(req.Codes??[]).Select(c=>c?.Trim()??"").Where(c=>c.Length is > 0 and <= 100).Distinct().ToList();
            if(codes.Count>2000)return Results.BadRequest(new{error="El Excel tiene demasiados códigos."});
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            var found=new List<JsonObject>();var seen=new HashSet<string>();
            foreach(var chunk in codes.Chunk(50))
            {
                var names=string.Join(",",chunk.Select((_,i)=>"@c"+i));
                // UNION of indexed searches instead of OR across tables: about 0.3 s instead of 5 s per 50 codes.
                var filter="WHERE p.DeletedAt IS NULL AND p.ProductId IN(SELECT ProductId FROM dbo.POS365_Product WHERE Code IN("+names+") UNION SELECT ProductId FROM dbo.POS365_Product WHERE Barcode IN("+names+")"+
                    " UNION SELECT ProductId FROM dbo.POS365_ProductIdentifier WHERE Identifier IN("+names+")"+
                    " UNION SELECT ProductId FROM dbo.POS365_ProductField WHERE Section=N'General' AND FieldName=N'referencia' AND FieldValue IN("+names+"))";
                foreach(var item in await Products(db,filter,chunk.Select((c,i)=>("@c"+i,(object?)c)).ToArray(),ct,1000))
                    if(seen.Add(Str(item["id"])))found.Add(item);
            }
            return Results.Ok(new{items=found});
        });
        group.MapGet("",async(CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            var rows=new List<(Guid Id,string? Payload)>();
            await using(var cmd=Cmd(db,null,"""
                SELECT TOP(2000) Id,Payload FROM (
                  SELECT p.PurchaseId Id,r.Payload,p.CreatedAt FROM dbo.POS365_Purchase p LEFT JOIN dbo.POS365_PurchaseRecord r ON r.PurchaseId=p.PurchaseId
                  UNION ALL SELECT ReturnId,Payload,CreatedAt FROM dbo.POS365_PurchaseReturn) x
                ORDER BY CreatedAt DESC
                """))
            await using(var rd=await cmd.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))rows.Add((rd.GetGuid(0),rd.IsDBNull(1)?null:rd.GetString(1)));
            rows.Reverse();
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
            return await Guard(app,async()=>{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var saved=await Save(db,tx,record,ctx,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new{record=saved});
            });
        });
        // Factura ya existe: checked when the person leaves Factura or loads an XML, before Procesar. Same supplier key
        // (cédula) and table as UX_POS365_Purchase_Reference, so it also finds purchases not listed on the screen.
        group.MapGet("/invoice-exists",async(string? supplier,string? invoice,string? kind,string? except,CancellationToken ct)=>{
            invoice=invoice?.Trim()??"";supplier=supplier?.Trim()??"";
            if(invoice.Length is 0 or >100||supplier.Length is 0 or >100)return Results.Ok(new{exists=false});
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            string key;
            try{(_,key)=await Supplier(db,null!,supplier,ct);}catch(ArgumentException){return Results.Ok(new{exists=false});}
            Guid.TryParse(except,out var skip);
            var sql=kind=="return"
                ?"SELECT COUNT(*) FROM dbo.POS365_PurchaseReturn WHERE SupplierId=@s AND Reference=@r AND ReturnId<>@x"
                :"SELECT COUNT(*) FROM dbo.POS365_Purchase WHERE SupplierId=@s AND Reference=@r AND PurchaseId<>@x";
            await using var cmd=Cmd(db,null,sql,("@s",key),("@r",invoice),("@x",skip));
            return Results.Ok(new{exists=Convert.ToInt32(await cmd.ExecuteScalarAsync(ct))>0});
        });
        // Órdenes de compra: the list for Buscar órdenes and Procesar with Proceso = Orden de compra.
        group.MapGet("/orders",async(CancellationToken ct)=>{
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            var orders=new JsonArray();
            await using var cmd=Cmd(db,null,"SELECT [Sequence],Draft,Invoice,Supplier,Warehouse,Currency,TotalCents FROM dbo.POS365_PurchaseOrder ORDER BY [Sequence]");
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
                orders.Add(new JsonObject{["sequence"]=rd.GetString(0),["draft"]=JsonNode.Parse(rd.GetString(1)),["invoice"]=rd.GetString(2),["supplier"]=rd.GetString(3),["warehouse"]=rd.GetString(4),["currency"]=rd.GetString(5),["totalCents"]=rd.GetInt64(6)});
            return Results.Ok(new{orders});
        });
        group.MapPost("/orders",async(HttpContext ctx,CancellationToken ct)=>{
            if(ctx.Request.ContentLength>4_000_000)return Results.BadRequest(new{error="La orden es demasiado grande."});
            JsonObject? order;
            try{order=await JsonNode.ParseAsync(ctx.Request.Body,cancellationToken:ct) as JsonObject;}catch(JsonException){order=null;}
            if(order is null||order["draft"] is not JsonObject draft||draft["header"] is not JsonArray||draft["rows"] is not JsonArray rows||rows.Count is 0 or >1000)return Results.BadRequest(new{error="Agregá al menos un artículo a la orden."});
            var invoice=Str(order["invoice"]).Trim();var supplier=Str(order["supplier"]).Trim();var warehouse=Str(order["warehouse"]).Trim();var currency=Str(order["currency"]).Trim();
            if(invoice.Length>200||supplier.Length is 0 or >250||warehouse.Length is 0 or >100||currency.Length is 0 or >20)return Results.BadRequest(new{error="Revisá proveedor, bodega y moneda de la orden."});
            long total;try{total=Cents(order["totalCents"],"total de la orden");}catch(ArgumentException ex){return Results.BadRequest(new{error=ex.Message});}
            return await Guard(app,async()=>{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                int next;
                await using(var seq=Cmd(db,tx,"SELECT ISNULL(MAX(CONVERT(int,RIGHT([Sequence],5))),0)+1 FROM dbo.POS365_PurchaseOrder WITH(UPDLOCK,HOLDLOCK)"))next=Convert.ToInt32(await seq.ExecuteScalarAsync(ct));
                if(next>99999)throw new ArgumentException("Se agotaron los números de orden.");
                var sequence="OC-"+next.ToString("D5",CultureInfo.InvariantCulture);
                draft["linkedOrder"]=null;
                await using(var save=Cmd(db,tx,"INSERT dbo.POS365_PurchaseOrder([Sequence],Draft,Invoice,Supplier,Warehouse,Currency,TotalCents,CreatedBy) VALUES(@s,@d,@i,@p,@w,@c,@t,@u)",
                    ("@s",sequence),("@d",draft.ToJsonString()),("@i",invoice),("@p",supplier),("@w",warehouse),("@c",currency),("@t",total),("@u",ctx.User.Identity?.Name??"")))
                    await save.ExecuteNonQueryAsync(ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new{order=new JsonObject{["sequence"]=sequence,["draft"]=draft.DeepClone(),["invoice"]=invoice,["supplier"]=supplier,["warehouse"]=warehouse,["currency"]=currency,["totalCents"]=total}});
            });
        });
        // Exclusión: annuls a purchase or a return; it stays in Consulta with a red X.
        group.MapPost("/annul",async(AnnulRequest req,HttpContext ctx,CancellationToken ct)=>{
            if(!Guid.TryParse(req.Id,out var id))return Results.BadRequest(new{error="Documento inválido."});
            return await Guard(app,async()=>{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                JsonObject? saved;
                await using(var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct))
                {
                    saved=await Annul(db,tx,id,req.Version??"",ctx,ct);
                    await tx.CommitAsync(ct);
                }
                saved??=await Built(db,id,ct);
                return Results.Ok(new{record=saved});
            });
        });
    }
    internal sealed record AnnulRequest(string? Id,string? Version);
    internal sealed record Lookup(string?[]? Codes);
    static async Task<IResult> Guard(WebApplication app,Func<Task<IResult>> fn)
    {
        try{return await fn();}
        catch(CashOutConfirm ex){return Results.Conflict(new{error=ex.Message,confirmCashOut=ex.Id});}
        catch(ArgumentException ex){return Results.BadRequest(new{error=ex.Message});}
        catch(SqlException ex) when(ex.Number is 2601 or 2627){return Results.Conflict(new{error="Factura ya existe para este proveedor. Revise Compras registradas."});}
        catch(SqlException ex){app.Logger.LogError(ex,"Error SQL en Compras");return Results.Json(new{error="No se pudo confirmar en SQL Server. No se guardó nada."},statusCode:500);}
    }

    // ---- Checks shared by purchases and returns ----
    static async Task<(JsonObject Supplier,string Key)> Supplier(SqlConnection db,SqlTransaction tx,string supplierId,CancellationToken ct)
    {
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
        var key=Regex.Replace(Str(supplier["cedula"]),@"[\s-]","") is {Length:>0} cedula?cedula:supplierId;
        if(key.Length>50)throw new ArgumentException("La cédula del proveedor es demasiado larga.");
        return (supplier,key);
    }
    // Each line: its article in SQL and amounts that add up the way the screen calculates them. A return brings
    // negative quantities and amounts (direction -1); they are checked and kept here as positive values.
    static async Task<(PurchasePosting.Item[] Items,long Total)> Lines(SqlConnection db,SqlTransaction tx,JsonObject record,int direction,CancellationToken ct)
    {
        if(record["lines"] is not JsonArray lines||lines.Count is 0 or >1000)throw new ArgumentException("Agregá al menos un artículo con cantidad y costo.");
        var items=new List<PurchasePosting.Item>();long subtotal=0,discount=0,charges=0,vat=0,total=0;var number=0;
        foreach(var node in lines)
        {
            number++;
            if(node is not JsonObject line)throw new ArgumentException("Línea "+number+" inválida.");
            if(!Guid.TryParse(Str(line["lotProductKey"]),out var product))throw new ArgumentException("Línea "+number+": el código no corresponde a un artículo de SQL.");
            await using(var exists=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_Product WHERE ProductId=@id AND DeletedAt IS NULL",("@id",product)))
                if((int)(await exists.ExecuteScalarAsync(ct))! == 0)throw new ArgumentException("Línea "+number+": el artículo ya no existe en SQL.");
            var qty=Number(line["quantity"])*direction;var cost=Number(line["cost"]);var d1=Number(line["discount1"])??0;var d2=Number(line["discount2"])??0;var rate=Number(line["vatRate"]);
            // A purchase line of an article marked Servicio (FMG, D, NC…) may be negative; its amounts then are negative too.
            var sign=1;
            if(direction>0&&qty<0)
            {
                await using var service=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_Product p WHERE p.ProductId=@id AND "+PurchasePosting.ServiceSql,("@id",product));
                if((int)(await service.ExecuteScalarAsync(ct))! == 0)throw new ArgumentException("Línea "+number+": ingresá una cantidad mayor que cero. Solo los artículos de tipo Servicio admiten cantidad negativa.");
                sign=-1;
            }
            if(qty*sign is not > 0||qty*sign>1_000_000_000||cost is not >= 0||d1 is < 0 or > 100||d2 is < 0 or > 100||rate is not (>= 0 and <= 1))
                throw new ArgumentException("Línea "+number+": revisá cantidad"+(direction<0?" (negativa para devolver)":"")+", costo, descuentos y tarifa de IVA.");
            long s=direction*Cents(line["subtotalCents"],"subtotal"),dc=direction*Cents(line["discountCents"],"de descuento"),oc=direction*Cents(line["otherChargesCents"],"de otros cargos"),tax=direction*Cents(line["vatCents"],"de IVA"),t=direction*Cents(line["totalCents"],"total");
            // Same formula as calculatePurchaseLine; one cent of margin for the browser's rounding.
            var es=Math.Round((decimal)qty!.Value*(decimal)cost!.Value*100m,MidpointRounding.AwayFromZero);
            var e1=Math.Round(s*(decimal)d1/100m,MidpointRounding.AwayFromZero);var e2=Math.Round((s-e1)*(decimal)d2/100m,MidpointRounding.AwayFromZero);
            var et=Math.Round((s-dc+oc)*(decimal)rate!.Value,MidpointRounding.AwayFromZero);
            if(s*sign<0||dc*sign<0||oc*sign<0||tax*sign<0||Math.Abs(es-s)>1||Math.Abs(e1+e2-dc)>1||Math.Abs(et-tax)>1||t!=s-dc+oc+tax||(s-dc)*sign<0)
                throw new ArgumentException("Línea "+number+": los montos no coinciden. Revisá costo sin IVA, descuentos, OC y tarifa.");
            var lot=Str(line["lot"]).Trim();if(lot.Length>100)throw new ArgumentException("El lote debe tener como máximo 100 caracteres.");
            var q=Math.Round((decimal)qty.Value,5);
            var bonus=Bonus(line,number);
            if(bonus>0&&(direction<0||sign<0))throw new ArgumentException("Línea "+number+": la bonificación (Bonif.) solo se usa en compras con cantidad mayor que cero.");
            // InvoiceQuantity keeps what the invoice charges; Quantity is what enters stock (paid + Bonif.).
            items.Add(new(number,product,q,1,q+bonus,s/100m,dc/100m,(s-dc+oc)/100m,tax/100m,t/100m,lot));
            subtotal+=s;discount+=dc;charges+=oc;vat+=tax;total+=t;
        }
        if(direction*Cents(record["totalCents"],"total del documento")!=total||direction*Cents(record["subtotalCents"],"subtotal")!=subtotal||direction*Cents(record["discountCents"],"de descuento")!=discount
           ||direction*Cents(record["otherChargesCents"],"de otros cargos")!=charges||direction*Cents(record["vatCents"],"de IVA")!=vat)
            throw new ArgumentException("Los totales del documento no coinciden con sus líneas.");
        if(total<0)throw new ArgumentException("El total "+(direction<0?"de la devolución":"de la compra")+" no puede quedar negativo. Revisá las líneas de servicios negativas.");
        return (items.ToArray(),total);
    }
    static async Task<string> NextSequence(SqlConnection db,SqlTransaction tx,bool returning,CancellationToken ct)
    {
        int next=1;var prefix=returning?"D-":"C-";
        await using(var seq=Cmd(db,tx,returning?"SELECT [Sequence] FROM dbo.POS365_PurchaseReturn WITH(UPDLOCK,HOLDLOCK)":"SELECT [Sequence] FROM dbo.POS365_PurchaseRecord WITH(UPDLOCK,HOLDLOCK) WHERE Kind='purchase'"))
        await using(var rd=await seq.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))if(int.TryParse(rd.GetString(0).Replace(prefix,""),out var n)&&n>=next)next=n+1;
        if(next>999_999_999)throw new ArgumentException("Se agotaron los consecutivos.");
        return prefix+next.ToString("D5",CultureInfo.InvariantCulture);
    }
    static async Task NoActivePayments(SqlConnection db,SqlTransaction tx,Guid id,CancellationToken ct)
    {
        await using var cmd=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_CxpPaymentAllocation a JOIN dbo.POS365_CxpPayment p ON p.PaymentId=a.PaymentId WHERE a.PurchaseId=@id AND p.Status='active'",("@id",id));
        if((int)(await cmd.ExecuteScalarAsync(ct))!>0)throw new ArgumentException("La compra tiene abonos o pagos activos en Cuentas por pagar.");
    }

    // ---- Replacement cost when a purchase is annulled or modified ----
    sealed record Movement(Guid Product,string Warehouse,decimal Qty,bool Known,decimal? Net,decimal? Taxed);
    static async Task<List<Movement>> Movements(SqlConnection db,SqlTransaction tx,Guid id,CancellationToken ct)
    {
        var list=new List<Movement>();
        await using var cmd=Cmd(db,tx,"SELECT ProductId,Warehouse,Quantity,PreviousKnown,PreviousNetCostCRC,PreviousTaxedCostCRC FROM dbo.POS365_PurchaseStockMovement WHERE PurchaseId=@id ORDER BY ProductId",("@id",id));
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        while(await rd.ReadAsync(ct))list.Add(new(rd.GetGuid(0),rd.GetString(1),rd.GetDecimal(2),!rd.IsDBNull(3)&&rd.GetBoolean(3),rd.IsDBNull(4)?null:rd.GetDecimal(4),rd.IsDBNull(5)?null:rd.GetDecimal(5)));
        return list;
    }
    // True when an active purchase entered after this one already set the article's cost.
    static async Task<bool> Later(SqlConnection db,SqlTransaction tx,Guid product,Guid id,DateTime created,CancellationToken ct)
    {
        await using var cmd=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_PurchaseStockMovement m JOIN dbo.POS365_Purchase p ON p.PurchaseId=m.PurchaseId WHERE m.ProductId=@product AND p.Status='active' AND p.PurchaseId<>@id AND p.CreatedAt>@created",("@product",product),("@id",id),("@created",created));
        return (int)(await cmd.ExecuteScalarAsync(ct))!>0;
    }
    // The cost to put back when this purchase stops counting for the article: the one of the latest earlier active
    // purchase, or else the cost it had before this purchase; untouched when a later purchase set it.
    static async Task<PurchasePosting.CostChange> Restore(SqlConnection db,SqlTransaction tx,Movement m,Guid id,DateTime created,CancellationToken ct)
    {
        if(await Later(db,tx,m.Product,id,created,ct))return new(false,null,null);
        await using(var cmd=Cmd(db,tx,"SELECT TOP(1) m.NetCostCRC,m.TaxedCostCRC FROM dbo.POS365_PurchaseStockMovement m JOIN dbo.POS365_Purchase p ON p.PurchaseId=m.PurchaseId WHERE m.ProductId=@product AND p.Status='active' AND p.PurchaseId<>@id AND p.CreatedAt<=@created ORDER BY p.CreatedAt DESC",("@product",m.Product),("@id",id),("@created",created)))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct))return new(true,rd.GetDecimal(0),rd.GetDecimal(1));
        return m.Known?new(true,m.Net,m.Taxed):new(false,null,null);
    }

    // ---- Saving ----
    internal static async Task<JsonObject> Save(SqlConnection db,SqlTransaction tx,JsonObject record,HttpContext ctx,CancellationToken ct)
    {
        var kind=Str(record["documentKind"]);
        if(kind is not ("purchase" or "return"))throw new ArgumentException("Tipo de documento inválido.");
        var returning=kind=="return";
        var editing=record["modifiedAt"] is not null||record["changeHistory"] is not null;
        var xml=record["xmlDocument"] is JsonObject xmlDocument?xmlDocument:null;
        if(xml is null)record.Remove("xmlDocument");
        else if(returning)throw new ArgumentException("Las devoluciones no se cargan desde XML.");
        // A purchase from XML is modified as typed lines; the XML's own other charges cannot be recalculated that way.
        else if(editing&&XOpt(Str(xml["documentCharges"]),"otros cargos")!=0)throw new ArgumentException("Esta compra XML tiene otros cargos del documento y no se puede modificar. Anúlela si es necesario.");
        // A purchase made from a purchase order (Buscar órdenes); each order is used once.
        string? orderSequence=null;
        if(!editing&&record["orderSequence"] is JsonNode order&&order.GetValueKind()!=JsonValueKind.Null)
        {
            orderSequence=Str(order);
            if(returning)throw new ArgumentException("Las devoluciones no generan órdenes de compra.");
            await using(var read=Cmd(db,tx,"SELECT (SELECT COUNT(*) FROM dbo.POS365_PurchaseOrder WHERE [Sequence]=@o),(SELECT COUNT(*) FROM dbo.POS365_PurchaseRecord WITH(UPDLOCK,HOLDLOCK) WHERE OrderSequence=@o)",("@o",orderSequence)))
            await using(var rd=await read.ExecuteReaderAsync(ct))
            {
                await rd.ReadAsync(ct);
                if(rd.GetInt32(0)==0)throw new ArgumentException("La orden de compra ya no existe.");
                if(rd.GetInt32(1)>0)throw new ArgumentException("Esta orden ya se utilizó en una compra.");
            }
        }
        var baseVersion=Str(record["sqlBase"]);record.Remove("sqlBase");
        var confirmed=Str(record["sqlLinkCashOut"]);record.Remove("sqlLinkCashOut");
        var price1=record["sqlPrice1"] as JsonArray;record.Remove("sqlPrice1");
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
        var (supplier,supplierKey)=await Supplier(db,tx,Str((record["supplier"] as JsonObject)?["id"]),ct);
        PurchasePosting.Item[] items;long total;string? documentKey=null;decimal charges=0,amount;
        if(xml is not null&&!editing)
        {
            Dictionary<string,(Guid Id,string Code)> created;
            (items,charges,amount,documentKey,created)=await XmlLines(db,tx,record,supplierKey,Str(supplier["id"]),ct);total=C(amount);
            // Precio 1 typed on the line of an article created from the XML.
            foreach(var entry in price1?.OfType<JsonObject>()??[])if(created.TryGetValue(Str(entry["product"]),out var made))entry["product"]=made.Id.ToString();
        }
        else{record.Remove("sqlCodeLinks");(items,total)=await Lines(db,tx,record,returning?-1:1,ct);amount=total/100m;}
        // The code of each line stays with its article (Código proveedor, Código de barras or Otros códigos).
        if(!returning)await LineCodes(db,tx,record,Str(supplier["id"]),xml is not null&&!editing,ct);
        var supplierName=Str(supplier["name"]) is {Length:>250} longName?longName[..250]:Str(supplier["name"]);
        var issued=new DateTimeOffset(DateOnly.ParseExact(invoiceDate,"yyyy-MM-dd").ToDateTime(TimeOnly.MinValue),TimeSpan.FromHours(-6));
        var h=new PurchasePosting.Header(documentKey,supplierKey,supplierName,invoice,issued,"CRC",1,days==0?"Cash":"Credit",days,warehouse,charges,amount);
        var user=ctx.User.Identity?.Name??"";
        record["supplier"]=supplier;record["invoice"]=invoice;record["status"]="active";record["inventoryPostingVersion"]=1;
        record.Remove("articleEffects");record.Remove("annulledAt");

        if(editing)
        {
            if(!Guid.TryParse(Str(record["id"]),out var id))throw new ArgumentException("Volvé a seleccionar el documento.");
            var (stored,created)=await Stored(db,tx,id,returning,ct);
            if(Version(stored)!=baseVersion)throw new ArgumentException("Este documento cambió mientras lo editabas. Volvé a seleccionarlo.");
            var now=DateTime.UtcNow;
            var before=(JsonObject)stored.DeepClone();before.Remove("changeHistory");before.Remove("xmlDocument");
            var history=stored["changeHistory"] is JsonArray old?(JsonArray)old.DeepClone():new JsonArray();
            history.Add(new JsonObject{["modifiedAt"]=Iso(now),["before"]=before});
            foreach(var key in new[]{"id","sequence","date","systemDate","orderSequence","xmlDocument"})record[key]=stored[key]?.DeepClone();
            if(record["xmlDocument"] is null)record.Remove("xmlDocument");
            record["modifiedAt"]=Iso(now);record["changeHistory"]=history;
            // The XML codes saved when the purchase was entered stay with it (they are part of its NOTA).
            if(record["codeLinks"] is not JsonArray{Count:>0}&&stored["codeLinks"] is JsonArray oldLinks)record["codeLinks"]=oldLinks.DeepClone();
            // A screen that did not send its files keeps the ones the document had.
            if(record["sqlAttachments"] is null&&stored["attachments"] is JsonArray kept)record["sqlAttachments"]=new JsonArray(kept.Select(a=>(JsonNode?)JsonValue.Create(Str(a?["id"]))).ToArray());
            await LinkAttachments(db,tx,id,returning,record,user,ct);
            if(returning)await ModifyReturn(db,tx,id,h,items,record,now,ct);
            else
            {
                await SyncCashOut(db,tx,id,record,confirmed,user,ct);
                await RevertPrices(db,tx,id,created,ct);
                await ModifyPurchase(db,tx,id,created,h,items,record,ctx,ct);
                await ApplyPrice1(db,tx,id,record,price1,user,ct);
            }
            return record;
        }
        var sequence=await NextSequence(db,tx,returning,ct);
        if(returning)
        {
            var id=Guid.NewGuid();var created=DateTime.UtcNow;
            Stamp(record,id,sequence,created);
            await LinkAttachments(db,tx,id,true,record,user,ct);
            await using(var save=Cmd(db,tx,"INSERT dbo.POS365_PurchaseReturn(ReturnId,[Sequence],SupplierId,Reference,Warehouse,Total,Payload,CreatedAt,CreatedBy) VALUES(@id,@sequence,@supplier,@reference,@warehouse,@total,@payload,@created,@user)",
                ("@id",id),("@sequence",sequence),("@supplier",supplierKey),("@reference",invoice),("@warehouse",warehouse),("@total",total/100m),("@payload",record.ToJsonString()),("@created",created),("@user",user)))
                await save.ExecuteNonQueryAsync(ct);
            await TakeOut(db,tx,id,warehouse,items,ct);
            return record;
        }
        var purchase=await PurchasePosting.Post(db,tx,h,items,ctx,ct);
        DateTime at;
        await using(var read=Cmd(db,tx,"SELECT CreatedAt FROM dbo.POS365_Purchase WHERE PurchaseId=@id",("@id",purchase)))at=(DateTime)(await read.ExecuteScalarAsync(ct))!;
        await SyncCashOut(db,tx,purchase,record,confirmed,user,ct);
        await ApplyPrice1(db,tx,purchase,record,price1,user,ct);
        Stamp(record,purchase,sequence,at);
        await LinkAttachments(db,tx,purchase,false,record,user,ct);
        await using(var save=Cmd(db,tx,"INSERT dbo.POS365_PurchaseRecord(PurchaseId,Kind,[Sequence],Payload,CreatedBy,OrderSequence) VALUES(@id,'purchase',@sequence,@payload,@user,@order)",
            ("@id",purchase),("@sequence",sequence),("@payload",record.ToJsonString()),("@user",user),("@order",orderSequence)))
            await save.ExecuteNonQueryAsync(ct);
        return record;
    }
    // The files of the document (schema 54): the ones uploaded for it are attached in the order chosen with the
    // document's type and number, the ones taken off with ✕ are removed, and the list stays in the record for Consulta.
    static async Task LinkAttachments(SqlConnection db,SqlTransaction tx,Guid id,bool returning,JsonObject record,string user,CancellationToken ct)
    {
        var wanted=new List<Guid>();
        if(record["sqlAttachments"] is JsonArray list)
            foreach(var n in list){if(!Guid.TryParse(Str(n),out var g))throw new ArgumentException("Vuelva a seleccionar los archivos.");if(!wanted.Contains(g))wanted.Add(g);}
        record.Remove("sqlAttachments");
        if(wanted.Count>20)throw new ArgumentException("Se permiten hasta 20 archivos por documento.");
        var args=new List<(string,object?)>{("@id",id)};args.AddRange(wanted.Select((g,i)=>("@a"+i,(object?)g)));
        await using(var del=Cmd(db,tx,"DELETE dbo.POS365_PurchaseAttachment WHERE DocumentId=@id"+(wanted.Count>0?" AND AttachmentId NOT IN("+string.Join(",",wanted.Select((_,i)=>"@a"+i))+")":""),args.ToArray()))
            await del.ExecuteNonQueryAsync(ct);
        var files=new JsonArray();var number=Str(record["sequence"]);
        for(var i=0;i<wanted.Count;i++)
        {
            await using var upd=Cmd(db,tx,"UPDATE dbo.POS365_PurchaseAttachment SET DocumentId=@id,DocumentKind=@kind,DocumentNumber=@number,SortOrder=@n OUTPUT inserted.FileName,inserted.ContentType,inserted.Size WHERE AttachmentId=@a AND (DocumentId=@id OR (DocumentId IS NULL AND CreatedBy=@user))",
                ("@id",id),("@kind",returning?"return":"purchase"),("@number",number),("@n",i),("@a",wanted[i]),("@user",user));
            await using var rd=await upd.ExecuteReaderAsync(ct);
            if(!await rd.ReadAsync(ct))throw new ArgumentException("Un archivo ya no está disponible. Vuelva a seleccionarlo.");
            files.Add(new JsonObject{["id"]=wanted[i].ToString(),["name"]=rd.GetString(0),["type"]=rd.GetString(1),["size"]=rd.GetInt32(2)});
        }
        record["attachments"]=files;record["attachmentName"]=files.Count>0?Str(files[0]?["name"]):"";
    }
    // "C-00003 - factura.jpg": the file name with the number of its purchase or return in front.
    static string AttachmentName(string number,string name)=>number.Length==0||name.StartsWith(number+" - ",StringComparison.Ordinal)?name:number+" - "+name;
    // One message carries about 18 MB of files (Gmail and Outlook refuse 20-25 MB once encoded).
    internal const long MailRoom=18_000_000;
    internal static string MailNote(int sent,List<string> left)=>(sent>0?"\n\nArchivos adjuntos de la compra: "+sent+".":"")
        +(left.Count>0?"\nNo se adjuntaron por tamaño (están guardados en POS 365, Compras → Consulta): "+string.Join(", ",left)+".":"");
    // The files sent with the purchase mail (never by WhatsApp), as many as fit in one message; the rest stay in POS 365.
    internal static async Task<(List<(string Name,string Type,byte[] Bytes)> Files,List<string> Left)> MailFiles(SqlConnection db,string document,long room,CancellationToken ct)
    {
        var files=new List<(string,string,byte[])>();var left=new List<string>();
        if(!Guid.TryParse(document,out var id))return (files,left);
        try
        {
            await using var cmd=Cmd(db,null,"SELECT FileName,ContentType,DocumentNumber,Size,CASE WHEN Size<=@room THEN Content END FROM dbo.POS365_PurchaseAttachment WHERE DocumentId=@id ORDER BY SortOrder,CreatedAt",("@id",id),("@room",room));
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
            {
                var name=AttachmentName(rd.IsDBNull(2)?"":rd.GetString(2),rd.GetString(0));
                if(rd.IsDBNull(4)||rd.GetInt32(3)>room){left.Add(name);continue;}
                files.Add((name,rd.GetString(1),(byte[])rd[4]));room-=rd.GetInt32(3);
            }
        }
        catch(SqlException){}
        return (files,left);
    }
    static void Stamp(JsonObject record,Guid id,string sequence,DateTime created)
    {
        record["id"]=id.ToString();record["sequence"]=sequence;record["date"]=Iso(created);
        record["systemDate"]=created.AddHours(-6).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    }
    // The saved document, locked, for Modificación.
    static async Task<(JsonObject Document,DateTime Created)> Stored(SqlConnection db,SqlTransaction tx,Guid id,bool returning,CancellationToken ct)
    {
        string? payload=null,status=null;DateTime created=default;var exists=false;
        await using(var cmd=Cmd(db,tx,returning
            ?"SELECT r.Payload,r.Status,r.CreatedAt FROM dbo.POS365_PurchaseReturn r WITH(UPDLOCK,HOLDLOCK) WHERE r.ReturnId=@id"
            :"SELECT r.Payload,p.Status,p.CreatedAt FROM dbo.POS365_Purchase p WITH(UPDLOCK,HOLDLOCK) LEFT JOIN dbo.POS365_PurchaseRecord r ON r.PurchaseId=p.PurchaseId WHERE p.PurchaseId=@id",("@id",id)))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct)){exists=true;payload=rd.IsDBNull(0)?null:rd.GetString(0);status=rd.GetString(1);created=rd.GetDateTime(2);}
        if(!exists)throw new ArgumentException("El documento ya no existe. Volvé a seleccionarlo.");
        if(payload is null)throw new ArgumentException("Las compras ingresadas desde Cargas XML todavía no se modifican en esta pantalla.");
        if(status=="annulled")throw new ArgumentException("Este documento está anulado y se conserva para consulta.");
        if(!returning)await NoActivePayments(db,tx,id,ct);
        return ((JsonObject)JsonNode.Parse(payload)!,created);
    }
    // A return takes the quantities out of the warehouse; costs do not change.
    static async Task TakeOut(SqlConnection db,SqlTransaction tx,Guid id,string warehouse,PurchasePosting.Item[] items,CancellationToken ct)
    {
        foreach(var (product,qty,_,_) in PurchasePosting.Groups(items,1))
        {
            await PurchasePosting.UpdateStock(db,tx,product,warehouse,-qty,new(false,null,null),ct);
            await using var add=Cmd(db,tx,"INSERT dbo.POS365_PurchaseReturnStock(ReturnId,ProductId,Warehouse,Quantity) VALUES(@id,@product,@warehouse,@qty)",("@id",id),("@product",product),("@warehouse",warehouse),("@qty",qty));
            await add.ExecuteNonQueryAsync(ct);
        }
    }
    static async Task PutBackReturn(SqlConnection db,SqlTransaction tx,Guid id,CancellationToken ct)
    {
        var rows=new List<(Guid,string,decimal)>();
        await using(var cmd=Cmd(db,tx,"SELECT ProductId,Warehouse,Quantity FROM dbo.POS365_PurchaseReturnStock WHERE ReturnId=@id ORDER BY ProductId",("@id",id)))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))rows.Add((rd.GetGuid(0),rd.GetString(1),rd.GetDecimal(2)));
        foreach(var (product,warehouse,qty) in rows)await PurchasePosting.UpdateStock(db,tx,product,warehouse,qty,new(false,null,null),ct);
        await using var del=Cmd(db,tx,"DELETE dbo.POS365_PurchaseReturnStock WHERE ReturnId=@id",("@id",id));
        await del.ExecuteNonQueryAsync(ct);
    }
    static async Task ModifyReturn(SqlConnection db,SqlTransaction tx,Guid id,PurchasePosting.Header h,PurchasePosting.Item[] items,JsonObject record,DateTime now,CancellationToken ct)
    {
        await PutBackReturn(db,tx,id,ct);
        await using(var upd=Cmd(db,tx,"UPDATE dbo.POS365_PurchaseReturn SET SupplierId=@supplier,Reference=@reference,Warehouse=@warehouse,Total=@total,Payload=@payload,ModifiedAt=@now WHERE ReturnId=@id",
            ("@id",id),("@supplier",h.SupplierId),("@reference",h.Reference),("@warehouse",h.Warehouse),("@total",h.Total),("@payload",record.ToJsonString()),("@now",now)))
            await upd.ExecuteNonQueryAsync(ct);
        await TakeOut(db,tx,id,h.Warehouse,items,ct);
    }
    // Modificación: the old lines leave the stock, the new ones enter it, and the cost follows the 1.97 rules
    // (a later purchase keeps the cost it set; an article taken out of the purchase gets its earlier cost back).
    static async Task ModifyPurchase(SqlConnection db,SqlTransaction tx,Guid id,DateTime created,PurchasePosting.Header h,PurchasePosting.Item[] items,JsonObject record,HttpContext ctx,CancellationToken ct)
    {
        var old=await Movements(db,tx,id,ct);
        foreach(var m in old)await PurchasePosting.UpdateStock(db,tx,m.Product,m.Warehouse,-m.Qty,new(false,null,null),ct);
        await using(var del=Cmd(db,tx,"DELETE dbo.POS365_PurchaseStockMovement WHERE PurchaseId=@id; DELETE dbo.POS365_PurchaseLine WHERE PurchaseId=@id;",("@id",id)))
            await del.ExecuteNonQueryAsync(ct);
        await using(var upd=Cmd(db,tx,"""
            UPDATE dbo.POS365_PurchaseSupplier SET SupplierName=@name WHERE SupplierId=@supplier; IF @@ROWCOUNT=0 INSERT dbo.POS365_PurchaseSupplier(SupplierId,SupplierName) VALUES(@supplier,@name);
            UPDATE dbo.POS365_Purchase SET SupplierId=@supplier,SupplierName=@name,Reference=@reference,IssuedAt=@date,PaymentType=@payment,Total=@total,Warehouse=@warehouse,CreditDays=@days WHERE PurchaseId=@id;
            IF @payment=N'Credit'
             BEGIN
              UPDATE dbo.POS365_PurchasePayable SET SupplierId=@supplier,OriginalAmount=@total,Balance=@total,DueDate=@due WHERE PurchaseId=@id;
              IF @@ROWCOUNT=0 INSERT dbo.POS365_PurchasePayable(PurchaseId,SupplierId,Currency,OriginalAmount,Balance,DueDate) VALUES(@id,@supplier,'CRC',@total,@total,@due);
             END
            ELSE
             BEGIN
              DELETE dbo.POS365_PurchasePayable WHERE PurchaseId=@id AND NOT EXISTS(SELECT 1 FROM dbo.POS365_CxpPaymentAllocation WHERE PurchaseId=@id);
              UPDATE dbo.POS365_PurchasePayable SET OriginalAmount=0,Balance=0 WHERE PurchaseId=@id;
             END
            UPDATE dbo.POS365_PurchaseRecord SET Payload=@payload WHERE PurchaseId=@id;
            """,("@id",id),("@supplier",h.SupplierId),("@name",h.SupplierName),("@reference",h.Reference),("@date",h.Date),("@payment",h.Payment),("@total",h.Total),
            ("@warehouse",h.Warehouse),("@days",h.Days),("@due",h.Date.Date.AddDays(h.Days)),("@payload",record.ToJsonString())))
            await upd.ExecuteNonQueryAsync(ct);
        await PurchasePosting.InsertLines(db,tx,id,items,ct);
        var kept=new HashSet<Guid>();
        foreach(var (product,qty,net,taxed) in PurchasePosting.Groups(items,1))
        {
            kept.Add(product);
            var later=await Later(db,tx,product,id,created,ct);
            var previous=await PurchasePosting.UpdateStock(db,tx,product,h.Warehouse,qty,new(!later,net,taxed),ct);
            var before=old.FirstOrDefault(m=>m.Product==product);
            await PurchasePosting.InsertMovement(db,tx,id,product,h.Warehouse,qty,net,taxed,before is null?previous:before.Known?(before.Net,before.Taxed):null,ct);
        }
        foreach(var m in old.Where(m=>!kept.Contains(m.Product)))
        {
            var cost=await Restore(db,tx,m,id,created,ct);
            if(cost.Apply)await PurchasePosting.UpdateStock(db,tx,m.Product,m.Warehouse,0,cost,ct);
        }
        await WhatsappApi.EnqueuePurchase(ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("WhatsApp"),db,tx,id,ct);
    }
    // Exclusión: the stock goes back, the cost returns to the one before (unless a later purchase set it) and the
    // CXP balance closes. Purchases with active payments in Cuentas por pagar cannot be annulled.
    internal static async Task<JsonObject?> Annul(SqlConnection db,SqlTransaction tx,Guid id,string version,HttpContext ctx,CancellationToken ct)
    {
        var user=ctx.User.Identity?.Name??"";var now=DateTime.UtcNow;
        string? payload=null,status=null;DateTime created=default;var isPurchase=false;
        await using(var cmd=Cmd(db,tx,"SELECT r.Payload,p.Status,p.CreatedAt FROM dbo.POS365_Purchase p WITH(UPDLOCK,HOLDLOCK) LEFT JOIN dbo.POS365_PurchaseRecord r ON r.PurchaseId=p.PurchaseId WHERE p.PurchaseId=@id",("@id",id)))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct)){isPurchase=true;payload=rd.IsDBNull(0)?null:rd.GetString(0);status=rd.GetString(1);created=rd.GetDateTime(2);}
        if(!isPurchase)
        {
            await using var cmd=Cmd(db,tx,"SELECT Payload,Status FROM dbo.POS365_PurchaseReturn WITH(UPDLOCK,HOLDLOCK) WHERE ReturnId=@id",("@id",id));
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            if(!await rd.ReadAsync(ct))throw new ArgumentException("El documento ya no existe.");
            payload=rd.GetString(0);status=rd.GetString(1);
        }
        if(status=="annulled")throw new ArgumentException("Este documento ya está anulado.");
        var doc=payload is null?null:JsonNode.Parse(payload) as JsonObject;
        if((doc is null?Iso(created):Version(doc))!=version)throw new ArgumentException("Este documento cambió. Volvé a seleccionarlo antes de anular.");
        if(doc is not null){doc["status"]="annulled";doc["annulledAt"]=Iso(now);}
        if(!isPurchase)
        {
            await PutBackReturn(db,tx,id,ct);
            await using var upd=Cmd(db,tx,"UPDATE dbo.POS365_PurchaseReturn SET Status='annulled',AnnulledAt=@now,AnnulledBy=@user,Payload=@payload WHERE ReturnId=@id",("@id",id),("@now",now),("@user",user),("@payload",doc!.ToJsonString()));
            await upd.ExecuteNonQueryAsync(ct);
            return doc;
        }
        await NoActivePayments(db,tx,id,ct);
        await SyncCashOut(db,tx,id,null,"",user,ct);
        await RevertPrices(db,tx,id,created,ct);
        foreach(var m in await Movements(db,tx,id,ct))
            await PurchasePosting.UpdateStock(db,tx,m.Product,m.Warehouse,-m.Qty,await Restore(db,tx,m,id,created,ct),ct);
        await using(var upd=Cmd(db,tx,"""
            UPDATE dbo.POS365_Purchase SET Status='annulled',AnnulledAt=@now,AnnulledBy=@user WHERE PurchaseId=@id;
            UPDATE dbo.POS365_PurchasePayable SET Balance=0 WHERE PurchaseId=@id;
            UPDATE dbo.POS365_PurchaseRecord SET Payload=ISNULL(@payload,Payload) WHERE PurchaseId=@id;
            """,("@id",id),("@now",now),("@user",user),("@payload",doc?.ToJsonString())))
            await upd.ExecuteNonQueryAsync(ct);
        return doc;
    }
    // ---- Control de salidas for purchases Contado (schema 36), as syncPurchaseCashOut in 1.97 ----
    internal sealed class CashOutConfirm(string message,Guid id):ArgumentException(message){internal Guid Id{get;}=id;}
    const string CashExitType="FC - Facturas Contado",CashRubro="Pagos de facturas contado";
    static string Identity(string v)=>Regex.Replace(v,@"[\s-]","").ToUpperInvariant();
    static string Cut(string v,int max)=>v.Length>max?v[..max]:v;
    static string Money(long cents)=>"₡"+(cents/100m).ToString("N2",CultureInfo.GetCultureInfo("es-CR"));
    // A purchase Contado gets its entry FC - Facturas Contado; one that stops being Contado (or is annulled) annuls it.
    // A manual entry with the same supplier, invoice and amount is linked instead, once the person confirms it.
    static async Task SyncCashOut(SqlConnection db,SqlTransaction tx,Guid purchase,JsonObject? record,string confirmed,string user,CancellationToken ct)
    {
        await using(var lk=Cmd(db,tx,"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.CashOut',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @r;"))
            if(Convert.ToInt32(await lk.ExecuteScalarAsync(ct))<0)throw new ArgumentException("Control de salidas está ocupado. Reintente.");
        var eligible=record is not null&&Str(record["credit"])=="Contado"&&Str(record["documentKind"])=="purchase"&&Cents(record["totalCents"],"total")>0;
        CashOutApi.Entry? entry=null;var linked=false;
        await using(var read=Cmd(db,tx,"SELECT "+CashOutApi.Columns+" FROM dbo.POS365_PurchaseCashOut l JOIN dbo.POS365_CashOut c ON c.Id=l.CashOutId WHERE l.PurchaseId=@id",("@id",purchase)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct)){entry=CashOutApi.Read(rd);linked=true;}
        var now=DateTime.UtcNow;
        if(!eligible)
        {
            if(entry is {Status:"active"})await UpdateCash(db,tx,entry,entry with{Status="annulled",AnnulledAt=now},now,user,ct);
            return;
        }
        var supplier=(JsonObject)record!["supplier"]!;
        var name=Cut(Str(supplier["name"]),500);var cedula=Cut(Str(supplier["cedula"]),200);var invoice=Str(record["invoice"]);var cents=Cents(record["totalCents"],"total");var comment=Str(record["comment"]);
        if(entry is null)
        {
            var candidates=new List<CashOutApi.Entry>();
            await using(var find=Cmd(db,tx,"SELECT "+CashOutApi.Columns+" FROM dbo.POS365_CashOut c WHERE c.Status='active' AND LTRIM(RTRIM(c.Reference))=@reference AND NOT EXISTS(SELECT 1 FROM dbo.POS365_CxpPayment x WHERE x.CashOutId=c.Id) AND NOT EXISTS(SELECT 1 FROM dbo.POS365_PurchaseCashOut x WHERE x.CashOutId=c.Id)",("@reference",invoice)))
            await using(var rd=await find.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))candidates.Add(CashOutApi.Read(rd));
            candidates=candidates.Where(c=>cedula.Length>0?Identity(c.Identification)==Identity(cedula):string.Equals(c.ContactName.Trim(),name.Trim(),StringComparison.CurrentCultureIgnoreCase)).ToList();
            if(candidates.Count>1)throw new ArgumentException("Hay varias salidas manuales para este proveedor y factura. Revise Control de salidas antes de procesar; no se creó otra salida.");
            if(candidates.Count==1)
            {
                var c=candidates[0];
                if(c.AmountCents!=cents)throw new ArgumentException("La salida "+c.Sequence+" tiene un monto de "+Money(c.AmountCents)+" y la compra de "+Money(cents)+". Revise los importes antes de vincular; no se creó otra salida.");
                if(confirmed!=c.Id.ToString())throw new CashOutConfirm("Ya existe la salida "+c.Sequence+" para "+name+", factura "+invoice+" por "+Money(cents)+". ¿Vincularla con esta compra? Se conserva su fecha de pago. El monto, referencia, comentario y rubro quedarán controlados desde Compras.",c.Id);
                entry=c;
            }
        }
        Guid id;
        if(entry is not null)
        {
            id=entry.Id;
            await UpdateCash(db,tx,entry,entry with{Status="active",AnnulledAt=null,ContactName=name,Identification=cedula,Reference=invoice,Rubro=CashRubro,ExitType=CashExitType,Comment=comment,AmountCents=cents},now,user,ct);
        }
        else
        {
            var day=now.AddHours(-6).Date;var year=CashOutApi.Day(day)[..4];int n;
            await using(var next=Cmd(db,tx,"SELECT ISNULL(MAX(CONVERT(int,RIGHT([Sequence],7))),0)+1 FROM dbo.POS365_CashOut WHERE [Sequence] LIKE @y",("@y",year+"-%")))n=Convert.ToInt32(await next.ExecuteScalarAsync(ct));
            if(n>9999999)throw new ArgumentException("Consecutivos de salidas agotados para este año.");
            id=Guid.NewGuid();
            await using var insert=Cmd(db,tx,"INSERT dbo.POS365_CashOut("+CashOutApi.Columns+") VALUES(@id,@sequence,@day,@day,@name,@ident,@reference,@rubro,@type,@comment,@cents,'active',1,@now,@now,NULL,@user,@user,N'[]')",
                ("@id",id),("@sequence",year+"-"+n.ToString("D7",CultureInfo.InvariantCulture)),("@day",day),("@name",name),("@ident",cedula),("@reference",invoice),("@rubro",CashRubro),("@type",CashExitType),("@comment",comment),("@cents",cents),("@now",now),("@user",user));
            await insert.ExecuteNonQueryAsync(ct);
        }
        if(!linked)
        {
            await using var link=Cmd(db,tx,"INSERT dbo.POS365_PurchaseCashOut(PurchaseId,CashOutId) VALUES(@purchase,@id)",("@purchase",purchase),("@id",id));
            await link.ExecuteNonQueryAsync(ct);
        }
        record["cashOutId"]=id.ToString();
    }
    static async Task UpdateCash(SqlConnection db,SqlTransaction tx,CashOutApi.Entry before,CashOutApi.Entry after,DateTime now,string user,CancellationToken ct)
    {
        var history=new List<CashOutApi.History>(before.History){new(now,user,before.ContactName,before.Identification,before.Reference,before.Rubro,before.ExitType,before.Comment,before.AmountCents,before.PaymentDate,before.Status)};
        await using var update=Cmd(db,tx,"UPDATE dbo.POS365_CashOut SET ContactName=@name,Identification=@ident,Reference=@reference,Rubro=@rubro,ExitType=@type,Comment=@comment,AmountCents=@cents,Status=@status,AnnulledAt=@annulled,UpdatedAt=@now,UpdatedBy=@user,Revision=Revision+1,HistoryJson=@history WHERE Id=@id",
            ("@id",after.Id),("@name",after.ContactName),("@ident",after.Identification),("@reference",after.Reference),("@rubro",after.Rubro),("@type",after.ExitType),("@comment",after.Comment),("@cents",after.AmountCents),
            ("@status",after.Status),("@annulled",after.AnnulledAt),("@now",now),("@user",user),("@history",JsonSerializer.Serialize(history,CashOutApi.Json)));
        await update.ExecuteNonQueryAsync(ct);
    }
    // ---- Precio 1 (schema 38), as withPurchasePrice1 in 1.97 ----
    static readonly CultureInfo CostaRica=CultureInfo.GetCultureInfo("es-CR");
    sealed record PriceState(decimal? Amount,string Currency,JsonArray Prices,decimal? Cost,bool IncludesVat);
    static async Task<PriceState> Prices(SqlConnection db,SqlTransaction tx,Guid product,CancellationToken ct)
    {
        await using var cmd=Cmd(db,tx,"SELECT r.Amount,r.Currency,e.PricesJson,e.CostsJson,p.IncludesVAT,p.SourceJson FROM dbo.POS365_Product p WITH(UPDLOCK,HOLDLOCK) LEFT JOIN dbo.POS365_ProductPrice r ON r.ProductId=p.ProductId AND r.ListNumber=0 LEFT JOIN dbo.POS365_ProductExtended e ON e.ProductId=p.ProductId WHERE p.ProductId=@id",("@id",product));
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(!await rd.ReadAsync(ct))throw new ArgumentException("El artículo del Precio 1 ya no está disponible.");
        var source=JsonNode.Parse(rd.GetString(5)) as JsonObject;
        var prices=rd.IsDBNull(2)?((source?["details"] as JsonObject)?["prices"]?.DeepClone() as JsonArray??[]):(JsonNode.Parse(rd.GetString(2)) as JsonArray??[]);
        decimal? cost=null;
        if(!rd.IsDBNull(3)&&JsonNode.Parse(rd.GetString(3)) is JsonArray costs)
            foreach(var f in costs)if(f is JsonArray a&&a.Count>1&&Str(a[0])=="crc_reposicion"&&decimal.TryParse(a[1]?.ToString(),NumberStyles.Number,CultureInfo.InvariantCulture,out var c))cost=c;
        return new(rd.IsDBNull(0)?null:rd.GetDecimal(0),rd.IsDBNull(1)?(Str(source?["currency"]) is {Length:>0} cur?cur:"Colón"):rd.GetString(1),prices,cost,rd.GetBoolean(4));
    }
    static void PriceField(JsonArray prices,string name,string value)
    {
        foreach(var f in prices)if(f is JsonArray a&&a.Count>1&&Str(a[0])==name){a[1]=value;return;}
        prices.Add(new JsonArray(JsonValue.Create(name),JsonValue.Create(value),null));
    }
    // The Precios tab fields, list 0 and the copy kept in the article's source, all together.
    static async Task WritePrices(SqlConnection db,SqlTransaction tx,Guid product,JsonArray prices,decimal? amount,string currency,CancellationToken ct)
    {
        var json=prices.ToJsonString();
        await using(var cmd=Cmd(db,tx,"""
            UPDATE dbo.POS365_ProductExtended SET PricesJson=@prices,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id;
            IF @@ROWCOUNT=0 INSERT dbo.POS365_ProductExtended(ProductId,GeneralJson,CostsJson,PricesJson,OtherJson) VALUES(@id,N'[]',N'[]',@prices,N'{}');
            DELETE dbo.POS365_ProductField WHERE ProductId=@id AND Section=N'Precios';
            IF @amount IS NULL DELETE dbo.POS365_ProductPrice WHERE ProductId=@id AND ListNumber=0;
            ELSE BEGIN
             UPDATE dbo.POS365_ProductPrice SET Amount=@amount WHERE ProductId=@id AND ListNumber=0;
             IF @@ROWCOUNT=0 INSERT dbo.POS365_ProductPrice(ProductId,ListNumber,Amount,Currency) VALUES(@id,0,@amount,@currency);
            END
            """,("@id",product),("@prices",json),("@amount",amount),("@currency",currency)))
            await cmd.ExecuteNonQueryAsync(ct);
        var fieldRows=new List<(string Section,int Index,string Name,string Value,bool? Checked)>();
        for(var i=0;i<prices.Count;i++)
        {
            if(prices[i] is not JsonArray f||f.Count<2||Str(f[0]).Length==0)continue;
            bool? check=f.Count>2&&f[2] is JsonValue v&&v.TryGetValue<bool>(out var b)?b:null;
            fieldRows.Add(("Precios",i,Str(f[0]),f[1]?.ToString()??"",check));
        }
        await CatalogApi.InsertFields(db,tx,product,fieldRows,ct);
        string sourceText;
        await using(var read=Cmd(db,tx,"SELECT SourceJson FROM dbo.POS365_Product WHERE ProductId=@id",("@id",product)))sourceText=(string)(await read.ExecuteScalarAsync(ct))!;
        var source=JsonNode.Parse(sourceText) as JsonObject??[];
        if(amount is decimal a)source["price"]=a;else source.Remove("price");
        if(source["details"] is not JsonObject details){details=[];source["details"]=details;}
        details["prices"]=prices.DeepClone();
        await using var save=Cmd(db,tx,"UPDATE dbo.POS365_Product SET SourceJson=@source,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id",("@id",product),("@source",source.ToJsonString()));
        await save.ExecuteNonQueryAsync(ct);
    }
    // Lines whose Precio 1 was typed or loaded from Excel change the article's price; the fields before are kept.
    static async Task ApplyPrice1(SqlConnection db,SqlTransaction tx,Guid purchase,JsonObject record,JsonArray? changes,string user,CancellationToken ct)
    {
        if(changes is null||changes.Count==0)return;
        if(changes.Count>1000)throw new ArgumentException("Demasiados cambios de Precio 1.");
        var lines=(record["lines"] as JsonArray)!.OfType<JsonObject>().ToList();
        var now=DateTime.UtcNow;var local=now.AddHours(-6);var done=new HashSet<Guid>();
        foreach(var node in changes)
        {
            if(node is not JsonObject change||!Guid.TryParse(Str(change["product"]),out var product))throw new ArgumentException("Precio 1 inválido.");
            var line=lines.FirstOrDefault(l=>Str(l["lotProductKey"])==product.ToString());
            var value=Number(change["price"]);
            if(line is null||value is not >= 0||value>99_999_999_999_999)throw new ArgumentException("Ingresá un Precio 1 igual o mayor que cero.");
            var price=Math.Round((decimal)value.Value,2,MidpointRounding.AwayFromZero);
            if(!done.Add(product))continue;
            var state=await Prices(db,tx,product,ct);
            if(state.Amount==price)continue;
            var prices=(JsonArray)state.Prices.DeepClone();
            PriceField(prices,"fechaPrecio1",Iso(now));
            PriceField(prices,"lista0_precio",price.ToString("0.00",CultureInfo.InvariantCulture));
            PriceField(prices,"precioAnterior",state.Amount is decimal before?before.ToString("N2",CostaRica):"");
            PriceField(prices,"fechaActualizacion",local.ToString("dd/MM/yyyy, HH:mm:ss",CultureInfo.InvariantCulture));
            PriceField(prices,"usuarioActualizacion",user);
            var vat=(decimal)(Number(line["vatRate"])??0);
            PriceField(prices,"lista0_ganancia",state.Cost is decimal cost&&cost>0?((price/(cost*(state.IncludesVat?1+vat:1))-1)*100).ToString("0.00",CultureInfo.InvariantCulture):"");
            await WritePrices(db,tx,product,prices,price,state.Currency,ct);
            await using var keep=Cmd(db,tx,"INSERT dbo.POS365_PurchasePriceChange(PurchaseId,ProductId,OldAmount,NewAmount,OldPricesJson) VALUES(@p,@id,@old,@new,@json)",("@p",purchase),("@id",product),("@old",state.Amount),("@new",price),("@json",state.Prices.ToJsonString()));
            await keep.ExecuteNonQueryAsync(ct);
        }
    }
    // Annul or Modificación: the price this purchase set goes back, unless a later purchase or someone changed it.
    static async Task RevertPrices(SqlConnection db,SqlTransaction tx,Guid purchase,DateTime created,CancellationToken ct)
    {
        var rows=new List<(Guid Product,decimal? Old,decimal New,string Json)>();
        await using(var cmd=Cmd(db,tx,"SELECT ProductId,OldAmount,NewAmount,OldPricesJson FROM dbo.POS365_PurchasePriceChange WHERE PurchaseId=@id",("@id",purchase)))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))rows.Add((rd.GetGuid(0),rd.IsDBNull(1)?null:rd.GetDecimal(1),rd.GetDecimal(2),rd.GetString(3)));
        foreach(var (product,old,price,json) in rows)
        {
            bool later;
            await using(var cmd=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_PurchasePriceChange c JOIN dbo.POS365_Purchase p ON p.PurchaseId=c.PurchaseId WHERE c.ProductId=@id AND p.Status='active' AND p.PurchaseId<>@p AND p.CreatedAt>@created",("@id",product),("@p",purchase),("@created",created)))
                later=(int)(await cmd.ExecuteScalarAsync(ct))!>0;
            var state=await Prices(db,tx,product,ct);
            if(later||state.Amount!=price)continue;
            await WritePrices(db,tx,product,JsonNode.Parse(json) as JsonArray??[],old,state.Currency,ct);
        }
        await using var del=Cmd(db,tx,"DELETE dbo.POS365_PurchasePriceChange WHERE PurchaseId=@id",("@id",purchase));
        await del.ExecuteNonQueryAsync(ct);
    }
}