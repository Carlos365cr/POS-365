using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.SqlClient;

// Dashboard POS from SQL Server (no schema change).
// /api/dashboard/inventory returns every product with only what the dashboard reads: codes, name, CABYS,
// price list 0, the General fields it filters and shows (supplier code, units per box, categories,
// supplier, warehouses, available stock), the replacement and average costs, the stored list 0 margin and
// the stock per warehouse kept by SQL purchases. The fields come from POS365_ProductField (one row per
// field, already split) instead of parsing every product's JSON, and the answer goes gzipped (8 MB → ~1 MB)
// and is kept in memory until the catalog changes: ~1.3 s the first time, ~0.1 s after (it took ~6 s).
// /api/dashboard/summary adds up POS sales and purchases of a period in SQL for the Resumen tab.
internal static class DashboardApi
{
    static readonly string[] General=["referencia","caja","categoria1","categoria2","categoria3","categoria4","proveedor","bodega","disponible"];
    static readonly string[] Costs=["crc_reposicion","crc_promedio"];
    static readonly string[] Prices=["lista0_ganancia"];
    sealed class Fields{public readonly List<(string Name,string Value,bool? Checked)> General=[],Costs=[],Prices=[];}

    static void WriteFields(Utf8JsonWriter w,List<(string Name,string Value,bool? Checked)>? fields)
    {
        w.WriteStartArray();
        if(fields is not null)
            foreach(var (name,value,check) in fields)
            {
                w.WriteStartArray();w.WriteStringValue(name);w.WriteStringValue(value);
                if(check is bool b)w.WriteBooleanValue(b);else w.WriteNullValue();
                w.WriteEndArray();
            }
        w.WriteEndArray();
    }
    // The built answer is kept gzipped in memory with a fingerprint of the catalog (counts, last change times
    // and checksums, ~0.1 s to read); while it matches, and for at most five minutes, it is sent as is.
    static readonly SemaphoreSlim Gate=new(1,1);
    static (string Key,DateTime At,byte[] Gzip)? Cache;
    const string FingerprintSql="""
        SELECT CONCAT((SELECT CONCAT(COUNT(*),'|',CONVERT(varchar(30),MAX(UpdatedAt),126),'|',CONVERT(varchar(30),MAX(DeletedAt),126)) FROM dbo.POS365_Product),'#',
            (SELECT CONCAT(COUNT(*),'|',CONVERT(varchar(30),MAX(UpdatedAt),126)) FROM dbo.POS365_ProductExtended),'#',
            (SELECT CONCAT(COUNT(*),'|',CHECKSUM_AGG(BINARY_CHECKSUM(ProductId,Warehouse,Quantity))) FROM dbo.POS365_ProductStock),'#',
            (SELECT CONCAT(COUNT(*),'|',CHECKSUM_AGG(BINARY_CHECKSUM(ProductId,ListNumber,Amount,Currency))) FROM dbo.POS365_ProductPrice),'#',
            (SELECT CONCAT(COUNT(*),'|',CHECKSUM_AGG(BINARY_CHECKSUM(ProductId,Identifier))) FROM dbo.POS365_ProductIdentifier),'#',
            (SELECT SUM(rows) FROM sys.partitions WHERE object_id=OBJECT_ID(N'dbo.POS365_ProductField') AND index_id IN (0,1)))
        """;
    static async Task Send(HttpContext http,byte[] gzip,CancellationToken ct)
    {
        http.Response.ContentType="application/json; charset=utf-8";
        http.Response.Headers.CacheControl="no-store";
        http.Response.Headers.Vary="Accept-Encoding";
        if(http.Request.Headers.AcceptEncoding.ToString().Contains("gzip",StringComparison.OrdinalIgnoreCase))
        {
            http.Response.Headers.ContentEncoding="gzip";http.Response.ContentLength=gzip.Length;
            await http.Response.Body.WriteAsync(gzip,ct);return;
        }
        await using var unzip=new GZipStream(new MemoryStream(gzip),CompressionMode.Decompress);
        await unzip.CopyToAsync(http.Response.Body,ct);
    }
    static DateTime? Day(string? v)=>DateTime.TryParseExact(v,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)?d:null;

