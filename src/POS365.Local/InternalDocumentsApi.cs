using System.Data;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

// Facturación interna 1.97 in SQL Server (schema 41), a port of /api/internal-invoice-number,
// internalDocumentError and guardInternalDocumentSave. POST /number reserves the next number for the draft of
// the user; POST saves the invoice or return after the same checks as 1.97 (amounts, payment, internal client,
// articles and their codes, restricted products), moves the stock of the warehouse and queues the WhatsApp copy
// in the same transaction. Envío por Gmail reads the saved documents (DocumentMailApi).
// GET lists the documents (Historial de movimientos). /products searches the SQL articles for the screen.
internal static partial class InternalDocumentsApi
{
    sealed class Rejected(string message,int status=400,JsonArray? conflicts=null):Exception(message)
    {public int Status{get;}=status;public JsonArray? Conflicts{get;}=conflicts;}
    [GeneratedRegex("^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$")] private static partial Regex Draft();
    [GeneratedRegex(@"^(barras|sku)\d*$")] private static partial Regex CodeField();
    const double JsEpsilon=2.220446049250313e-16;
    static double JsRound(double x)=>Math.Floor(x+0.5);
    static string Str(JsonNode? n)=>n is JsonValue v&&v.GetValueKind()==JsonValueKind.String?v.GetValue<string>():"";
    static bool IsNumber(JsonNode? n,out double d){d=0;if(n is JsonValue v&&v.GetValueKind()==JsonValueKind.Number){d=double.Parse(v.ToJsonString(),CultureInfo.InvariantCulture);return double.IsFinite(d);}return false;}
    static bool SafeInt(JsonNode? n,out long l){l=0;if(!IsNumber(n,out var d)||d!=Math.Floor(d)||Math.Abs(d)>9007199254740991)return false;l=(long)d;return true;}
    static bool ValidText(JsonNode? n,int max=100){var s=n is JsonValue v&&v.GetValueKind()==JsonValueKind.String?v.GetValue<string>():null;return s is not null&&s.Trim().Length>0&&s.Length<=max;}
    static SqlCommand Cmd(SqlConnection db,SqlTransaction? tx,string sql,params (string Name,object? Value)[] args)
    {
        var c=new SqlCommand(sql,db,tx);
        foreach(var (name,value) in args)c.Parameters.AddWithValue(name,value??DBNull.Value);
        return c;
    }
    static (char Kind,string Prefix,int Sign) Series(string kind)=>kind=="return"?('D',"D",-1):('F',"",1);
    static string Format((char Kind,string Prefix,int Sign) s,int number)=>s.Prefix+number.ToString("D8",CultureInfo.InvariantCulture);
    static async Task Lock(SqlConnection db,SqlTransaction tx,CancellationToken ct)
    {
        await using var c=Cmd(db,tx,"DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.InternalDocuments',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000; SELECT @r;");
        if(Convert.ToInt32(await c.ExecuteScalarAsync(ct))<0)throw new Rejected("Otro documento interno se está guardando. Reintente.",503);
    }

    internal static async Task<string> Reserve(SqlConnection db,SqlTransaction tx,string user,string draft,string kind,CancellationToken ct)
    {
        if(!Draft().IsMatch(draft))throw new Rejected("Borrador inválido.");
        var s=Series(kind);var key=user+"/"+draft;
        await Lock(db,tx,ct);
        await using(var c=Cmd(db,tx,"SELECT Number FROM dbo.POS365_InternalDocumentNumber WHERE Kind=@k AND DraftKey=@d",("@k",s.Kind.ToString()),("@d",key)))
            if(await c.ExecuteScalarAsync(ct) is int n)return Format(s,n);
        int next;
        await using(var c=Cmd(db,tx,"SELECT ISNULL(MAX(Number),0)+1 FROM dbo.POS365_InternalDocumentNumber WHERE Kind=@k",("@k",s.Kind.ToString())))next=Convert.ToInt32(await c.ExecuteScalarAsync(ct));
        if(next>99999999)throw new Rejected("La serie de documentos internos está agotada.");
        await using(var c=Cmd(db,tx,"INSERT dbo.POS365_InternalDocumentNumber(Kind,Number,DraftKey) VALUES(@k,@n,@d)",("@k",s.Kind.ToString()),("@n",next),("@d",key)))await c.ExecuteNonQueryAsync(ct);
        return Format(s,next);
    }

