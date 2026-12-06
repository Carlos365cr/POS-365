using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.SqlClient;

public static class CatalogApi
{
    static SqlCommand Cmd(SqlConnection db, SqlTransaction? tx, string sql, params (string,object?)[] values)
    {
        var cmd=new SqlCommand(sql,db,tx) { CommandTimeout=60 };
        foreach(var (key,value) in values) cmd.Parameters.AddWithValue(key,value??DBNull.Value);
        return cmd;
    }
    static async Task<IResult> Guard(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch(CatalogConflict e) { return Results.Conflict(new {error=e.Message}); }
        catch(ArgumentException e) { return Results.BadRequest(new {error=e.Message}); }
        catch(JsonException) { return Results.BadRequest(new {error="JSON invalido."}); }
        catch(InvalidOperationException) { return Results.BadRequest(new {error="Estructura de datos no reconocida."}); }
        catch(SqlException e) when(e.Number is 2601 or 2627 or 1205)
        { return Results.Conflict(new {error="Codigo ya registrado o conflicto simultaneo. Recargue antes de reintentar. No se guardo esta transaccion."}); }
        catch(SqlException e) { return Results.Json(new {error="No se completo la operacion SQL. Verifique conexion y ejecute -Inicializar.",sqlError=e.Number},statusCode:503); }
    }
    public sealed record PromotionEdit(string Version,string Type,string Start,string End,decimal? Discount,int? Units,decimal? UnitPrice);
    public sealed record PromotionSwitch(string Version,string Type,bool Enabled);
    public sealed record PropertyVersion(Guid Id,string Version);
    public sealed record PropertyBatch(string Field,string? Value,PropertyVersion[] Items);
    public sealed record ArticleDeletion(string Version);
    // Rows that only describe the article: the exclusion keeps them in its record and deletes them.
    static readonly string[] ArticleOwnTables=["POS365_ProductField","POS365_ProductIdentifier","POS365_ProductPrice","POS365_ProductStock",
        "POS365_ProductTax","POS365_ProductExtended","POS365_FmgProduct","POS365_PerishableProduct","POS365_TheftRisk"];
    // Movements that point to the article: with any of them its POS365_Product row stays for that history.
    static readonly string[] ArticleHistoryTables=["POS365_PosSaleLine","POS365_PosReturnLine","POS365_SaleLine","POS365_InternalDocumentLine",
        "POS365_PurchaseLine","POS365_PurchasePriceChange","POS365_PurchaseReturnStock","POS365_PurchaseStockMovement","POS365_TheftRiskHistory"];
    // Every column of the rows a query returns, as JSON (SQL Server 2014 has no FOR JSON).
    static async Task<System.Text.Json.Nodes.JsonArray> Rows(SqlConnection db,SqlTransaction tx,string sql,params (string,object?)[] values)
    {
        var rows=new System.Text.Json.Nodes.JsonArray();
        await using var cmd=Cmd(db,tx,sql,values);
        await using var rd=await cmd.ExecuteReaderAsync();
        while(await rd.ReadAsync())
        {
            var row=new System.Text.Json.Nodes.JsonObject();
            for(int i=0;i<rd.FieldCount;i++)
                row[rd.GetName(i)]=rd.GetValue(i) switch
                {
                    DBNull => null,
                    byte[] b => System.Text.Json.Nodes.JsonValue.Create(Convert.ToBase64String(b)),
                    DateTime d => System.Text.Json.Nodes.JsonValue.Create(d.ToString("o",System.Globalization.CultureInfo.InvariantCulture)),
                    DateTimeOffset o => System.Text.Json.Nodes.JsonValue.Create(o.ToString("o",System.Globalization.CultureInfo.InvariantCulture)),
                    bool x => System.Text.Json.Nodes.JsonValue.Create(x),
                    decimal m => System.Text.Json.Nodes.JsonValue.Create(m),
                    int n => System.Text.Json.Nodes.JsonValue.Create(n),
                    long l => System.Text.Json.Nodes.JsonValue.Create(l),
                    short s => System.Text.Json.Nodes.JsonValue.Create(s),
                    byte y => System.Text.Json.Nodes.JsonValue.Create(y),
                    double f => System.Text.Json.Nodes.JsonValue.Create(f),
                    var other => System.Text.Json.Nodes.JsonValue.Create(Convert.ToString(other,System.Globalization.CultureInfo.InvariantCulture))
                };
            rows.Add(row);
        }
        return rows;
    }
    public sealed record NativeArticle(CatalogProduct Product, JsonElement General, JsonElement Costs,
        JsonElement Prices, JsonElement Other, decimal? TaxRate);

