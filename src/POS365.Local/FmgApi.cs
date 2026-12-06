using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;

// FMG in SQL Server (schema 22): the list of products whose purchases are reported, a product
// search for the picker, and the report of SQL purchases of those products grouped by purchase,
// product and supplier code, as the original fmgPurchaseRows does. The received date is the day
// the purchase was registered in Costa Rica time.
internal static class FmgApi
{
    internal sealed record Change(Guid[]? Add,Guid[]? Remove);
    const string SupplierCode="ISNULL((SELECT TOP(1) LTRIM(RTRIM(f.FieldValue)) FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'referencia' ORDER BY f.FieldIndex),N'')";
    static string Like(string value)=>"%"+value.Replace("[","[[]").Replace("%","[%]").Replace("_","[_]")+"%";
    static string Normalize(string value)
    {
        var sb=new StringBuilder();
        foreach(var ch in value.Normalize(NormalizationForm.FormD))
            if(CharUnicodeInfo.GetUnicodeCategory(ch)!=UnicodeCategory.NonSpacingMark)sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }
    static async Task<List<object>> Items(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var items=new List<object>();
        await using var cmd=new SqlCommand("SELECT p.ProductId,CASE WHEN p.Barcode<>N'' THEN p.Barcode ELSE p.Code COLLATE DATABASE_DEFAULT END,"+SupplierCode+",p.Name FROM dbo.POS365_FmgProduct m JOIN dbo.POS365_Product p ON p.ProductId=m.ProductId ORDER BY m.AddedAt,p.Name",db,tx);
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        while(await rd.ReadAsync(ct))items.Add(new {id=rd.GetGuid(0).ToString(),code=rd.GetString(1),supplierCode=rd.GetString(2),name=rd.GetString(3)});
        return items;
    }
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/fmg").RequireAuthorization();
        group.MapGet("/products",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                return Results.Ok(new {items=await Items(db,null,ct)});
            }catch(SqlException ex){app.Logger.LogWarning("FMG GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo consultar FMG. Inicialice el esquema 22."},statusCode:503);}
        });
        // Adding a product already listed or removing one that is not listed changes nothing, so a retry is safe.
        group.MapPost("/products",async Task<IResult> (Change change,HttpContext context,CancellationToken ct)=>{
            var add=change.Add??[];var remove=change.Remove??[];
            if(add.Length+remove.Length is 0 or >10000)return Results.BadRequest(new {error="Seleccioná al menos un producto."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                foreach(var id in add.Distinct())
                {
                    await using var cmd=new SqlCommand("""
                        IF NOT EXISTS(SELECT 1 FROM dbo.POS365_Product WHERE ProductId=@id AND DeletedAt IS NULL) THROW 51020,'Producto inexistente',1;
                        IF NOT EXISTS(SELECT 1 FROM dbo.POS365_FmgProduct WITH (UPDLOCK,HOLDLOCK) WHERE ProductId=@id)
                         INSERT dbo.POS365_FmgProduct(ProductId,AddedAt,AddedBy) VALUES(@id,SYSUTCDATETIME(),@user);
                        """,db,tx);
                    cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
                    cmd.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=context.User.Identity?.Name??"";
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                foreach(var id in remove.Distinct())
                {
                    await using var cmd=new SqlCommand("DELETE dbo.POS365_FmgProduct WHERE ProductId=@id",db,tx);
                    cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                var items=await Items(db,tx,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {items});
            }catch(SqlException ex) when(ex.Number==51020){return Results.Conflict(new {error="Un producto ya no existe. Vuelva a buscarlo."});}
            catch(SqlException ex){app.Logger.LogWarning("FMG POST SQL {Number}",ex.Number);return Results.Json(new {error="No se guardó la lista de FMG en SQL. Inicialice el esquema 22."},statusCode:503);}
        });
        // Picker: code matches internal code, barcode, CABYS, any identifier or the supplier code; name ignores accents.
        group.MapGet("/catalog",async Task<IResult> (string? code,string? name,int? page,CancellationToken ct)=>{
            code=(code??"").Trim();name=(name??"").Trim();
            if(code.Length>100||name.Length>250)return Results.BadRequest(new {error="Búsqueda demasiado larga."});
            const string where="""
                WHERE p.DeletedAt IS NULL AND (@code=N'' OR p.Code LIKE @codeLike OR p.Barcode LIKE @codeLike OR p.Cabys LIKE @codeLike
                       OR EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId AND i.Identifier LIKE @codeLike)
                       OR EXISTS(SELECT 1 FROM dbo.POS365_ProductField f WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'referencia' AND f.FieldValue LIKE @codeLike))
                  AND (@name=N'' OR p.Name COLLATE Latin1_General_CI_AI LIKE @nameLike COLLATE Latin1_General_CI_AI)
                """;
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                void Params(SqlCommand c)
                {
                    c.Parameters.Add("@code",SqlDbType.NVarChar,100).Value=code;c.Parameters.Add("@codeLike",SqlDbType.NVarChar,310).Value=Like(code);
                    c.Parameters.Add("@name",SqlDbType.NVarChar,250).Value=name;c.Parameters.Add("@nameLike",SqlDbType.NVarChar,760).Value=Like(name);
                }
                int total;
                await using(var count=new SqlCommand("SELECT COUNT(*) FROM dbo.POS365_Product p "+where,db)){Params(count);total=(int)(await count.ExecuteScalarAsync(ct))!;}
                var pages=Math.Max(1,(total+19)/20);var current=Math.Clamp(page??0,0,pages-1);
                var items=new List<object>();
                await using(var cmd=new SqlCommand("SELECT p.ProductId,CASE WHEN p.Barcode<>N'' THEN p.Barcode ELSE p.Code COLLATE DATABASE_DEFAULT END,"+SupplierCode+",p.Name FROM dbo.POS365_Product p "+where+" ORDER BY p.Name,p.Code OFFSET @skip ROWS FETCH NEXT 20 ROWS ONLY",db))
                {
                    Params(cmd);cmd.Parameters.Add("@skip",SqlDbType.Int).Value=current*20;
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))items.Add(new {id=rd.GetGuid(0).ToString(),code=rd.GetString(1),supplierCode=rd.GetString(2),name=rd.GetString(3)});
                }
                return Results.Ok(new {items,total,page=current,pages});
            }catch(SqlException ex){app.Logger.LogWarning("FMG catalog SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo buscar artículos en SQL."},statusCode:503);}
        });
        group.MapGet("/report",async Task<IResult> (string? from,string? to,string? q,CancellationToken ct)=>{
            if(!DateTime.TryParseExact(from,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var start)||
               !DateTime.TryParseExact(to,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var end)||start>end)
                return Results.BadRequest(new {error="Revisá las fechas Desde y Hasta."});
            var query=(q??"").Trim();
            if(query.Length>200)return Results.BadRequest(new {error="Búsqueda demasiado larga."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var rows=new List<(string Received,string Name,string Search,object Row,long Cents)>();
                await using(var cmd=new SqlCommand("""
                    SELECT pu.PurchaseId,pu.Reference,pu.SupplierName,pu.Currency,DATEADD(hour,-6,pu.CreatedAt),p.ProductId,p.Name,p.Code,p.Barcode,

                    """+SupplierCode+"""
                    ,SUM(l.Quantity),SUM(l.Total)
                    FROM dbo.POS365_PurchaseLine l
                    JOIN dbo.POS365_Purchase pu ON pu.PurchaseId=l.PurchaseId
                    JOIN dbo.POS365_FmgProduct m ON m.ProductId=l.ProductId
                    JOIN dbo.POS365_Product p ON p.ProductId=l.ProductId
                    WHERE pu.CreatedAt>=@start AND pu.CreatedAt<@end
                    GROUP BY pu.PurchaseId,pu.Reference,pu.SupplierName,pu.Currency,pu.CreatedAt,p.ProductId,p.Name,p.Code,p.Barcode
                    """,db))
                {
                    // Costa Rica is UTC-6 all year.
                    cmd.Parameters.Add("@start",SqlDbType.DateTime2).Value=start.AddHours(6);
                    cmd.Parameters.Add("@end",SqlDbType.DateTime2).Value=end.AddDays(1).AddHours(6);
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))
                    {
                        if(rd.GetString(3).Trim()!="CRC")
                            return Results.Conflict(new {error="Hay compras en otra moneda; no se pueden sumar con colones sin una conversión histórica."});
                        var received=rd.GetDateTime(4).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);var supplierCode=rd.GetString(9);var name=rd.GetString(6);
                        var cents=(long)decimal.Round(rd.GetDecimal(11)*100m,0,MidpointRounding.AwayFromZero);
                        rows.Add((received,name,Normalize(string.Join(' ',supplierCode,name,rd.GetString(7),rd.GetString(8))),
                            new {key=rd.GetGuid(0)+"|"+rd.GetGuid(5),productKey=rd.GetGuid(5).ToString(),supplierCode,name,quantity=rd.GetDecimal(10),totalCents=cents,
                                invoice=rd.GetString(1),supplier=rd.GetString(2),receivedDate=received},cents));
                    }
                }
                var tokens=Normalize(query).Split(' ',StringSplitOptions.RemoveEmptyEntries);
                var list=rows.Where(r=>tokens.All(t=>r.Search.Contains(t,StringComparison.Ordinal)))
                    .OrderByDescending(r=>r.Received,StringComparer.Ordinal).ThenBy(r=>r.Name,StringComparer.Create(CultureInfo.GetCultureInfo("es-CR"),true)).ToList();
                return Results.Ok(new {from,to,query,rows=list.Select(r=>r.Row),totalCents=list.Sum(r=>r.Cents),missingDate=0});
            }catch(SqlException ex){app.Logger.LogWarning("FMG report SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo consultar las compras de FMG. Inicialice el esquema 22."},statusCode:503);}
        });
    }
}