    // internalDocumentError of 1.97.
    static string Error(JsonObject bill)
    {
        var kind=Str(bill["documentKind"]);
        if(kind is not ("invoice" or "return")||!Draft().IsMatch(Str(bill["draft"]))||bill["header"] is not JsonObject header||bill["lines"] is not JsonArray lines||lines.Count==0||lines.Count>15000||bill["tenders"] is not JsonArray tenders)
            return "Revise el documento y sus artículos.";
        var (_,prefix,sign)=Series(kind);var number=Str(bill["number"]);
        if(!Regex.IsMatch(number,"^"+prefix+"[0-9]{8}$")||int.Parse(number[prefix.Length..],CultureInfo.InvariantCulture)<1||!ValidText(header["bodega"])
           ||Str(header["credito"]) is not ("Contado" or "Crédito")||Str(header["moneda"]) is not ("Colón" or "Dólar"))
            return "Revise el número, la bodega, la condición y los lotes.";
        foreach(var node in lines)
        {
            if(node is not JsonObject line)return "Revise el documento y sus artículos.";
            var lot=line["lot"];
            if(lot is not null&&(lot is not JsonValue lv||lv.GetValueKind()!=JsonValueKind.String||Str(lot).Length>100))return "Revise el número, la bodega, la condición y los lotes.";
        }
        long gross=0;
        foreach(var line in lines.Cast<JsonObject>())
        {
            if(!ValidText(line["code"],200)||!ValidText(line["productKey"],200)||!IsNumber(line["units"],out var units)||!IsNumber(line["price"],out var price)||!IsNumber(line["rate"],out var rate)
               ||units*sign<=0||price<0||rate<0||line["includesVAT"] is not JsonValue iv||iv.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                return "Una cantidad o precio del documento no es válido.";
            var cents=(long)JsRound((Math.Abs(units)*price+JsEpsilon)*100);
            gross+=sign*(iv.GetValueKind()==JsonValueKind.True?cents:cents+(long)JsRound(cents*rate));
        }
        if(gross*sign<=0||!SafeInt(bill["gross"],out var sent)||sent!=gross||!SafeInt(bill["discount"],out var discount)||discount*sign<0||Math.Abs(discount)>Math.Abs(gross)
           ||tenders.Any(t=>t is not JsonObject to||!SafeInt(to["cents"],out var c)||c*sign<0)||!IsNumber(bill["rate"],out var xr)||!IsNumber(bill["dollars"],out var dollars)||xr<0||dollars*sign<0||(dollars!=0&&xr==0))
            return "Revise los importes y los medios de pago.";
        long paid=sign*(long)JsRound(Math.Abs(dollars)*xr*100);
        foreach(var t in tenders.Cast<JsonObject>()){SafeInt(t["cents"],out var c);paid+=c;}
        if(Str(header["credito"])=="Crédito"?paid!=0:Math.Abs(paid)<Math.Abs(gross-discount))return "Revise la condición y el monto del pago o reintegro.";
        // validateInvoiceLots: a line with a lot goes out (invoice) or comes back (return) in the warehouse.
        foreach(var line in lines.Cast<JsonObject>())
            if(Str(line["lot"]).Length>0&&(!ValidText(line["lot"])||!ValidText(line["productKey"],200)||!ValidText(header["bodega"])))return "Revise el número, la bodega, la condición y los lotes.";
        return "";
    }

    static async Task<HashSet<string>> Codes(SqlConnection db,SqlTransaction tx,Guid product,CancellationToken ct)
    {
        var codes=new HashSet<string>(StringComparer.Ordinal);
        await using(var c=Cmd(db,tx,"SELECT Code,Barcode FROM dbo.POS365_Product WHERE ProductId=@id",("@id",product)))
        await using(var r=await c.ExecuteReaderAsync(ct))
        {
            if(!await r.ReadAsync(ct))return codes;
            codes.Add(r.GetString(0));if(!r.IsDBNull(1))codes.Add(r.GetString(1));
        }
        await using(var c=Cmd(db,tx,"SELECT Identifier FROM dbo.POS365_ProductIdentifier WHERE ProductId=@id",("@id",product)))
        await using(var r=await c.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))codes.Add(r.GetString(0));
        await using(var c=Cmd(db,tx,"SELECT FieldName,FieldValue FROM dbo.POS365_ProductField WHERE ProductId=@id AND Section=N'General' AND FieldValue IS NOT NULL",("@id",product)))
        await using(var r=await c.ExecuteReaderAsync(ct))
            while(await r.ReadAsync(ct))
            {
                var name=r.GetString(0);
                if(name is "codigo" or "referencia"||CodeField().IsMatch(name)||name.StartsWith("extra",StringComparison.Ordinal))codes.Add(r.GetString(1));
            }
        codes.Remove("");
        return codes;
    }