    internal static async Task<object> Movements(SqlConnection db,SqlTransaction? tx,Guid id,CancellationToken ct)
    {
        async Task<List<(Guid Id,string? Payload)>> Read(string sql)
        {
            var rows=new List<(Guid,string?)>();
            await using var cmd=Cmd(db,tx,sql,("@id",id));
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))rows.Add((rd.GetGuid(0),rd.IsDBNull(1)?null:rd.GetString(1)));
            return rows;
        }
        static System.Text.Json.Nodes.JsonNode? Parse(string? payload)=>payload is null?null:System.Text.Json.Nodes.JsonNode.Parse(payload);
        var purchases=new List<System.Text.Json.Nodes.JsonNode>();
        foreach(var (purchaseId,payload) in await Read("""
            SELECT p.PurchaseId,r.Payload FROM dbo.POS365_Purchase p LEFT JOIN dbo.POS365_PurchaseRecord r ON r.PurchaseId=p.PurchaseId
            WHERE EXISTS(SELECT 1 FROM dbo.POS365_PurchaseLine l WHERE l.PurchaseId=p.PurchaseId AND l.ProductId=@id)
            UNION ALL
            SELECT x.ReturnId,x.Payload FROM dbo.POS365_PurchaseReturn x
            WHERE EXISTS(SELECT 1 FROM dbo.POS365_PurchaseReturnStock s WHERE s.ReturnId=x.ReturnId AND s.ProductId=@id)
            """))
        {
            var record=Parse(payload)??(tx is null?await PurchaseOriginalApi.Built(db,purchaseId,ct):null);
            if(record is not null)purchases.Add(record);
        }
        var sales=(await Read("""
            SELECT s.SaleId,s.Payload FROM dbo.POS365_PosSale s
            WHERE EXISTS(SELECT 1 FROM dbo.POS365_PosSaleLine l WHERE l.SaleId=s.SaleId AND l.ProductId=@id)
            ORDER BY s.CreatedAt
            """)).Select(r=>Parse(r.Payload)).Where(r=>r is not null).ToList();
        var returns=(await Read("""
            SELECT x.ReturnId,x.Payload FROM dbo.POS365_PosReturn x
            WHERE EXISTS(SELECT 1 FROM dbo.POS365_PosReturnLine l WHERE l.ReturnId=x.ReturnId AND l.ProductId=@id)
            ORDER BY x.CreatedAt
            """)).Select(r=>Parse(r.Payload)).Where(r=>r is not null).ToList();
        System.Text.Json.Nodes.JsonNode? general=null;
        await using(var cmd=Cmd(db,tx,"SELECT GeneralJson FROM dbo.POS365_ProductExtended WHERE ProductId=@id",("@id",id)))
            if(await cmd.ExecuteScalarAsync(ct) is string json)general=Parse(json);
        return new {purchases,sales,returns,general};
    }

    static string CostaRicaToday()=>(DateTime.UtcNow-TimeSpan.FromHours(6)).ToString("yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture);

    // Switches a dynamic on or off: the promotions flags and the descScanner check that Artículos › Precios and
    // Dinámicas read, keeping the discount, combo and dates. The caller already touched the product (new version).
    static async Task<(string Prices,string Other,System.Text.Json.Nodes.JsonObject Promotions)> WritePromotionState(SqlConnection db,SqlTransaction tx,Guid id,
        System.Text.Json.Nodes.JsonArray prices,System.Text.Json.Nodes.JsonObject other,bool scanner,bool enabled)
    {
        var promotions=other["promotions"] as System.Text.Json.Nodes.JsonObject;
        if(promotions is null){promotions=new System.Text.Json.Nodes.JsonObject();other["promotions"]=promotions;}
        promotions["scannerEnabled"]=enabled && scanner;
        promotions["scaleEnabled"]=enabled && !scanner;
        int checkIndex=-1;
        for(int i=0;i<prices.Count;i++)
            if(prices[i] is System.Text.Json.Nodes.JsonArray row && row.Count>=3 && row[0]?.GetValue<string>()=="descScanner"){checkIndex=i;break;}
        bool scannerChecked=enabled && scanner;
        if(checkIndex<0){checkIndex=prices.Count;prices.Add(new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create("descScanner"),System.Text.Json.Nodes.JsonValue.Create("on"),System.Text.Json.Nodes.JsonValue.Create(scannerChecked)));}
        else prices[checkIndex]!.AsArray()[2]=System.Text.Json.Nodes.JsonValue.Create(scannerChecked);
        var newPrices=prices.ToJsonString();var newOther=other.ToJsonString();
        await using(var update=Cmd(db,tx,"""
            UPDATE dbo.POS365_ProductExtended SET PricesJson=@prices,OtherJson=@other,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id;
            UPDATE dbo.POS365_ProductField SET FieldName=N'descScanner',FieldValue=N'on',IsChecked=@checked WHERE ProductId=@id AND Section=N'Precios' AND FieldIndex=@index;
            IF @@ROWCOUNT=0 INSERT dbo.POS365_ProductField(ProductId,Section,FieldIndex,FieldName,FieldValue,IsChecked) VALUES(@id,N'Precios',@index,N'descScanner',N'on',@checked);
            """,("@id",id),("@prices",newPrices),("@other",newOther),("@index",checkIndex),("@checked",scannerChecked)))
            await update.ExecuteNonQueryAsync();
        return (newPrices,newOther,promotions);
    }

    // A dynamic whose end date has passed (Costa Rica day) is switched off by itself, so Dinámicas and Artículos show
    // Desactivada from the next day. Runs when the server starts and every 15 minutes; one article per transaction.
    static async Task<int> SwitchOffFinishedDynamics(string connectionString,CancellationToken ct)
    {
        var today=CostaRicaToday();var done=0;
        await using var db=new SqlConnection(connectionString);await db.OpenAsync(ct);
        var candidates=new List<Guid>();
        await using(var find=Cmd(db,null,"SELECT ProductId FROM dbo.POS365_ProductExtended WHERE OtherJson LIKE N'%\"scannerEnabled\":true%' OR OtherJson LIKE N'%\"scaleEnabled\":true%'"))
        await using(var rd=await find.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))candidates.Add(rd.GetGuid(0));
        foreach(var id in candidates)
        {
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync(ct);
            string pricesRaw,otherRaw;
            await using(var read=Cmd(db,tx,"SELECT PricesJson,OtherJson FROM dbo.POS365_ProductExtended WITH(UPDLOCK,ROWLOCK) WHERE ProductId=@id",("@id",id)))
            await using(var rd=await read.ExecuteReaderAsync(ct)){
                if(!await rd.ReadAsync(ct)){await rd.CloseAsync();await tx.RollbackAsync(ct);continue;}
                pricesRaw=rd.GetString(0);otherRaw=rd.GetString(1);
            }
            System.Text.Json.Nodes.JsonArray prices;System.Text.Json.Nodes.JsonObject other;
            try{prices=System.Text.Json.Nodes.JsonNode.Parse(pricesRaw)!.AsArray();other=System.Text.Json.Nodes.JsonNode.Parse(otherRaw)!.AsObject();}
            catch(Exception ex) when(ex is JsonException or InvalidOperationException or NullReferenceException){await tx.RollbackAsync(ct);continue;}
            var promos=other["promotions"] as System.Text.Json.Nodes.JsonObject;
            bool On(string key)=>promos?[key] is System.Text.Json.Nodes.JsonValue v&&v.GetValueKind()==JsonValueKind.True;
            bool scanner=On("scannerEnabled");
            if(!scanner&&!On("scaleEnabled")){await tx.RollbackAsync(ct);continue;}
            string end="";
            foreach(var item in prices)
                if(item is System.Text.Json.Nodes.JsonArray row&&row.Count>=2&&row[0] is System.Text.Json.Nodes.JsonValue n&&n.GetValueKind()==JsonValueKind.String&&n.GetValue<string>()==(scanner?"scannerFin":"escalaFin"))
                    end=row[1] is System.Text.Json.Nodes.JsonValue e&&e.GetValueKind()==JsonValueKind.String?e.GetValue<string>().Trim():"";
            if(!System.Text.RegularExpressions.Regex.IsMatch(end,@"^\d{4}-\d{2}-\d{2}$")||string.CompareOrdinal(end,today)>=0){await tx.RollbackAsync(ct);continue;}
            await using(var touch=Cmd(db,tx,"UPDATE dbo.POS365_Product SET UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id",("@id",id)))
                await touch.ExecuteNonQueryAsync(ct);
            await WritePromotionState(db,tx,id,prices,other,scanner,false);
            await tx.CommitAsync(ct);done++;
        }
        return done;
    }

    // Existencia of every article that has moved stock, by warehouse key (POS365_ProductStock).
    internal static async Task<Dictionary<Guid,Dictionary<string,decimal>>> StockByProduct(SqlConnection db,Guid? product)
    {
        var map=new Dictionary<Guid,Dictionary<string,decimal>>();
        // A Servicio never shows stock, even if it had some before it was marked as Servicio.
        await using var cmd=Cmd(db,null,"SELECT s.ProductId,s.Warehouse,s.Quantity FROM dbo.POS365_ProductStock s JOIN dbo.POS365_Product p ON p.ProductId=s.ProductId WHERE NOT "+PurchasePosting.ServiceSql+(product is null?"":" AND s.ProductId=@id"),("@id",(object?)product??DBNull.Value));
        await using var rd=await cmd.ExecuteReaderAsync();
        while(await rd.ReadAsync()){var id=rd.GetGuid(0);if(!map.TryGetValue(id,out var s))map[id]=s=new Dictionary<string,decimal>(StringComparer.OrdinalIgnoreCase);s[rd.GetString(1)]=rd.GetDecimal(2);}
        return map;
    }

    public static void Map(WebApplication app,string connectionString)
    {
        // Existencia of one article by warehouse for any signed-in screen (Handheld, consulta de precio, POS).
        app.MapGet("/api/catalog/stock/{id:guid}",(Guid id)=>Guard(async()=>{
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            var map=await StockByProduct(db,id);
            return Results.Ok(new {stock=map.TryGetValue(id,out var s)?s:new Dictionary<string,decimal>()});
        })).RequireAuthorization();
        app.Lifetime.ApplicationStarted.Register(()=>_=Task.Run(async()=>{
            var stop=app.Lifetime.ApplicationStopping;
            using var timer=new PeriodicTimer(TimeSpan.FromMinutes(15));
            try
            {
                do
                {
                    try{var n=await SwitchOffFinishedDynamics(connectionString,stop);if(n>0)app.Logger.LogInformation("Dinámicas finalizadas desactivadas: {Count}",n);}
                    catch(OperationCanceledException) when(stop.IsCancellationRequested){return;}
                    catch(Exception ex){app.Logger.LogWarning("Apagado de dinámicas finalizadas falló: {Type}",ex.GetType().Name);}
                }
                while(await timer.WaitForNextTickAsync(stop).ConfigureAwait(false));
            }
            catch(OperationCanceledException){}
        }));
        // Shared read model for the original provider-code and dynamics screens.
        app.MapGet("/api/catalog/modules", (int? page,int? size,string? scope,Guid? id)=>Guard(async()=>{
            int n=page??1;if(n<1||n>100000)throw new ArgumentException("Página inválida.");
            // Loading 18k products 100 at a time took ~77 s; the screens ask for 2000 per page (~5 s total).
            int s=size??100;if(s<1||s>2000)throw new ArgumentException("Tamaño de página inválido.");
            // scope=dynamics: only the products that have a dynamic (switched on, or off but with its dates in
            // Precios), so Dinámicas does not download the whole catalog; id: one product (Agregar producto);
            // scope=providerCodes: only the products with a Código proveedor (the Código proveedor screen).
            if(scope is not (null or "" or "dynamics" or "providerCodes"))throw new ArgumentException("Consulta inválida.");
            var where=id is not null?"WHERE p.DeletedAt IS NULL AND p.ProductId=@id":scope=="providerCodes"?"""
                WHERE p.DeletedAt IS NULL AND EXISTS(SELECT 1 FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General'
                   AND f.FieldName=N'referencia' AND LTRIM(RTRIM(f.FieldValue))<>N'')
                """:scope=="dynamics"?"""
                WHERE p.DeletedAt IS NULL AND (CHARINDEX(N'"scannerEnabled":true',e.OtherJson)>0 OR CHARINDEX(N'"scaleEnabled":true',e.OtherJson)>0
                   OR EXISTS(SELECT 1 FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'Precios'
                      AND f.FieldName IN(N'scannerInicio',N'scannerFin',N'escalaInicio',N'escalaFin') AND LTRIM(RTRIM(f.FieldValue))<>N''))
                """:"WHERE p.DeletedAt IS NULL";
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            // SQL Server 2014 has no JSON functions: identifiers come back as FOR XML and the
            // promotions object is extracted in C#. OtherJson is only sent when it holds promotions,
            // so product photos stored there are not transferred for every catalog row.
            await using var cmd=Cmd(db,null,"""
                SELECT p.ProductId,p.Code,p.Barcode,p.Name,p.Version,e.GeneralJson,e.PricesJson,
                       CASE WHEN CHARINDEX(N'"promotions"',e.OtherJson)>0 THEN e.OtherJson END,r.Amount,r.Currency,
                       CAST((SELECT i.Identifier AS c FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId ORDER BY i.Identifier FOR XML PATH(''),TYPE) AS nvarchar(max)),
                       COALESCE(contact.Code,supplier.SupplierId),COALESCE(contact.Name,supplier.SupplierName),p.Weight,p.WeightUnit
                FROM dbo.POS365_Product p
                LEFT JOIN dbo.POS365_ProductExtended e ON e.ProductId=p.ProductId
                LEFT JOIN dbo.POS365_ProductPrice r ON r.ProductId=p.ProductId AND r.ListNumber=0
                OUTER APPLY (SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f
                    WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'proveedor'
                    ORDER BY f.FieldIndex) provider
                LEFT JOIN dbo.POS365_PurchaseSupplier supplier ON supplier.SupplierId=provider.FieldValue
                LEFT JOIN dbo.POS365_Contact contact ON contact.ContactId=provider.FieldValue
                """+" "+where+" "+"""
                ORDER BY p.Code,p.ProductId OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY
                """,("@offset",(n-1)*s),("@take",s+1),("@id",id));
            await using var rd=await cmd.ExecuteReaderAsync();var items=new List<object>();
            while(await rd.ReadAsync()){
                JsonElement Fields(int i,string fallback)=>JsonSerializer.Deserialize<JsonElement>(rd.IsDBNull(i)?fallback:rd.GetString(i));
                JsonElement Promotions(int i){
                    // Same result JSON_QUERY gave: the promotions object, or {} when absent or not an object.
                    if(!rd.IsDBNull(i)){
                        try{
                            using var other=JsonDocument.Parse(rd.GetString(i));
                            if(other.RootElement.ValueKind==JsonValueKind.Object&&other.RootElement.TryGetProperty("promotions",out var p)&&p.ValueKind==JsonValueKind.Object)
                                return p.Clone();
                        }catch(JsonException){}
                    }
                    return JsonSerializer.Deserialize<JsonElement>("{}");
                }
                var codes=rd.IsDBNull(10)?Array.Empty<string>():
                    System.Xml.Linq.XElement.Parse("<r>"+rd.GetString(10)+"</r>").Elements("c").Select(x=>x.Value).ToArray();
                items.Add(new {id=rd.GetGuid(0),code=rd.GetString(1),barcode=rd.GetString(2),name=rd.GetString(3),
                    version=Convert.ToBase64String((byte[])rd[4]),general=WithWeight(rd.IsDBNull(5)?"[]":rd.GetString(5),NullableDecimal(rd,13),NullableString(rd,14)),prices=Fields(6,"[]"),
                    promotions=Promotions(7),price=rd.IsDBNull(8)?(decimal?)null:rd.GetDecimal(8),
                    currency=rd.IsDBNull(9)?"Colón":rd.GetString(9),codes,
                    supplierId=rd.IsDBNull(11)?"":rd.GetString(11),supplierName=rd.IsDBNull(12)?"":rd.GetString(12)});
            }
            return Results.Ok(new {items=items.Take(s),hasMore=items.Count>s});
        })).RequireAuthorization(p=>p.RequireRole("Admin"));
        // Código proveedor: only what that screen shows (codes, name, supplier and manufacturer ids) for the
        // articles with a Código proveedor, in one query instead of the full catalog pages.
        app.MapGet("/api/catalog/provider-codes",()=>Guard(async()=>
        {
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var cmd=Cmd(db,null,"""
                SELECT p.Code,p.Barcode,p.Name,LTRIM(RTRIM(ref.FieldValue)),ISNULL(sup.FieldValue,N''),ISNULL(fab.FieldValue,N''),
                       CAST((SELECT i.Identifier AS c FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId ORDER BY i.Identifier FOR XML PATH(''),TYPE) AS nvarchar(max))
                FROM dbo.POS365_Product p
                CROSS APPLY (SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'referencia' ORDER BY f.FieldIndex) ref
                OUTER APPLY (SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'proveedor' ORDER BY f.FieldIndex) sup
                OUTER APPLY (SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'fabricante' ORDER BY f.FieldIndex) fab
                WHERE p.DeletedAt IS NULL AND LTRIM(RTRIM(ref.FieldValue))<>N''
                ORDER BY LTRIM(RTRIM(ref.FieldValue)),p.Name,p.Code
                """);
            await using var rd=await cmd.ExecuteReaderAsync();var items=new List<object>();
            while(await rd.ReadAsync())
                items.Add(new {code=rd.GetString(0),barcode=rd.GetString(1),name=rd.GetString(2),reference=rd.GetString(3),supplier=rd.GetString(4),manufacturer=rd.GetString(5),
                    codes=rd.IsDBNull(6)?Array.Empty<string>():System.Xml.Linq.XElement.Parse("<r>"+rd.GetString(6)+"</r>").Elements("c").Select(x=>x.Value).ToArray()});
            return Results.Ok(new {items});
        })).RequireAuthorization(p=>p.RequireRole("Admin"));

        // A dynamics edit updates only the promotion fields, with optimistic concurrency.
        app.MapPut("/api/catalog/modules/{id:guid}/promotion",(Guid id,PromotionEdit input)=>Guard(async()=>{
            if(input.Type is not ("scanner" or "scale"))throw new ArgumentException("Tipo de dinámica inválido.");
            if(!DateOnly.TryParseExact(input.Start,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var start)||
               !DateOnly.TryParseExact(input.End,"yyyy-MM-dd",System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.None,out var end)||end<start)
                throw new ArgumentException("Fechas de vigencia inválidas.");
            // Saving turns the dynamic on; one that already ended would be switched off again by itself.
            if(string.CompareOrdinal(input.End,CostaRicaToday())<0)
                throw new ArgumentException("La fecha de finalización ya pasó. Ponga una fecha de hoy en adelante.");
            bool scanner=input.Type=="scanner";
            if(scanner && (input.Discount is not decimal discount || discount<0||discount>100||decimal.Round(discount,2)!=discount))
                throw new ArgumentException("El descuento debe estar entre 0 y 100% con dos decimales.");
            if(!scanner && (input.Units is not int units||units<1||input.UnitPrice is not decimal unitPrice||unitPrice<0||unitPrice>99999999999999m||decimal.Round(unitPrice,2)!=unitPrice))
                throw new ArgumentException("Cantidad por combo o precio unitario inválido.");
            byte[] version;
            try{version=Convert.FromBase64String(input.Version??"");}catch(FormatException){throw new ArgumentException("Versión de artículo inválida.");}
            if(version.Length!=8)throw new ArgumentException("Versión de artículo inválida.");
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync();
            await using(var touch=Cmd(db,tx,"UPDATE dbo.POS365_Product SET UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id AND Version=@v",("@id",id),("@v",version)))
                if(await touch.ExecuteNonQueryAsync()!=1)throw new CatalogConflict("El artículo cambió. Vuelva a abrir Dinámicas y repita el cambio.");
            await using(var init=Cmd(db,tx,"IF NOT EXISTS(SELECT 1 FROM dbo.POS365_ProductExtended WHERE ProductId=@id) INSERT dbo.POS365_ProductExtended(ProductId,GeneralJson,CostsJson,PricesJson,OtherJson) VALUES(@id,N'[]',N'[]',N'[]',N'{}')",("@id",id)))await init.ExecuteNonQueryAsync();
            string pricesRaw,otherRaw;
            await using(var read=Cmd(db,tx,"SELECT PricesJson,OtherJson FROM dbo.POS365_ProductExtended WHERE ProductId=@id",("@id",id)))
            await using(var rd=await read.ExecuteReaderAsync()){
                if(!await rd.ReadAsync())throw new CatalogConflict("Artículo no encontrado.");
                pricesRaw=rd.GetString(0);otherRaw=rd.GetString(1);
            }
            var prices=System.Text.Json.Nodes.JsonNode.Parse(pricesRaw)!.AsArray();
            var other=System.Text.Json.Nodes.JsonNode.Parse(otherRaw)!.AsObject();
            var promotions=other["promotions"] as System.Text.Json.Nodes.JsonObject;
            if(promotions is null){promotions=new System.Text.Json.Nodes.JsonObject();other["promotions"]=promotions;}
            promotions["scannerEnabled"]=scanner;promotions["scaleEnabled"]=!scanner;
            var changes=new List<(int Index,string Name,string Value,bool? Checked)>();
            void SetField(string name,string value,bool? check=null){
                int index=-1;
                for(int i=0;i<prices.Count;i++)
                    if(prices[i] is System.Text.Json.Nodes.JsonArray row && row.Count>=3 && row[0]?.GetValue<string>()==name){index=i;break;}
                if(index<0){
                    index=prices.Count;
                    prices.Add(new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(name),System.Text.Json.Nodes.JsonValue.Create(value),System.Text.Json.Nodes.JsonValue.Create(check)));
                }else{
                    var row=prices[index]!.AsArray();
                    row[1]=System.Text.Json.Nodes.JsonValue.Create(value);
                    row[2]=System.Text.Json.Nodes.JsonValue.Create(check);
                }
                changes.Add((index,name,value,check));
            }
            string Number(decimal value)=>value.ToString("0.00",System.Globalization.CultureInfo.InvariantCulture);
            SetField("descScanner","on",scanner);
            var prefix=scanner?"scanner":"escala";
            SetField(prefix+"Inicio",input.Start);SetField(prefix+"Fin",input.End);
            if(scanner)SetField("scannerDescuento",Number(input.Discount!.Value));
            else {SetField("escalaCantidad",input.Units!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));SetField("escalaPrecio",Number(input.UnitPrice!.Value));}
            var newPrices=prices.ToJsonString();var newOther=other.ToJsonString();
            await using(var update=Cmd(db,tx,"UPDATE dbo.POS365_ProductExtended SET PricesJson=@prices,OtherJson=@other,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id",("@id",id),("@prices",newPrices),("@other",newOther)))
                await update.ExecuteNonQueryAsync();
            foreach(var f in changes){
                await using var field=Cmd(db,tx,"""
                    UPDATE dbo.POS365_ProductField SET FieldName=@name,FieldValue=@value,IsChecked=@checked WHERE ProductId=@id AND Section=N'Precios' AND FieldIndex=@index;
                    IF @@ROWCOUNT=0 INSERT dbo.POS365_ProductField(ProductId,Section,FieldIndex,FieldName,FieldValue,IsChecked) VALUES(@id,N'Precios',@index,@name,@value,@checked);
                    """,("@id",id),("@index",f.Index),("@name",f.Name),("@value",f.Value),("@checked",f.Checked));
                await field.ExecuteNonQueryAsync();
            }
            byte[] nextVersion;
            await using(var readVersion=Cmd(db,tx,"SELECT Version FROM dbo.POS365_Product WHERE ProductId=@id",("@id",id)))nextVersion=(byte[])(await readVersion.ExecuteScalarAsync())!;
            await tx.CommitAsync();
            return Results.Ok(new {version=Convert.ToBase64String(nextVersion),prices=JsonSerializer.Deserialize<JsonElement>(newPrices),promotions=JsonSerializer.Deserialize<JsonElement>(promotions.ToJsonString())});
        })).RequireAuthorization(p=>p.RequireRole("Admin"));

        // The Activada/Desactivada switch of Dinámicas: the same flags the Precios tab writes
        // (promotions.scannerEnabled/scaleEnabled and the descScanner check), keeping the
        // discount, combo and dates so the dynamic can be turned back on as it was.
        app.MapPut("/api/catalog/modules/{id:guid}/promotion/state",(Guid id,PromotionSwitch input)=>Guard(async()=>{
            if(input.Type is not ("scanner" or "scale"))throw new ArgumentException("Tipo de dinámica inválido.");
            bool scanner=input.Type=="scanner";
            byte[] version;
            try{version=Convert.FromBase64String(input.Version??"");}catch(FormatException){throw new ArgumentException("Versión de artículo inválida.");}
            if(version.Length!=8)throw new ArgumentException("Versión de artículo inválida.");
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync();
            await using(var touch=Cmd(db,tx,"UPDATE dbo.POS365_Product SET UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id AND Version=@v",("@id",id),("@v",version)))
                if(await touch.ExecuteNonQueryAsync()!=1)throw new CatalogConflict("El artículo cambió en otra pantalla. Dinámicas se recargó; repita el cambio.");
            string pricesRaw,otherRaw;
            await using(var read=Cmd(db,tx,"SELECT PricesJson,OtherJson FROM dbo.POS365_ProductExtended WHERE ProductId=@id",("@id",id)))
            await using(var rd=await read.ExecuteReaderAsync()){
                if(!await rd.ReadAsync())throw new ArgumentException("El artículo no tiene dinámica guardada.");
                pricesRaw=rd.GetString(0);otherRaw=rd.GetString(1);
            }
            var prices=System.Text.Json.Nodes.JsonNode.Parse(pricesRaw)!.AsArray();
            var other=System.Text.Json.Nodes.JsonNode.Parse(otherRaw)!.AsObject();
            string Value(string name){
                foreach(var item in prices)
                    if(item is System.Text.Json.Nodes.JsonArray row && row.Count>=2 && row[0]?.GetValue<string>()==name)
                        return row[1]?.GetValue<string>()??"";
                return "";
            }
            var prefix=scanner?"scanner":"escala";
            if(input.Enabled && (Value(prefix+"Inicio")=="" || Value(prefix+"Fin")=="" || (scanner?Value("scannerDescuento")=="":Value("escalaPrecio")=="")))
                throw new ArgumentException("La dinámica está incompleta: use Modificar dinámica para completarla.");
            if(input.Enabled && string.CompareOrdinal(Value(prefix+"Fin"),Value(prefix+"Inicio"))<0)
                throw new ArgumentException("La fecha de finalización es anterior al inicio. Use Modificar fechas para corregirla.");
            if(input.Enabled && string.CompareOrdinal(Value(prefix+"Fin"),CostaRicaToday())<0)
                throw new ArgumentException("La dinámica ya finalizó. Use Modificar fechas para darle nuevas fechas; al guardar queda activada.");
            var (newPrices,newOther,promotions)=await WritePromotionState(db,tx,id,prices,other,scanner,input.Enabled);
            byte[] nextVersion;
            await using(var readVersion=Cmd(db,tx,"SELECT Version FROM dbo.POS365_Product WHERE ProductId=@id",("@id",id)))nextVersion=(byte[])(await readVersion.ExecuteScalarAsync())!;
            await tx.CommitAsync();
            return Results.Ok(new {version=Convert.ToBase64String(nextVersion),prices=JsonSerializer.Deserialize<JsonElement>(newPrices),promotions=JsonSerializer.Deserialize<JsonElement>(promotions.ToJsonString())});
        })).RequireAuthorization(p=>p.RequireRole("Admin"));

        app.MapGet("/api/catalog/properties", (int? page,int? size)=>Guard(async()=>{
            int n=page??1;if(n<1||n>100000)throw new ArgumentException("Página inválida.");
            // Propiedad artículo asks for 1000 per page and shows the first page while the rest arrives.
            int take=size??100;if(take<1||take>2000)throw new ArgumentException("Tamaño de página inválido.");
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            // Existencia por bodega: an article with no row has 0 everywhere.
            var stocks=await StockByProduct(db,null);
            await using var cmd=Cmd(db,null,"""
                SELECT p.ProductId,p.Code,p.Barcode,p.Name,p.Cabys,p.IncludesVAT,p.Version,
                    e.GeneralJson,e.CostsJson,e.PricesJson,
                    e.OtherJson,
                    r.Amount,r.Currency,t.TaxRate,p.Weight,p.WeightUnit
                FROM dbo.POS365_Product p
                LEFT JOIN dbo.POS365_ProductExtended e ON e.ProductId=p.ProductId
                LEFT JOIN dbo.POS365_ProductPrice r ON r.ProductId=p.ProductId AND r.ListNumber=0
                LEFT JOIN dbo.POS365_ProductTax t ON t.ProductId=p.ProductId
                WHERE p.DeletedAt IS NULL
                ORDER BY p.Code,p.ProductId OFFSET @offset ROWS FETCH NEXT @take ROWS ONLY
                """,("@offset",(n-1)*take),("@take",take+1));
            await using var rd=await cmd.ExecuteReaderAsync();var items=new List<object>();
            while(await rd.ReadAsync()){
                JsonElement Fields(int i)=>JsonSerializer.Deserialize<JsonElement>(rd.IsDBNull(i)?"[]":rd.GetString(i));
                var other=JsonSerializer.Deserialize<JsonElement>(rd.IsDBNull(10)?"{}":rd.GetString(10));
                bool hasPhoto=other.ValueKind==JsonValueKind.Object && other.TryGetProperty("photo",out var photo) && photo.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && (photo.ValueKind!=JsonValueKind.String || !string.IsNullOrEmpty(photo.GetString()));
                bool photoSuspended=other.ValueKind==JsonValueKind.Object && other.TryGetProperty("photoSuspended",out var suspended) && suspended.ValueKind==JsonValueKind.True;
                items.Add(new {id=rd.GetGuid(0),code=rd.GetString(1),barcode=rd.GetString(2),name=rd.GetString(3),cabys=rd.GetString(4),includesVAT=rd.GetBoolean(5),
                    version=Convert.ToBase64String((byte[])rd[6]),general=WithWeight(rd.IsDBNull(7)?"[]":rd.GetString(7),NullableDecimal(rd,14),NullableString(rd,15)),costs=Fields(8),prices=Fields(9),
                    photoSuspended,hasPhoto,
                    price=rd.IsDBNull(11)?(decimal?)null:rd.GetDecimal(11),currency=rd.IsDBNull(12)?"":rd.GetString(12),tax=rd.IsDBNull(13)?(decimal?)null:rd.GetDecimal(13),
                    stock=stocks.TryGetValue(rd.GetGuid(0),out var stock)?stock:new Dictionary<string,decimal>()});
            }
            return Results.Ok(new {items=items.Take(take),hasMore=items.Count>take});
        })).RequireAuthorization(p=>p.RequireRole("Admin"));
        app.MapPost("/api/catalog/properties/batch",(PropertyBatch input)=>Guard(async()=>{
            if(input.Items is null || input.Items.Length is <1 or >5000 || input.Items.Select(x=>x.Id).Distinct().Count()!=input.Items.Length)
                throw new ArgumentException("Seleccione entre 1 y 5000 artículos distintos.");
            bool party=input.Field is "proveedor" or "fabricante";
            bool category=party || input.Field is "categoria1" or "categoria2" or "categoria3" or "categoria4";
            if(!category && input.Field is not ("deletePhoto" or "suspendPhoto" or "reactivatePhoto"))throw new ArgumentException("Operación inválida.");
            if(category && (string.IsNullOrWhiteSpace(input.Value)||input.Value.Length>250))throw new ArgumentException("Clasificación inválida.");
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync();
            // Proveedor and Fabricante hold a contact's id, as Artículos saves them; "__none__" leaves them unassigned.
            var value=input.Value;
            if(party && value=="__none__")value=input.Field=="proveedor"?"Sin asignar":"";
            else if(party){
                await using var check=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_Contact WHERE ContactId=@id AND Status='saved' AND IsActive=1 AND "+(input.Field=="proveedor"?"IsSupplier":"IsManufacturer")+"=1",("@id",value));
                if((int)(await check.ExecuteScalarAsync())! == 0)throw new ArgumentException(input.Field=="proveedor"?"El proveedor no existe o está inactivo en Contactos.":"El fabricante no existe o está inactivo en Contactos.");
            }
            foreach(var item in input.Items.OrderBy(x=>x.Id)){
                var version=Convert.FromBase64String(item.Version);
                await using(var lockCmd=Cmd(db,tx,"UPDATE dbo.POS365_Product SET UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id AND Version=@v",("@id",item.Id),("@v",version)))
                    if(await lockCmd.ExecuteNonQueryAsync()!=1)throw new CatalogConflict("Un artículo cambió. Recargue; no se aplicó el lote.");
                await using(var init=Cmd(db,tx,"IF NOT EXISTS(SELECT 1 FROM dbo.POS365_ProductExtended WHERE ProductId=@id) INSERT dbo.POS365_ProductExtended(ProductId,GeneralJson,CostsJson,PricesJson,OtherJson) VALUES(@id,N'[]',N'[]',N'[]',N'{}')",("@id",item.Id)))await init.ExecuteNonQueryAsync();
                if(category){
                    string raw;
                    await using(var read=Cmd(db,tx,"SELECT GeneralJson FROM dbo.POS365_ProductExtended WHERE ProductId=@id",("@id",item.Id)))raw=(string)(await read.ExecuteScalarAsync())!;
                    var array=System.Text.Json.Nodes.JsonNode.Parse(raw)!.AsArray();
                    var index=-1;for(int i=0;i<array.Count;i++)if(array[i] is System.Text.Json.Nodes.JsonArray a && a.Count>=3 && a[0]?.GetValue<string>()==input.Field){index=i;break;}
                    if(index<0){index=array.Count;array.Add(new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(input.Field),System.Text.Json.Nodes.JsonValue.Create(value),null));}
                    else array[index]!.AsArray()[1]=System.Text.Json.Nodes.JsonValue.Create(value);
                    await using var update=Cmd(db,tx,"""
                        UPDATE dbo.POS365_ProductExtended SET GeneralJson=@json,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id;
                        UPDATE dbo.POS365_ProductField SET FieldValue=@value,FieldName=@field,IsChecked=NULL WHERE ProductId=@id AND Section=N'General' AND FieldIndex=@index;
                        IF @@ROWCOUNT=0 INSERT dbo.POS365_ProductField(ProductId,Section,FieldIndex,FieldName,FieldValue,IsChecked) VALUES(@id,N'General',@index,@field,@value,NULL);
                        """,("@json",array.ToJsonString()),("@id",item.Id),("@value",value),("@field",input.Field),("@index",index));
                    await update.ExecuteNonQueryAsync();
                }else{
                    string raw;
                    await using(var read=Cmd(db,tx,"SELECT OtherJson FROM dbo.POS365_ProductExtended WHERE ProductId=@id",("@id",item.Id)))raw=(string)(await read.ExecuteScalarAsync())!;
                    var other=System.Text.Json.Nodes.JsonNode.Parse(raw)!.AsObject();
                    if(input.Field=="deletePhoto"){other.Remove("photo");other.Remove("photoSuspended");}
                    else other["photoSuspended"]=System.Text.Json.Nodes.JsonValue.Create(input.Field=="suspendPhoto");
                    await using var update=Cmd(db,tx,"UPDATE dbo.POS365_ProductExtended SET OtherJson=@json,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id",("@json",other.ToJsonString()),("@id",item.Id));
                    await update.ExecuteNonQueryAsync();
                }
            }
            await tx.CommitAsync();return Results.Ok(new {updated=input.Items.Length});
        })).RequireAuthorization(p=>p.RequireRole("Admin"));

        // Suppliers and manufacturers: the contacts of Contactos (id = the value articles keep), plus any
        // purchase-only supplier that is not a contact yet, so every saved value still shows a name.
        app.MapGet("/api/catalog/suppliers",()=>Guard(async()=>
        {
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var cmd=Cmd(db,null,"""
                SELECT ContactId,ISNULL(Code,N''),ISNULL(Name,N''),IsSupplier,IsManufacturer,IsActive FROM dbo.POS365_Contact
                WHERE Status='saved' AND (IsSupplier=1 OR IsManufacturer=1)
                UNION ALL
                SELECT s.SupplierId,N'',ISNULL(s.SupplierName,N''),CAST(1 AS bit),CAST(0 AS bit),CAST(1 AS bit) FROM dbo.POS365_PurchaseSupplier s
                WHERE NOT EXISTS(SELECT 1 FROM dbo.POS365_Contact c WHERE c.ContactId=s.SupplierId)
                ORDER BY 3,1
                """);
            await using var rd=await cmd.ExecuteReaderAsync();var items=new List<object>();
            while(await rd.ReadAsync())items.Add(new {id=rd.GetString(0),code=rd.GetString(1),name=rd.GetString(2),supplier=rd.GetBoolean(3),manufacturer=rd.GetBoolean(4),active=rd.GetBoolean(5)});
            return Results.Ok(new {items});
        }));
        app.MapGet("/api/catalog/native/{id:guid}",(Guid id)=>Guard(async()=>
        {
            await using var db=new SqlConnection(connectionString);
            await db.OpenAsync();
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.ReadCommitted);
            var product=await Read(db,tx,id);
            if(product is null)return Results.NotFound(new {error="Artículo SQL no encontrado."});
            await using var cmd=Cmd(db,tx,"""
                SELECT e.GeneralJson,e.CostsJson,e.PricesJson,e.OtherJson,p.Weight,p.WeightUnit
                FROM dbo.POS365_Product p LEFT JOIN dbo.POS365_ProductExtended e ON e.ProductId=p.ProductId WHERE p.ProductId=@id
                """,("@id",id));
            JsonElement? general=null,costs=null,prices=null,other=null;
            await using(var r=await cmd.ExecuteReaderAsync())
            {
                if(await r.ReadAsync()&&!r.IsDBNull(0))
                {
                    general=WithWeight(r.GetString(0),NullableDecimal(r,4),NullableString(r,5));
                    costs=JsonSerializer.Deserialize<JsonElement>(r.GetString(1));
                    prices=JsonSerializer.Deserialize<JsonElement>(r.GetString(2));
                    other=JsonSerializer.Deserialize<JsonElement>(r.GetString(3));
                }
            }
            await tx.CommitAsync();
            return Results.Ok(new {product, general, costs, prices, other});
        }));
        app.MapPut("/api/catalog/native/{id:guid}",(Guid id,NativeArticle article)=>Guard(async()=>
        {
            if(article.Product is null || article.Product.Id!=id)
                throw new ArgumentException("Identificador de artículo incorrecto.");
            await using var db=new SqlConnection(connectionString);
            await db.OpenAsync();
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync();
            await SaveNative(db,tx,article);
            var saved=await Read(db,tx,id);
            await tx.CommitAsync();
            return Results.Ok(new {product=saved,extendedSaved=true,fields=new[]{"General","Costos","Precios"}});
        }));
        // Artículos › Exclusión: only an article with no stock in any warehouse. Its full record goes to
        // POS365_ProductDeleted and it leaves every screen; adding it again later creates a new article.
        app.MapPost("/api/catalog/native/{id:guid}/delete",(Guid id,ArticleDeletion input,HttpContext context)=>Guard(async()=>
        {
            byte[] version;
            try{version=Convert.FromBase64String(input?.Version??"");}catch(FormatException){throw new ArgumentException("Versión de artículo inválida.");}
            if(version.Length!=8)throw new ArgumentException("Versión de artículo inválida.");
            var key=id.ToString();
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync();
            await using(var touch=Cmd(db,tx,"UPDATE dbo.POS365_Product SET UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id AND Version=@v AND DeletedAt IS NULL",("@id",id),("@v",version)))
                if(await touch.ExecuteNonQueryAsync()!=1)throw new CatalogConflict("El artículo cambió o ya fue excluido. Vuelva a buscarlo antes de excluirlo.");
            var stocked=new List<string>();
            await using(var stock=Cmd(db,tx,"SELECT Warehouse,Quantity FROM dbo.POS365_ProductStock WITH(UPDLOCK,HOLDLOCK) WHERE ProductId=@id AND Quantity<>0 ORDER BY Warehouse",("@id",id)))
            await using(var rd=await stock.ExecuteReaderAsync())
                while(await rd.ReadAsync())stocked.Add("bodega "+rd.GetString(0)+": "+rd.GetDecimal(1).ToString("0.####",System.Globalization.CultureInfo.InvariantCulture));
            if(stocked.Count>0)throw new ArgumentException("No se puede excluir: el artículo tiene inventario ("+string.Join(", ",stocked)+"). Déjelo en 0 antes de excluirlo.");
            string code,barcode,name;
            await using(var read=Cmd(db,tx,"SELECT Code,Barcode,Name FROM dbo.POS365_Product WHERE ProductId=@id",("@id",id)))
            await using(var rd=await read.ExecuteReaderAsync()){await rd.ReadAsync();code=rd.GetString(0);barcode=rd.GetString(1);name=rd.GetString(2);}
            var snapshot=new System.Text.Json.Nodes.JsonObject{["POS365_Product"]=await Rows(db,tx,"SELECT * FROM dbo.POS365_Product WHERE ProductId=@id",("@id",id))};
            foreach(var table in ArticleOwnTables)
                snapshot[table]=await Rows(db,tx,"SELECT * FROM dbo."+table+" WHERE ProductId=@id",("@id",id));
            snapshot["POS365_ProductRestriction"]=await Rows(db,tx,"SELECT * FROM dbo.POS365_ProductRestriction WHERE Product=@key",("@key",key));
            bool history;
            await using(var check=Cmd(db,tx,"SELECT CASE WHEN "+string.Join(" OR ",ArticleHistoryTables.Select(t=>"EXISTS(SELECT 1 FROM dbo."+t+" WHERE ProductId=@id)"))+
                " OR EXISTS(SELECT 1 FROM dbo.POS365_LotMovement WHERE ProductKey=@key) OR EXISTS(SELECT 1 FROM dbo.POS365_LotMovementEntry WHERE ProductKey=@key) THEN 1 ELSE 0 END",("@id",id),("@key",key)))
                history=(int)(await check.ExecuteScalarAsync())! == 1;
            await using(var archive=Cmd(db,tx,"""
                INSERT dbo.POS365_ProductDeleted(DeletionId,ProductId,Code,Barcode,Name,SnapshotJson,KeptForHistory,DeletedBy)
                VALUES(NEWID(),@id,@code,@barcode,@name,@snapshot,@history,@user)
                """,("@id",id),("@code",code),("@barcode",barcode),("@name",name),("@snapshot",snapshot.ToJsonString()),("@history",history),("@user",context.User.Identity?.Name??"")))
                await archive.ExecuteNonQueryAsync();
            await using(var clear=Cmd(db,tx,string.Join(";",ArticleOwnTables.Select(t=>"DELETE dbo."+t+" WHERE ProductId=@id"))+";DELETE dbo.POS365_ProductRestriction WHERE Product=@key;",("@id",id),("@key",key)))
                await clear.ExecuteNonQueryAsync();
            // Sales, purchases and other movements point to the article, so its row stays for them, marked as
            // excluded, with a code that frees the old ones and still says which article it was.
            var placeholder=(code.Length>120?code[..120]:code)+" · excluido "+id.ToString("N");
            await using(var remove=Cmd(db,tx,history
                ?"UPDATE dbo.POS365_Product SET DeletedAt=SYSUTCDATETIME(),Code=@placeholder,Barcode=@placeholder WHERE ProductId=@id"
                :"DELETE dbo.POS365_Product WHERE ProductId=@id",("@id",id),("@placeholder",placeholder)))
                if(await remove.ExecuteNonQueryAsync()!=1)throw new CatalogConflict("El artículo cambió. Vuelva a buscarlo antes de excluirlo.");
            await tx.CommitAsync();
            return Results.Ok(new {deleted=true,code,name,keptForHistory=history});
        }));

        app.MapGet("/api/catalog/products",(string? q,int? page)=>Guard(async()=>
        {
            var query=(q??"").Trim(); if(query.Length>100) throw new ArgumentException("Busqueda demasiado larga.");
            int p=page??1; if(p<1||p>100000) throw new ArgumentException("Pagina invalida.");
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            // Exact = the text is one of the product's codes (internal, barcode, extra identifier or the
            // supplier reference); those rows come first so a typed or scanned code loads directly.
            await using var cmd=Cmd(db,null,"""
                SELECT p.ProductId,p.Code,p.Barcode,p.Name,r.Amount,r.Currency,p.Version,x.Exact
                FROM dbo.POS365_Product p LEFT JOIN dbo.POS365_ProductPrice r ON r.ProductId=p.ProductId AND r.ListNumber=0
                CROSS APPLY (SELECT CASE WHEN @q<>N'' AND (p.Code=@q OR p.Barcode=@q
                    OR EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId AND i.Identifier=@q)
                    OR EXISTS(SELECT 1 FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'referencia' AND f.FieldValue=@q))
                    THEN 1 ELSE 0 END AS Exact) x
                WHERE p.DeletedAt IS NULL AND (@q=N'' OR CHARINDEX(@q,p.Name)>0 OR x.Exact=1)
                ORDER BY x.Exact DESC,p.Code OFFSET @offset ROWS FETCH NEXT 51 ROWS ONLY
                """,("@q",query),("@offset",(p-1)*50));
            var rows=new List<object>();await using var reader=await cmd.ExecuteReaderAsync();
            while(await reader.ReadAsync()) rows.Add(new {id=reader.GetGuid(0),code=reader.GetString(1),barcode=reader.GetString(2),name=reader.GetString(3),price=reader.IsDBNull(4)?(decimal?)null:reader.GetDecimal(4),currency=reader.IsDBNull(5)?"":reader.GetString(5),version=Convert.ToBase64String((byte[])reader[6]),exact=reader.GetInt32(7)==1});
            return Results.Ok(new {items=rows.Take(50),page=p,hasMore=rows.Count>50});
        }));
        // Mantenimiento de artículos -> F2: 20 articles per page whose name has every typed word or
        // whose code (internal, barcode, supplier code or extra identifier) contains the text.
        app.MapGet("/api/catalog/products/lookup",(string? q,int? page,string? maker)=>Guard(async()=>
        {
            var query=(q??"").Trim(); if(query.Length>100) throw new ArgumentException("Busqueda demasiado larga.");
            int p=page??1; if(p<1||p>100000) throw new ArgumentException("Pagina invalida.");
            var words=query.Split(' ',StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries).Take(8).ToArray();
            var manufacturer=(maker??"").Trim(); if(manufacturer.Length>200) throw new ArgumentException("Fabricante invalido.");
            var values=new List<(string,object?)>{("@q",query),("@offset",(p-1)*20),("@maker",manufacturer)};
            var name=new StringBuilder("1=1");
            for(int i=0;i<words.Length;i++){name.Append($" AND CHARINDEX(@w{i},p.Name)>0");values.Add(($"@w{i}",words[i]));}
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var cmd=Cmd(db,null,$"""
                SELECT p.ProductId,p.Code,p.Barcode,p.Name,p.Cabys,r.Amount,r.Currency,
                    ISNULL(ref.FieldValue,N''),rep.FieldValue,pro.FieldValue,x.Exact,COUNT(*) OVER(),ISNULL(sup.FieldValue,N''),ISNULL(fab.FieldValue,N''),COALESCE(sc.Name,ps.SupplierName,N'')
                FROM dbo.POS365_Product p
                LEFT JOIN dbo.POS365_ProductPrice r ON r.ProductId=p.ProductId AND r.ListNumber=0
                OUTER APPLY (SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'referencia' ORDER BY f.FieldIndex) ref
                OUTER APPLY (SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'Costos' AND f.FieldName=N'crc_reposicion' ORDER BY f.FieldIndex) rep
                OUTER APPLY (SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'Costos' AND f.FieldName=N'crc_promedio' ORDER BY f.FieldIndex) pro
                OUTER APPLY (SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'proveedor' ORDER BY f.FieldIndex) sup
                LEFT JOIN dbo.POS365_Contact sc ON sc.ContactId=sup.FieldValue
                LEFT JOIN dbo.POS365_PurchaseSupplier ps ON ps.SupplierId=sup.FieldValue
                OUTER APPLY (SELECT TOP(1) f.FieldValue FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'fabricante' ORDER BY f.FieldIndex) fab
                CROSS APPLY (SELECT CASE WHEN @q<>N'' AND (p.Code=@q OR p.Barcode=@q OR ref.FieldValue=@q
                    OR EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId AND i.Identifier=@q)) THEN 1 ELSE 0 END AS Exact) x
                WHERE p.DeletedAt IS NULL AND (@maker=N'' OR (@maker=N'__none__' AND ISNULL(fab.FieldValue,N'')=N'') OR fab.FieldValue=@maker) AND (@q=N'' OR ({name}) OR CHARINDEX(@q,p.Code)>0 OR CHARINDEX(@q,p.Barcode)>0 OR CHARINDEX(@q,ref.FieldValue)>0
                    OR EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId AND CHARINDEX(@q,i.Identifier)>0))
                ORDER BY x.Exact DESC,p.Name,p.Code OFFSET @offset ROWS FETCH NEXT 20 ROWS ONLY
                """,values.ToArray());
            var rows=new List<object>();int total=0;await using var reader=await cmd.ExecuteReaderAsync();
            while(await reader.ReadAsync()){
                string? Text(int i)=>reader.IsDBNull(i)?null:reader.GetString(i);
                total=reader.GetInt32(11);
                rows.Add(new {id=reader.GetGuid(0),code=reader.GetString(1),barcode=reader.GetString(2),name=reader.GetString(3),cabys=reader.GetString(4),
                    price=reader.IsDBNull(5)?(decimal?)null:reader.GetDecimal(5),currency=Text(6)??"",supplierCode=reader.GetString(7),
                    costs=new {reposicion=Text(8),promedio=Text(9)},supplier=reader.GetString(12),supplierName=reader.GetString(14),manufacturer=reader.GetString(13),exact=reader.GetInt32(10)==1});
            }
            return Results.Ok(new {items=rows,page=p,pageSize=20,total});
        }));
        // F6 · Historial de movimientos: the saved records (in their 1.97 form) that carry this article, so the
        // screen applies the 1.97 rule to SQL data. Facturación interna comes from /api/internal-documents.
        app.MapGet("/api/catalog/products/{id:guid}/movements",(Guid id,CancellationToken ct)=>Guard(async()=>
        {
            await using var db=new SqlConnection(connectionString);await db.OpenAsync(ct);
            return Results.Ok(await Movements(db,null,id,ct));
        }));
        app.MapGet("/api/catalog/products/{id:guid}",(Guid id)=>Guard(async()=>
        {
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.RepeatableRead);
            var product=await Read(db,tx,id);await tx.CommitAsync();
            return product is null?Results.NotFound():Results.Ok(product);
        }));
        app.MapPut("/api/catalog/products/{id:guid}",(Guid id,CatalogProduct product)=>Guard(async()=>
        {
            if(id!=product.Id) throw new ArgumentException("Identificador no coincide.");
            product=CatalogValidation.Normalize(product);
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync();
            await Write(db,tx,product);
            var saved=await Read(db,tx,id);await tx.CommitAsync();return Results.Ok(saved);
        }));
        app.MapPost("/api/catalog/import",(CatalogImport input)=>Guard(async()=>
        {
            var products=CatalogValidation.ReadBackup(input.Backup);
            string hash=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input.Backup.GetRawText())));
            await using var db=new SqlConnection(connectionString);await db.OpenAsync();
            await using var tx=(SqlTransaction)await db.BeginTransactionAsync();
            await using(var existing=Cmd(db,tx,"SELECT ProductCount FROM dbo.POS365_CatalogImport WHERE ContentHash=@hash",("@hash",hash)))
            {
                if(await existing.ExecuteScalarAsync() is int count)
                    return Results.Ok(new {alreadyImported=true,count,hash,message="Este archivo ya fue importado. No se cambiaron articulos."});
            }
            var known=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using(var ids=Cmd(db,tx,"SELECT Identifier FROM dbo.POS365_ProductIdentifier"))
            await using(var reader=await ids.ExecuteReaderAsync())
                while(await reader.ReadAsync()) known.Add(reader.GetString(0));
            var conflicts=products.SelectMany(p=>p.Codes).Where(known.Contains).Distinct().Take(20).ToArray();
            if(conflicts.Length>0) throw new CatalogConflict("El archivo coincide con codigos ya existentes: "+string.Join(", ",conflicts)+". No se sobrescribiran articulos; no se importo nada.");
            if(!input.Confirm) return Results.Ok(new {preview=true,count=products.Count,hash,message="Solo articulos y precios. Ventas, compras, existencias y contactos no se importan en esta etapa."});
            foreach(var product in products) await Write(db,tx,product);
            await using(var mark=Cmd(db,tx,"INSERT dbo.POS365_CatalogImport(ContentHash,ProductCount) VALUES(@hash,@count)",("@hash",hash),("@count",products.Count))) await mark.ExecuteNonQueryAsync();
            await tx.CommitAsync();return Results.Ok(new {imported=true,count=products.Count,hash});
        }));
    }
    // Peso / Unidad (Especificaciones) live in POS365_Product.Weight / WeightUnit (schema 32). The screen keeps
    // its old field names: volumen = the amount, unidadVolumen = g, kg, mg, l, ml, m3, und or hojas.
    static readonly Dictionary<string,string> WeightUnitToDb=new(StringComparer.OrdinalIgnoreCase)
        {["g"]="GR",["kg"]="KG",["mg"]="MG",["l"]="L",["ml"]="ML",["m3"]="M3",["und"]="UND",["hojas"]="HOJAS"};
    static string WeightUnitToScreen(string? db)=>db is null?"":WeightUnitToDb.FirstOrDefault(x=>x.Value==db).Key??"";
    static (decimal? Weight,string? Unit) WeightFromForm(string amount,string unit)
    {
        decimal? weight=null;
        if(amount.Length>0)
        {
            if(!decimal.TryParse(amount,System.Globalization.NumberStyles.Number,System.Globalization.CultureInfo.InvariantCulture,out var w)||
               w<0||w>99999999999999m||decimal.Round(w,4)!=w)
                throw new ArgumentException("Peso inválido: use un número mayor o igual a 0 con hasta 4 decimales.");
            weight=w;
        }
        string? dbUnit=null;
        if(unit.Length>0&&!WeightUnitToDb.TryGetValue(unit,out dbUnit))throw new ArgumentException("Unidad de peso inválida.");
        return (weight,dbUnit);
    }
    // The General fields as the screen reads them, with Peso / Unidad taken from their columns.
    static JsonElement WithWeight(string generalJson,decimal? weight,string? unit)
    {
        var array=System.Text.Json.Nodes.JsonNode.Parse(generalJson) as System.Text.Json.Nodes.JsonArray;
        if(array is null)return JsonSerializer.Deserialize<JsonElement>(generalJson);
        void Set(string name,string value)
        {
            foreach(var entry in array)
                if(entry is System.Text.Json.Nodes.JsonArray a&&a.Count>=3&&a[0] is System.Text.Json.Nodes.JsonValue v&&v.TryGetValue<string>(out var n)&&n==name)
                { a[1]=System.Text.Json.Nodes.JsonValue.Create(value);return; }
            if(value.Length>0)array.Add(new System.Text.Json.Nodes.JsonArray(System.Text.Json.Nodes.JsonValue.Create(name),System.Text.Json.Nodes.JsonValue.Create(value),null));
        }
        Set("volumen",weight is decimal w?w.ToString("0.####",System.Globalization.CultureInfo.InvariantCulture):"");
        Set("unidadVolumen",WeightUnitToScreen(unit));
        return JsonSerializer.Deserialize<JsonElement>(array.ToJsonString());
    }
    static decimal? NullableDecimal(SqlDataReader rd,int i)=>rd.IsDBNull(i)?null:rd.GetDecimal(i);
    static string? NullableString(SqlDataReader rd,int i)=>rd.IsDBNull(i)?null:rd.GetString(i);
    // The Artículos screen save (also used by Compras for the new articles of an XML, in the purchase transaction).
    // Many article fields in a few statements: one INSERT per field (about 40 per article) made a purchase that creates
    // or updates many articles slow.
    internal static async Task InsertFields(SqlConnection db,SqlTransaction tx,Guid id,IReadOnlyList<(string Section,int Index,string Name,string Value,bool? Checked)> fields,CancellationToken ct=default)
    {
        for(var start=0;start<fields.Count;start+=300)
        {
            var count=Math.Min(300,fields.Count-start);
            var sql=new System.Text.StringBuilder("INSERT dbo.POS365_ProductField(ProductId,Section,FieldIndex,FieldName,FieldValue,IsChecked) VALUES");
            await using var cmd=new SqlCommand("",db,tx){CommandTimeout=60};
            cmd.Parameters.AddWithValue("@id",id);
            for(var i=0;i<count;i++)
            {
                var f=fields[start+i];
                sql.Append(i==0?"":",").Append("(@id,@s").Append(i).Append(",@x").Append(i).Append(",@n").Append(i).Append(",@v").Append(i).Append(",@c").Append(i).Append(')');
                cmd.Parameters.AddWithValue("@s"+i,f.Section);cmd.Parameters.AddWithValue("@x"+i,f.Index);cmd.Parameters.AddWithValue("@n"+i,f.Name);
                cmd.Parameters.AddWithValue("@v"+i,(object?)f.Value??DBNull.Value);cmd.Parameters.AddWithValue("@c"+i,(object?)f.Checked??DBNull.Value);
            }
            cmd.CommandText=sql.ToString();
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }
    // checkSupplierCode=false: the caller already checked the supplier codes of all its articles in one query.
    // A GS1 bar code that cannot be a supplier's own code: UPC-A (12 digits), EAN-13 (13) or DUN-14/ITF-14 (14), with a
    // valid check digit. EAN-8 and UPC-E (8 digits) are left out: one supplier code of 8 digits in ten would pass by chance.
    internal static bool IsBarcode(string? code)
    {
        code=(code??"").Trim();
        if(code.Length is not (12 or 13 or 14)||!code.All(char.IsAsciiDigit))return false;
        var sum=0;
        for(int i=code.Length-2,weight=3;i>=0;i--,weight=4-weight)sum+=(code[i]-'0')*weight;
        return (10-sum%10)%10==code[^1]-'0';
    }
    internal static async Task SaveNative(SqlConnection db,SqlTransaction tx,NativeArticle article,bool checkSupplierCode=true)
    {
        var id=article.Product.Id;
        var p=CatalogValidation.Normalize(article.Product);
        static string CheckedJson(JsonElement value,string field)
        {
            if(value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
                throw new ArgumentException("Falta información de "+field);
            var json=value.GetRawText();
            if(json.Length>(field=="Metadatos"?6000000:1000000))throw new ArgumentException(field+" supera el tamaño permitido.");
            return json;
        }
        var general=CheckedJson(article.General,"General");
        var costs=CheckedJson(article.Costs,"Costos");
        var prices=CheckedJson(article.Prices,"Precios");
        var other=CheckedJson(article.Other,"Metadatos");
        if(article.General.ValueKind!=JsonValueKind.Array || article.Costs.ValueKind!=JsonValueKind.Array ||
           article.Prices.ValueKind!=JsonValueKind.Array || article.Other.ValueKind!=JsonValueKind.Object)
            throw new ArgumentException("Formato de campos del mantenimiento original inválido.");
        static List<(string Section,int Index,string Name,string Value,bool? Checked)> ParseFields(JsonElement fields,string section)
        {
            var rows=new List<(string,int,string,string,bool?)>();
            var index=0;
            foreach(var entry in fields.EnumerateArray())
            {
                if(entry.ValueKind!=JsonValueKind.Array || entry.GetArrayLength()<3 ||
                   entry[0].ValueKind!=JsonValueKind.String)
                    throw new ArgumentException("Estructura de campos inválida en "+section);
                var name=entry[0].GetString()??"";
                var value=entry[1].ValueKind==JsonValueKind.String?entry[1].GetString()??"":entry[1].ToString();
                var check=entry[2].ValueKind switch
                {
                    JsonValueKind.True => (bool?)true,
                    JsonValueKind.False => false,
                    JsonValueKind.Null => null,
                    _ => throw new ArgumentException("Selección inválida en "+section)
                };
                if(name.Length is <1 or >150 || value.Length>200000)
                    throw new ArgumentException("Campo demasiado grande o sin nombre en "+section);
                rows.Add((section,index++,name,value,check));
                if(index>1500)throw new ArgumentException("Demasiados campos en "+section);
            }
            return rows;
        }
        var allFields=ParseFields(article.General,"General");
        allFields.AddRange(ParseFields(article.Costs,"Costos"));
        allFields.AddRange(ParseFields(article.Prices,"Precios"));
        // A switched-on Venta escáner or Venta escala cannot end before it starts (the same rule as Dinámicas).
        bool PromotionOn(string flag)=>article.Other.TryGetProperty("promotions",out var promos)&&promos.ValueKind==JsonValueKind.Object&&
            promos.TryGetProperty(flag,out var on)&&on.ValueKind==JsonValueKind.True;
        string PriceValue(string name)=>(allFields.FirstOrDefault(f=>f.Section=="Precios"&&f.Name==name).Value??"").Trim();
        foreach(var (flag,prefix,label) in new[]{("scannerEnabled","scanner","Venta escáner"),("scaleEnabled","escala","Venta escala")})
            if(PromotionOn(flag)&&PriceValue(prefix+"Inicio") is {Length:>0} from&&PriceValue(prefix+"Fin") is {Length:>0} to&&string.CompareOrdinal(to,from)<0)
                throw new ArgumentException(label+": la fecha de finalización debe ser igual o posterior a la fecha de inicio.");
        if(article.TaxRate is decimal rate &&
            (rate<0m || rate>100m || decimal.Round(rate,4)!=rate))
            throw new ArgumentException("Tarifa IVA inválida.");
        // Supplier-code rules of the original program: a Código proveedor needs a Proveedor, and
        // one supplier cannot use the same code on two articles.
        string GeneralValue(string name)=>(allFields.FirstOrDefault(f=>f.Section=="General"&&f.Name==name).Value??"").Trim();
        var supplierCode=GeneralValue("referencia");
        var supplier=GeneralValue("proveedor");
        if(supplier=="Sin asignar")supplier="";
        if(supplierCode.Length>0&&supplier.Length==0)
            throw new ArgumentException("Seleccioná un proveedor porque ingresaste un Código proveedor.");
        // A bar code (UPC-A, EAN-13, DUN-14/ITF-14) is not a Código proveedor: that field keeps the code the supplier
        // prints on its invoices and XML, and bar codes go in Código de barras or Otros códigos. The codes saved before
        // this rule stay until someone changes them.
        if(IsBarcode(supplierCode))
        {
            string? before;
            await using(var read=Cmd(db,tx,"SELECT TOP(1) LTRIM(RTRIM(FieldValue)) FROM dbo.POS365_ProductField WHERE ProductId=@id AND Section=N'General' AND FieldName=N'referencia' ORDER BY FieldIndex",("@id",id)))
                before=await read.ExecuteScalarAsync() as string;
            if(!string.Equals(before,supplierCode,StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("El Código proveedor "+supplierCode+" es un código de barras (UPC-A, EAN-13 o DUN-14/ITF-14). Ese campo es para el código que el proveedor usa en su factura o XML; ponga el código de barras en Código de barras u Otros códigos.");
        }
        // The Código proveedor is not repeated as an extra code of the same article (the catalog import copied it
        // there); it stays only when it is also the Código interno or the Código de barras.
        if(supplierCode.Length>0)
            p=p with {Codes=p.Codes.Where(c=>c==p.Code||c==p.Barcode||!string.Equals(c.Trim(),supplierCode,StringComparison.OrdinalIgnoreCase)).ToArray()};
        var (weight,weightUnit)=WeightFromForm(GeneralValue("volumen"),GeneralValue("unidadVolumen"));
        if(supplierCode.Length>0&&checkSupplierCode)
        {
            await using var dup=Cmd(db,tx,"""
                SELECT TOP(1) p.Code,p.Name
                FROM dbo.POS365_ProductField r WITH (UPDLOCK,HOLDLOCK)
                JOIN dbo.POS365_ProductField s WITH (UPDLOCK,HOLDLOCK) ON s.ProductId=r.ProductId
                    AND s.Section=N'General' AND s.FieldName=N'proveedor' AND LTRIM(RTRIM(s.FieldValue))=@supplier
                JOIN dbo.POS365_Product p ON p.ProductId=r.ProductId
                WHERE r.Section=N'General' AND r.FieldName=N'referencia' AND LTRIM(RTRIM(r.FieldValue))=@code
                  AND r.ProductId<>@id
                ORDER BY p.Code
                """,("@supplier",supplier),("@code",supplierCode),("@id",id));
            await using var rd=await dup.ExecuteReaderAsync();
            if(await rd.ReadAsync())
                throw new ArgumentException("Producto repetido: este proveedor ya utiliza el código "+supplierCode+
                    " en el artículo "+rd.GetString(0)+" · "+rd.GetString(1)+".");
        }
        await Write(db,tx,p);
        await using(var cmd=Cmd(db,tx,"UPDATE dbo.POS365_Product SET Weight=@weight,WeightUnit=@unit WHERE ProductId=@id",("@id",id),("@unit",weightUnit)))
        {
            var parameter=cmd.Parameters.Add("@weight",SqlDbType.Decimal);parameter.Precision=18;parameter.Scale=4;parameter.Value=(object?)weight??DBNull.Value;
            await cmd.ExecuteNonQueryAsync();
        }
        await using(var cmd=Cmd(db,tx,"""
            UPDATE dbo.POS365_ProductExtended SET GeneralJson=@general,CostsJson=@costs,
                PricesJson=@prices,OtherJson=@other,UpdatedAt=SYSUTCDATETIME()
            WHERE ProductId=@id;
            IF @@ROWCOUNT=0
               INSERT dbo.POS365_ProductExtended(ProductId,GeneralJson,CostsJson,PricesJson,OtherJson)
               VALUES(@id,@general,@costs,@prices,@other);
            """,("@id",id),("@general",general),("@costs",costs),("@prices",prices),("@other",other)))
            await cmd.ExecuteNonQueryAsync();
        await using(var clear=Cmd(db,tx,
            "DELETE dbo.POS365_ProductField WHERE ProductId=@id",("@id",id)))
            await clear.ExecuteNonQueryAsync();
        await InsertFields(db,tx,id,allFields);
        if(article.TaxRate is decimal tax)
        {
            await using var cmd=Cmd(db,tx,"""
                UPDATE dbo.POS365_ProductTax SET TaxRate=@rate,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id;
                IF @@ROWCOUNT=0 INSERT dbo.POS365_ProductTax(ProductId,TaxRate) VALUES(@id,@rate);
                """,("@id",id));
            var parameter=cmd.Parameters.Add("@rate",SqlDbType.Decimal);
            parameter.Precision=7;parameter.Scale=4;parameter.Value=tax;
            await cmd.ExecuteNonQueryAsync();
        }
    }
    static async Task Write(SqlConnection db,SqlTransaction tx,CatalogProduct p)
    {
        string sql=p.Version is null?"""
            INSERT dbo.POS365_Product(ProductId,Code,Barcode,Name,Cabys,IncludesVAT,SourceJson)
            VALUES(@id,@code,@barcode,@name,@cabys,@vat,@source)
            """:"""
            UPDATE dbo.POS365_Product SET Code=@code,Barcode=@barcode,Name=@name,Cabys=@cabys,IncludesVAT=@vat,UpdatedAt=SYSUTCDATETIME()
            WHERE ProductId=@id AND Version=@version AND DeletedAt IS NULL
            """;
        // SourceJson is an immutable copy of the imported original; edits affect relational columns.
        await using(var cmd=Cmd(db,tx,sql,("@id",p.Id),("@code",p.Code),("@barcode",p.Barcode),("@name",p.Name),("@cabys",p.Cabys),("@vat",p.IncludesVAT),("@source",p.Source?.GetRawText()??"{}"),("@version",p.Version is null?null:Convert.FromBase64String(p.Version))))
            if(await cmd.ExecuteNonQueryAsync()!=1) throw new CatalogConflict("Otro usuario modifico el articulo o ya no existe. Recargue antes de guardar.");
        await using(var clear=Cmd(db,tx,"DELETE dbo.POS365_ProductIdentifier WHERE ProductId=@id; DELETE dbo.POS365_ProductPrice WHERE ProductId=@id;",("@id",p.Id))) await clear.ExecuteNonQueryAsync();
        foreach(var code in p.Codes)
        {
            await using var cmd=Cmd(db,tx,"INSERT dbo.POS365_ProductIdentifier(Identifier,ProductId) VALUES(@code,@id)",("@code",code),("@id",p.Id));
            await cmd.ExecuteNonQueryAsync();
        }
        foreach(var price in p.Prices)
        {
            await using var cmd=Cmd(db,tx,"INSERT dbo.POS365_ProductPrice(ProductId,ListNumber,Amount,Currency) VALUES(@id,@list,@amount,@currency)",("@id",p.Id),("@list",price.ListNumber),("@currency",price.Currency));
            var amount=cmd.Parameters.Add("@amount",SqlDbType.Decimal);amount.Precision=19;amount.Scale=4;amount.Value=(object?)price.Amount??DBNull.Value;
            await cmd.ExecuteNonQueryAsync();
        }
    }
    static async Task<CatalogProduct?> Read(SqlConnection db,SqlTransaction tx,Guid id)
    {
        CatalogProduct p;
        await using(var cmd=Cmd(db,tx,"SELECT Code,Barcode,Name,Cabys,IncludesVAT,Version,SourceJson FROM dbo.POS365_Product WHERE ProductId=@id AND DeletedAt IS NULL",("@id",id)))
        await using(var r=await cmd.ExecuteReaderAsync())
        {
            if(!await r.ReadAsync()) return null;
            p=new(id,r.GetString(0),r.GetString(1),r.GetString(2),r.GetString(3),r.GetBoolean(4),[],[],Convert.ToBase64String((byte[])r[5]),JsonSerializer.Deserialize<JsonElement>(r.GetString(6)));
        }
        var codes=new List<string>();var prices=new List<CatalogPrice>();
        await using(var cmd=Cmd(db,tx,"SELECT Identifier FROM dbo.POS365_ProductIdentifier WHERE ProductId=@id ORDER BY Identifier",("@id",id)))
        await using(var r=await cmd.ExecuteReaderAsync()) while(await r.ReadAsync()) codes.Add(r.GetString(0));
        await using(var cmd=Cmd(db,tx,"SELECT ListNumber,Amount,Currency FROM dbo.POS365_ProductPrice WHERE ProductId=@id ORDER BY ListNumber",("@id",id)))
        await using(var r=await cmd.ExecuteReaderAsync()) while(await r.ReadAsync()) prices.Add(new(r.GetInt32(0),r.IsDBNull(1)?null:r.GetDecimal(1),r.GetString(2)));
        return p with {Codes=codes.ToArray(),Prices=prices.ToArray()};
    }
}