    internal static void Map(WebApplication app,string cs)
    {
        app.MapGet("/api/dashboard/inventory",async (HttpContext http,CancellationToken ct)=>{
            await Gate.WaitAsync(ct);
            try{
                string key;
                await using(var fp=new SqlConnection(cs))
                {
                    await fp.OpenAsync(ct);
                    await using var cmd=new SqlCommand(FingerprintSql,fp);
                    key=Convert.ToString(await cmd.ExecuteScalarAsync(ct),CultureInfo.InvariantCulture)??"";
                }
                if(Cache is {} hit&&hit.Key==key&&DateTime.UtcNow-hit.At<TimeSpan.FromMinutes(5)){await Send(http,hit.Gzip,ct);return;}
                // The four reads run at the same time, each on its own connection; the products stream last.
                async Task<SqlConnection> Open(){var c=new SqlConnection(cs);await c.OpenAsync(ct);return c;}
                async Task<Dictionary<Guid,List<string>>> Codes()
                {
                    var codes=new Dictionary<Guid,List<string>>();
                    await using var db=await Open();
                    await using var cmd=new SqlCommand("SELECT i.ProductId,i.Identifier FROM dbo.POS365_ProductIdentifier i JOIN dbo.POS365_Product p ON p.ProductId=i.ProductId WHERE i.Identifier COLLATE DATABASE_DEFAULT<>p.Code COLLATE DATABASE_DEFAULT AND i.Identifier COLLATE DATABASE_DEFAULT<>p.Barcode COLLATE DATABASE_DEFAULT",db);
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct)){var id=rd.GetGuid(0);if(!codes.TryGetValue(id,out var list))codes[id]=list=[];list.Add(rd.GetString(1));}
                    return codes;
                }
                async Task<Dictionary<Guid,List<(string,decimal)>>> Stocks()
                {
                    var stocks=new Dictionary<Guid,List<(string,decimal)>>();
                    await using var db=await Open();
                    await using var cmd=new SqlCommand("SELECT s.ProductId,s.Warehouse,s.Quantity FROM dbo.POS365_ProductStock s JOIN dbo.POS365_Product p ON p.ProductId=s.ProductId WHERE NOT "+PurchasePosting.ServiceSql,db);
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct)){var id=rd.GetGuid(0);if(!stocks.TryGetValue(id,out var s))stocks[id]=s=[];s.Add((rd.GetString(1),rd.GetDecimal(2)));}
                    return stocks;
                }
                async Task<Dictionary<Guid,Fields>> AllFields()
                {
                    var fields=new Dictionary<Guid,Fields>();
                    static string In(string[] names)=>string.Join(",",names.Select(n=>"N'"+n+"'"));
                    await using var db=await Open();
                    await using var cmd=new SqlCommand($"""
                        SELECT f.ProductId,f.Section,f.FieldName,f.FieldValue,f.IsChecked
                        FROM dbo.POS365_ProductField f
                        WHERE (f.Section=N'General' AND f.FieldName IN ({In(General)}))
                           OR (f.Section=N'Costos' AND f.FieldName IN ({In(Costs)}))
                           OR (f.Section=N'Precios' AND f.FieldName IN ({In(Prices)}))
                        ORDER BY f.ProductId,f.Section,f.FieldIndex
                        """,db){CommandTimeout=120};
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))
                    {
                        var id=rd.GetGuid(0);if(!fields.TryGetValue(id,out var f))fields[id]=f=new Fields();
                        var row=(rd.GetString(2),rd.IsDBNull(3)?"":rd.GetString(3),rd.IsDBNull(4)?(bool?)null:rd.GetBoolean(4));
                        (rd.GetString(1) switch{"General"=>f.General,"Costos"=>f.Costs,_=>f.Prices}).Add(row);
                    }
                    return fields;
                }
                var codesTask=Codes();var stocksTask=Stocks();var fieldsTask=AllFields();
                await using var db=await Open();
                await using var cmdP=new SqlCommand("""
                    SELECT p.ProductId,p.Code,p.Barcode,p.Name,p.Cabys,p.IncludesVAT,pr.Amount,pr.Currency
                    FROM dbo.POS365_Product p
                    LEFT JOIN dbo.POS365_ProductPrice pr ON pr.ProductId=p.ProductId AND pr.ListNumber=0
                    WHERE p.DeletedAt IS NULL
                    ORDER BY p.Name
                    """,db){CommandTimeout=120};
                await using var rdP=await cmdP.ExecuteReaderAsync(ct);
                var codes=await codesTask;var stocks=await stocksTask;var fields=await fieldsTask;
                var mem=new MemoryStream();var body=new GZipStream(mem,CompressionLevel.Fastest,leaveOpen:true);
                await using(var w=new Utf8JsonWriter(body))
                {
                    w.WriteStartObject();w.WriteStartArray("products");
                    while(await rdP.ReadAsync(ct))
                    {
                        var id=rdP.GetGuid(0);fields.TryGetValue(id,out var f);
                        w.WriteStartArray();
                        w.WriteStringValue(id.ToString());w.WriteStringValue(rdP.GetString(1));w.WriteStringValue(rdP.GetString(2));w.WriteStringValue(rdP.GetString(3));w.WriteStringValue(rdP.GetString(4));w.WriteBooleanValue(rdP.GetBoolean(5));
                        if(rdP.IsDBNull(6))w.WriteNullValue();else w.WriteNumberValue(rdP.GetDecimal(6));
                        w.WriteStringValue(rdP.IsDBNull(7)?"Colón":rdP.GetString(7));
                        WriteFields(w,f?.General);WriteFields(w,f?.Costs);WriteFields(w,f?.Prices);
                        w.WriteStartArray();if(codes.TryGetValue(id,out var c))foreach(var code in c)w.WriteStringValue(code);w.WriteEndArray();
                        if(stocks.TryGetValue(id,out var s)){w.WriteStartObject();foreach(var (warehouse,qty) in s)w.WriteNumber(warehouse,qty);w.WriteEndObject();}else w.WriteNullValue();
                        w.WriteEndArray();
                        if(w.BytesPending>64*1024)await w.FlushAsync(ct);
                    }
                    w.WriteEndArray();w.WriteEndObject();
                }
                await body.DisposeAsync();
                var gzip=mem.ToArray();Cache=(key,DateTime.UtcNow,gzip);
                await Send(http,gzip,ct);
            }catch(SqlException ex){
                app.Logger.LogWarning("Dashboard SQL {Number}",ex.Number);
                if(!http.Response.HasStarted){http.Response.StatusCode=503;await http.Response.WriteAsJsonAsync(new{error="No se pudo consultar el inventario en SQL Server."},ct);}
            }finally{Gate.Release();}
        }).RequireAuthorization();

        // Resumen: POS sales and purchases between from and to (both included, yyyy-MM-dd), with the period
        // of the same length just before it to compare. Sales days are the invoice day; purchases count on the
        // day they were registered (Costa Rica time) and annulled ones are left out.
        app.MapGet("/api/dashboard/summary",async (HttpContext http,string? from,string? to,CancellationToken ct)=>{
            var today=DateTime.UtcNow.AddHours(-6).Date;
            var end=Day(to)??today;var start=Day(from)??new DateTime(end.Year,end.Month,1);
            if(start>end||(end-start).TotalDays>1830)return Results.Json(new{error="Revisá el rango de fechas (hasta 5 años)."},statusCode:400);
            var days=(end-start).Days+1;var prevStart=start.AddDays(-days);var prevEnd=start.AddDays(-1);
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                async Task<List<object?[]>> Rows(string sql,DateTime a,DateTime b)
                {
                    var list=new List<object?[]>();
                    await using var cmd=new SqlCommand(sql,db){CommandTimeout=60};
                    cmd.Parameters.Add("@from",System.Data.SqlDbType.Date).Value=a;cmd.Parameters.Add("@to",System.Data.SqlDbType.Date).Value=b;
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct)){var row=new object?[rd.FieldCount];for(var i=0;i<rd.FieldCount;i++)row[i]=rd.IsDBNull(i)?null:rd.GetValue(i) is DateTime dt?dt.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):rd.GetValue(i);list.Add(row);}
                    return list;
                }
                // ERP360 is replicated into separate read-only reporting tables. Never repost those
                // invoices as native POS365 sales: that would allocate numbers or affect stock.
                // Other installations may not have installed the optional ERP360 synchronization.
                bool hasErp360;
                await using(var check=new SqlCommand("SELECT CASE WHEN OBJECT_ID(N'dbo.vw_ERP360_Ventas',N'V') IS NOT NULL AND OBJECT_ID(N'dbo.vw_ERP360_VentasDetalle',N'V') IS NOT NULL THEN 1 ELSE 0 END",db))
                    hasErp360=Convert.ToInt32(await check.ExecuteScalarAsync(ct))==1;
                const string erpFilter="v.Origen='POS' AND v.Estado='Registrada' AND v.MonedaId=1 AND v.Total>=0 AND ISNULL(v.tipodocumento,0)<>3 AND v.FechaDocumento>=@from AND v.FechaDocumento<DATEADD(day,1,@to)";
                const string erpMethod="""
                    CASE WHEN v.TipoPago=0 THEN N'Crédito'
                         WHEN (CASE WHEN ISNULL(v.Efectivo,0)>0 THEN 1 ELSE 0 END+
                               CASE WHEN ISNULL(v.Tarjeta,0)>0 THEN 1 ELSE 0 END+
                               CASE WHEN ISNULL(v.Cheque,0)>0 THEN 1 ELSE 0 END)>1 THEN N'Mixto'
                         WHEN ISNULL(v.Tarjeta,0)>0 THEN N'Tarjeta'
                         WHEN ISNULL(v.Cheque,0)>0 THEN N'Cheque'
                         WHEN ISNULL(v.Efectivo,0)>0 THEN N'Efectivo'
                         ELSE N'Sin identificar' END
                    """;
                var saleCte="""
                    WITH SaleRows AS (
                      SELECT s.SaleDay,DATEPART(hour,DATEADD(hour,-6,s.CreatedAt)) SaleHour,s.Method,s.TotalCents
                      FROM dbo.POS365_PosSale s
                      WHERE s.Status='completed' AND s.SaleDay BETWEEN @from AND @to
                    """;
                if(hasErp360) saleCte+=$"""
                      UNION ALL
                      SELECT CONVERT(date,v.FechaDocumento),DATEPART(hour,v.FechaDocumento),{erpMethod},
                             CONVERT(bigint,ROUND(v.Total*100,0))
                      FROM dbo.vw_ERP360_Ventas v WHERE {erpFilter}
                    """;
                saleCte+=") ";
                const string sale="FROM SaleRows s";
                const string buy="FROM dbo.POS365_Purchase p WHERE p.Status<>'annulled' AND CAST(DATEADD(hour,-6,p.CreatedAt) AS date) BETWEEN @from AND @to";
                const string buyCents="CAST(ROUND(p.Total*CASE WHEN p.Currency='CRC' THEN 1 ELSE ISNULL(p.ExchangeRate,1) END*100,0) AS bigint)";
                var totals=await Rows(saleCte+"SELECT ISNULL(SUM(s.TotalCents),0),COUNT(*) "+sale,start,end);
                var prev=await Rows(saleCte+"SELECT ISNULL(SUM(s.TotalCents),0),COUNT(*) "+sale,prevStart,prevEnd);
                // ERP360 credit notes/negative documents require separate reconciliation to avoid
                // subtracting a reversal twice when its original invoice was already annulled.
                var returns=await Rows("SELECT ISNULL(SUM(r.RefundCents),0),COUNT(*) FROM dbo.POS365_PosReturn r WHERE r.Status='recorded' AND r.ReturnDay BETWEEN @from AND @to",start,end);
                var byDay=await Rows(saleCte+"SELECT s.SaleDay,SUM(s.TotalCents),COUNT(*) "+sale+" GROUP BY s.SaleDay ORDER BY s.SaleDay",start,end);
                var byHour=await Rows(saleCte+"SELECT s.SaleHour,SUM(s.TotalCents),COUNT(*) "+sale+" GROUP BY s.SaleHour ORDER BY 1",start,end);
                var byMethod=await Rows(saleCte+"SELECT s.Method,SUM(s.TotalCents),COUNT(*) "+sale+" GROUP BY s.Method ORDER BY 2 DESC",start,end);
                var linesCte="""
                    WITH LineRows AS (
                      SELECT CONVERT(nvarchar(100),l.Code) COLLATE DATABASE_DEFAULT Code,
                             CONVERT(nvarchar(250),p.Name) COLLATE DATABASE_DEFAULT Name,l.ProductId,
                             CONVERT(nvarchar(140),l.ProductId) COLLATE DATABASE_DEFAULT ProductKey,
                             l.Quantity,l.TotalCents
                      FROM dbo.POS365_PosSaleLine l JOIN dbo.POS365_PosSale s ON s.SaleId=l.SaleId
                      LEFT JOIN dbo.POS365_Product p ON p.ProductId=l.ProductId
                      WHERE s.Status='completed' AND s.SaleDay BETWEEN @from AND @to
                    """;
                if(hasErp360) linesCte+=$"""
                      UNION ALL
                      SELECT COALESCE(p.Code COLLATE DATABASE_DEFAULT,NULLIF(CONVERT(nvarchar(100),d.Codigo1) COLLATE DATABASE_DEFAULT,N''),CONVERT(nvarchar(100),d.Articulo_ID)),
                             COALESCE(p.Name COLLATE DATABASE_DEFAULT,CONVERT(nvarchar(250),d.Descripcion) COLLATE DATABASE_DEFAULT),d.ProductId365,
                             COALESCE(CONVERT(nvarchar(140),d.ProductId365),CONCAT(N'ERP360:',d.Articulo_ID)) COLLATE DATABASE_DEFAULT,
                             CONVERT(decimal(19,6),d.Cantidad),CONVERT(bigint,ROUND(d.TotalLineaPOS*100,0))
                      FROM dbo.vw_ERP360_VentasDetalle d
                      JOIN dbo.vw_ERP360_Ventas v ON v.Origen=d.Origen AND v.IdOrigen=d.IdOrigen
                      LEFT JOIN dbo.POS365_Product p ON p.ProductId=d.ProductId365
                      WHERE {erpFilter} AND d.Cantidad>0 AND d.TotalLineaPOS IS NOT NULL
                    """;
                var top=await Rows(linesCte+"""
                    )
                    SELECT TOP 10 MAX(Code),MAX(Name),SUM(Quantity),SUM(TotalCents)
                    FROM LineRows GROUP BY ProductKey ORDER BY SUM(TotalCents) DESC
                    """,start,end);
                var buyTotals=await Rows("SELECT ISNULL(SUM("+buyCents+"),0),COUNT(*) "+buy,start,end);
                var buyPrev=await Rows("SELECT ISNULL(SUM("+buyCents+"),0),COUNT(*) "+buy,prevStart,prevEnd);
                var buyDay=await Rows("SELECT CAST(DATEADD(hour,-6,p.CreatedAt) AS date),SUM("+buyCents+"),COUNT(*) "+buy+" GROUP BY CAST(DATEADD(hour,-6,p.CreatedAt) AS date) ORDER BY 1",start,end);
                var suppliers=await Rows("SELECT TOP 8 MAX(p.SupplierName),SUM("+buyCents+"),COUNT(*) "+buy+" GROUP BY p.SupplierId ORDER BY 2 DESC",start,end);
                return Results.Json(new{
                    from=start.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),to=end.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),
                    previous=new{from=prevStart.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),to=prevEnd.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)},
                    sales=new{cents=totals[0][0],count=totals[0][1],prevCents=prev[0][0],prevCount=prev[0][1],returnsCents=returns[0][0],returnsCount=returns[0][1],byDay,byHour,byMethod,top},
                    purchases=new{cents=buyTotals[0][0],count=buyTotals[0][1],prevCents=buyPrev[0][0],prevCount=buyPrev[0][1],byDay=buyDay,suppliers}
                });
            }catch(SqlException ex){app.Logger.LogWarning("Dashboard summary SQL {Number}",ex.Number);return Results.Json(new{error="No se pudo consultar el resumen en SQL Server."},statusCode:503);}
        }).RequireAuthorization();
        // Análisis de ventas: the invoices of Facturación interna in the same shape as the POS sales (lines with
        // their total in colones after the invoice discount, with IVA), the suppliers to name them, and the last
        // purchases of each article for Sugerir compras.
        app.MapGet("/api/dashboard/analysis",async (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var codes=new Dictionary<Guid,(string Code,string Barcode)>();
                await using(var cmd=new SqlCommand("SELECT DISTINCT p.ProductId,ISNULL(p.Code,N''),ISNULL(p.Barcode,N'') FROM dbo.POS365_InternalDocumentLine l JOIN dbo.POS365_Product p ON p.ProductId=l.ProductId",db){CommandTimeout=60})
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))codes[rd.GetGuid(0)]=(rd.GetString(1),rd.GetString(2));
                var lineProducts=new Dictionary<(Guid,int),Guid>();
                await using(var cmd=new SqlCommand("SELECT l.DocumentId,l.LineNumber,l.ProductId FROM dbo.POS365_InternalDocumentLine l JOIN dbo.POS365_InternalDocument d ON d.DocumentId=l.DocumentId WHERE d.Kind='F'",db){CommandTimeout=60})
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))lineProducts[(rd.GetGuid(0),rd.GetInt32(1))]=rd.GetGuid(2);
                var internalSales=new List<object>();
                await using(var cmd=new SqlCommand("SELECT DocumentId,Number,Payload,CreatedAt,CreatedBy,Warehouse,IsCredit,ClientName FROM dbo.POS365_InternalDocument WHERE Kind='F' AND (Status IS NULL OR Status NOT IN('annulled','void')) ORDER BY CreatedAt",db){CommandTimeout=60})
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        if(System.Text.Json.Nodes.JsonNode.Parse(rd.GetString(2)) is not System.Text.Json.Nodes.JsonObject bill||bill["lines"] is not System.Text.Json.Nodes.JsonArray lines)continue;
                        double Num(System.Text.Json.Nodes.JsonNode? n){try{return n is null?0:n.GetValue<double>();}catch{return 0;}}
                        string Text(System.Text.Json.Nodes.JsonNode? n){try{return n?.GetValue<string>()??"";}catch{return "";}}
                        var header=bill["header"] as System.Text.Json.Nodes.JsonObject;
                        var rate=Text(header?["moneda"])=="Dólar"&&Num(bill["rate"])>0?Num(bill["rate"]):1;
                        var gross=new List<long>();
                        foreach(var node in lines)
                        {
                            var l=node as System.Text.Json.Nodes.JsonObject;var cents=(long)Math.Round(Math.Abs(Num(l?["units"]))*Num(l?["price"])*100,MidpointRounding.AwayFromZero);
                            var vatIncluded=l?["includesVAT"] is System.Text.Json.Nodes.JsonValue v&&v.GetValueKind()==JsonValueKind.True;
                            gross.Add(vatIncluded?cents:cents+(long)Math.Round(cents*Num(l?["rate"]),MidpointRounding.AwayFromZero));
                        }
                        var sum=gross.Sum();var discount=Math.Abs((long)Num(bill["discount"]));var id=rd.GetGuid(0);var outLines=new List<object>();long given=0;
                        for(var i=0;i<lines.Count;i++)
                        {
                            var l=lines[i] as System.Text.Json.Nodes.JsonObject;
                            var share=i==lines.Count-1?discount-given:(sum>0?(long)Math.Round((double)discount*gross[i]/sum,MidpointRounding.AwayFromZero):0);given+=share;
                            var (code,barcode)=lineProducts.TryGetValue((id,i+1),out var pid)&&codes.TryGetValue(pid,out var c)?c:(Text(l?["code"]),"");
                            outLines.Add(new{code,barcode,name=Text(l?["name"]),quantity=Math.Abs(Num(l?["units"])),totalCents=(long)Math.Round((gross[i]-share)*rate,MidpointRounding.AwayFromZero)});
                        }
                        var created=DateTime.SpecifyKind(rd.GetDateTime(3),DateTimeKind.Utc);
                        internalSales.Add(new{id=id.ToString(),invoiceNumber=rd.GetInt32(1).ToString("D8",CultureInfo.InvariantCulture),
                            invoiceDate=created.AddHours(-6).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),recordedAt=created.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'",CultureInfo.InvariantCulture),
                            status="completed",user=rd.GetString(4),userName=Text(bill["user"]) is {Length:>0} u?u:rd.GetString(4),warehouse=rd.IsDBNull(5)?"":rd.GetString(5),
                            method=rd.GetBoolean(6)?"Crédito":"Contado",client=rd.IsDBNull(7)?"":rd.GetString(7),lines=outLines});
                    }
                var suppliers=new List<object>();
                await using(var cmd=new SqlCommand("SELECT ContactId,ISNULL(Code,N''),ISNULL(Name,N'') FROM dbo.POS365_Contact WHERE IsSupplier=1",db){CommandTimeout=60})
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))suppliers.Add(new{id=rd.GetString(0),code=rd.GetString(1),name=rd.GetString(2)});
                // Per article: last purchase day, its quantity and supplier, and how many purchases and units in 180 days.
                var purchases=new List<object?[]>();
                await using(var cmd=new SqlCommand("""
                    WITH l AS(SELECT pl.ProductId,CAST(DATEADD(hour,-6,p.CreatedAt) AS date) Day,pl.Quantity,p.SupplierName,ROW_NUMBER() OVER(PARTITION BY pl.ProductId ORDER BY p.CreatedAt DESC) n
                      FROM dbo.POS365_PurchaseLine pl JOIN dbo.POS365_Purchase p ON p.PurchaseId=pl.PurchaseId WHERE p.Status<>'annulled' AND pl.Quantity>0)
                    SELECT ProductId,MAX(CASE WHEN n=1 THEN Day END),MAX(CASE WHEN n=1 THEN Quantity END),MAX(CASE WHEN n=1 THEN SupplierName END),
                      SUM(CASE WHEN Day>=DATEADD(day,-180,CAST(SYSUTCDATETIME() AS date)) THEN 1 ELSE 0 END),SUM(CASE WHEN Day>=DATEADD(day,-180,CAST(SYSUTCDATETIME() AS date)) THEN Quantity ELSE 0 END)
                    FROM l GROUP BY ProductId
                    """,db){CommandTimeout=60})
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))purchases.Add([rd.GetGuid(0).ToString(),rd.GetDateTime(1).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),rd.GetDecimal(2),rd.IsDBNull(3)?"":rd.GetString(3),rd.GetInt32(4),rd.GetDecimal(5)]);
                return Results.Json(new{internalSales,suppliers,purchases});
            }catch(SqlException ex){app.Logger.LogWarning("Dashboard analysis SQL {Number}",ex.Number);return Results.Json(new{error="No se pudo consultar Facturación interna en SQL Server."},statusCode:503);}
        }).RequireAuthorization();
    }
}