    internal static async Task<JsonObject> Save(SqlConnection db,SqlTransaction tx,JsonObject bill,string user,CancellationToken ct)
    {
        var error=Error(bill);if(error.Length>0)throw new Rejected(error);
        var header=(JsonObject)bill["header"]!;var lines=(JsonArray)bill["lines"]!;
        var s=Series(Str(bill["documentKind"]));var number=int.Parse(Str(bill["number"])[s.Prefix.Length..],CultureInfo.InvariantCulture);
        var key=user+"/"+Str(bill["draft"]);
        await Lock(db,tx,ct);
        var digest=Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(bill.ToJsonString())));
        // A retry of the same request (the answer was lost) gets the saved document, as in 1.97.
        await using(var c=Cmd(db,tx,"SELECT Payload FROM dbo.POS365_InternalDocument WHERE Kind=@k AND DraftKey=@d",("@k",s.Kind.ToString()),("@d",key)))
            if(await c.ExecuteScalarAsync(ct) is string saved&&JsonNode.Parse(saved) is JsonObject previous)
            {
                if(Str(previous["requestDigest"])==digest)return previous;
                throw new Rejected("El documento del reintento no coincide con el ya registrado. Consulte los movimientos antes de volver a incluirlo.",409);
            }
        await using(var c=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_InternalDocument WHERE Kind=@k AND (Number=@n OR DraftKey=@d)",("@k",s.Kind.ToString()),("@n",number),("@d",key)))
            if(Convert.ToInt32(await c.ExecuteScalarAsync(ct))>0)throw new Rejected("Este documento ya se registró. Consulte los movimientos antes de volver a incluirlo.",409);
        await using(var c=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_InternalDocumentNumber WHERE Kind=@k AND Number=@n AND DraftKey=@d",("@k",s.Kind.ToString()),("@n",number),("@d",key)))
            if(Convert.ToInt32(await c.ExecuteScalarAsync(ct))==0)throw new Rejected("El consecutivo no está reservado para este documento.",409);
        // validateInternalClient: an active internal client, articles that match the catalog, nothing restricted.
        var client=Str(header["clientId"]);
        if(client.Length is 0 or >100||!await RestrictionsApi.InternalClient(db,tx,client,ct))throw new Rejected("Seleccione un cliente interno existente y activo.",409);
        string clientName;
        await using(var c=Cmd(db,tx,"SELECT Name FROM dbo.POS365_Contact WHERE ContactId=@id",("@id",client)))clientName=(string)(await c.ExecuteScalarAsync(ct))!;
        var products=new List<Guid>();
        foreach(var line in lines.Cast<JsonObject>())
        {
            if(!Guid.TryParse(Str(line["productKey"]),out var id)||!(await Codes(db,tx,id,ct)).Contains(Str(line["code"])))
                throw new Rejected("Un artículo ya no coincide con el catálogo. Revise la factura.",409);
            products.Add(id);
        }
        var blocked=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using(var c=Cmd(db,tx,"SELECT Product FROM dbo.POS365_ProductRestriction WHERE Client=@c AND Blocked=1",("@c",client)))
        await using(var r=await c.ExecuteReaderAsync(ct))while(await r.ReadAsync(ct))blocked.Add(r.GetString(0));
        var conflicts=new JsonArray();
        for(var i=0;i<lines.Count;i++)
            if(blocked.Contains(products[i].ToString()))conflicts.Add(new JsonObject{["item"]=i+1,["code"]=Str(lines[i]!["code"]),["name"]=Str(lines[i]!["name"])});
        if(conflicts.Count>0)throw new Rejected("Hay productos restringidos para este cliente. Elimine las líneas indicadas.",409,conflicts);
        // The warehouse stock: an invoice takes the units out, a return puts them back.
        var warehouse=Str(header["bodega"]);
        var deltas=new Dictionary<Guid,decimal>();
        for(var i=0;i<lines.Count;i++)
        {
            IsNumber(lines[i]!["units"],out var units);
            deltas[products[i]]=deltas.GetValueOrDefault(products[i])-Math.Round((decimal)units,6);
        }
        try{foreach(var (product,delta) in deltas)await PurchasePosting.UpdateStock(db,tx,product,warehouse,delta,new(false,null,null),ct);}
        catch(ArgumentException ex){throw new Rejected(ex.Message,409);}
        var record=(JsonObject)bill.DeepClone();
        ((JsonObject)record["header"]!)["clienteNombre"]=clientName;
        record["inventoryPostingVersion"]=1;
        record["requestDigest"]=digest;
        record["user"]=user;
        record["recordedAt"]=DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'",CultureInfo.InvariantCulture);
        var documentId=Guid.NewGuid();
        SafeInt(bill["gross"],out var gross);SafeInt(bill["discount"],out var discount);
        await using(var c=Cmd(db,tx,"""
            INSERT dbo.POS365_InternalDocument(DocumentId,Kind,Number,DraftKey,ClientId,ClientName,Warehouse,IsCredit,Currency,GrossCents,DiscountCents,Payload,CreatedBy)
            VALUES(@id,@k,@n,@d,@c,@cn,@w,@cr,@cur,@g,@disc,@p,@u)
            """,("@id",documentId),("@k",s.Kind.ToString()),("@n",number),("@d",key),("@c",client),("@cn",clientName),("@w",warehouse),("@cr",Str(header["credito"])=="Crédito"),
            ("@cur",Str(header["moneda"])),("@g",gross),("@disc",discount),("@p",record.ToJsonString()),("@u",user)))
            await c.ExecuteNonQueryAsync(ct);
        for(var i=0;i<lines.Count;i++)
        {
            var line=(JsonObject)lines[i]!;IsNumber(line["units"],out var units);IsNumber(line["price"],out var price);
            var name=Str(line["name"]);if(name.Length>500)name=name[..500];
            await using var c=Cmd(db,tx,"INSERT dbo.POS365_InternalDocumentLine(DocumentId,LineNumber,ProductId,Warehouse,Lot,Units,Code,Name,Price) VALUES(@id,@n,@p,@w,@lot,@u,@code,@name,@price)",
                ("@id",documentId),("@n",i+1),("@p",products[i]),("@w",warehouse),("@lot",Str(line["lot"])),("@u",Math.Round((decimal)units,6)),("@code",Str(line["code"])),("@name",name),("@price",Math.Round((decimal)price,5)));
            await c.ExecuteNonQueryAsync(ct);
        }
        return record;
    }

    internal static async Task<JsonArray> Records(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var list=new JsonArray();
        await using var c=Cmd(db,tx,"SELECT Kind,Payload,CreatedAt FROM dbo.POS365_InternalDocument ORDER BY Kind DESC,Number");
        await using var r=await c.ExecuteReaderAsync(ct);
        while(await r.ReadAsync(ct))
        {
            if(JsonNode.Parse(r.GetString(1)) is not JsonObject bill)continue;
            bill["documentKind"]=r.GetString(0)=="D"?"return":"invoice";
            list.Add(bill);
        }
        return list;
    }

    internal sealed record NumberRequest(string? Draft,string? DocumentKind);
    internal sealed record Lookup(string[]? Codes);
    const string Exact="""
        (p.Code=@v OR p.Barcode=@v OR EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId AND i.Identifier=@v)
         OR EXISTS(SELECT 1 FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'referencia' AND f.FieldValue=@v))
        """;

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/internal-documents").RequireAuthorization();
        IResult Fail(Rejected ex)=>Results.Json(new {error=ex.Message,conflicts=ex.Conflicts},statusCode:ex.Status);
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{await using var db=new SqlConnection(cs);await db.OpenAsync(ct);return Results.Text(new JsonObject{["records"]=await Records(db,null,ct)}.ToJsonString(),"application/json");}
            catch(SqlException ex){app.Logger.LogWarning("InternalDocuments GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo consultar el historial de facturación interna. Inicialice el esquema 41."},statusCode:503);}
        });
        group.MapPost("/number",async Task<IResult> (NumberRequest body,HttpContext context,CancellationToken ct)=>{
            var user=context.User.Identity?.Name??"";if(user.Length==0)return Results.Forbid();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var number=await Reserve(db,tx,user,body.Draft??"",body.DocumentKind??"",ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {number});
            }
            catch(Rejected ex){return Fail(ex);}
            catch(SqlException ex){app.Logger.LogWarning("InternalDocuments number SQL {Number}",ex.Number);return Results.Json(new {error="No se asignó el consecutivo. Inicialice el esquema 41."},statusCode:503);}
        });
        group.MapPost("",async Task<IResult> (JsonElement raw,HttpContext context,CancellationToken ct)=>{
            var user=context.User.Identity?.Name??"";if(user.Length==0)return Results.Forbid();
            if(raw.ValueKind!=JsonValueKind.Object||raw.GetRawText().Length>4_000_000)return Results.BadRequest(new {error="Revise el documento y sus artículos."});
            var bill=JsonNode.Parse(raw.GetRawText())!.AsObject();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.ReadCommitted,ct);
                var record=await Save(db,tx,bill,user,ct);
                // Envío por WhatsApp: a copy for the client's mobiles when Facturas or Devoluciones internas are on.
                var header=(JsonObject)record["header"]!;
                await WhatsappApi.TryEnqueue(app.Logger,db,tx,Str(record["documentKind"])=="return"?"internal-return":"internal-invoice",Str(record["number"]),null,record,
                    Str(header["clientId"]),"",Str(header["clienteNombre"]),user,ct);
                await tx.CommitAsync(ct);
                return Results.Text(new JsonObject{["record"]=record}.ToJsonString(),"application/json");
            }
            catch(Rejected ex){return Fail(ex);}
            catch(SqlException ex) when(ex.Number is 2601 or 2627 or 1205){return Results.Conflict(new {error="Este documento ya se registró o hubo un conflicto simultáneo. Consulte los movimientos antes de volver a incluirlo."});}
            catch(SqlException ex){app.Logger.LogWarning("InternalDocuments POST SQL {Number}",ex.Number);return Results.Json(new {error="No se guardó el documento interno. Inicialice el esquema 41."},statusCode:503);}
        });
        // The screen's own catalog is not in the browser: articles by code, by name or code, or by SQL id.
        group.MapGet("/products",async(string? code,string? q,string? ids,CancellationToken ct)=>{
            code=code?.Trim()??"";q=q?.Trim()??"";ids=ids?.Trim()??"";
            if(code.Length>100||q.Length>100||ids.Length>40_000)return Results.BadRequest(new{error="Búsqueda demasiado larga."});
            await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
            if(ids.Length>0)
            {
                var list=ids.Split(',',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Select(p=>Guid.TryParse(p,out var g)?g:Guid.Empty).Where(g=>g!=Guid.Empty).Distinct().ToList();
                if(list.Count is 0 or >1000)return Results.BadRequest(new{error="Artículos inválidos."});
                var found=new List<JsonObject>();
                foreach(var chunk in list.Chunk(100))
                    found.AddRange(await PurchaseOriginalApi.Products(db,"WHERE p.ProductId IN("+string.Join(",",chunk.Select((_,i)=>"@g"+i))+")",chunk.Select((g,i)=>("@g"+i,(object?)g)).ToArray(),ct));
                return Results.Ok(new{items=found});
            }
            if(code.Length>0)return Results.Ok(new{items=await PurchaseOriginalApi.Products(db,"WHERE "+Exact+" ORDER BY p.Code",[("@v",code)],ct)});
            if(q.Length<2)return Results.Ok(new{items=System.Array.Empty<object>()});
            return Results.Ok(new{items=await PurchaseOriginalApi.Products(db,"WHERE CHARINDEX(@v,p.Name)>0 OR "+Exact+" ORDER BY CASE WHEN "+Exact+" THEN 0 ELSE 1 END,p.Name",[("@v",q)],ct,200)});
        });
    }
}
