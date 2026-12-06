using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

// Análisis perecederos in SQL Server (schema 24), one list per kind (vegetal, animal). The report sums
// the SQL purchase lines of the listed products by the day the purchase was registered in Costa Rica
// time (UTC-6 all year), with the line total rounded to cents as the original summed totalCents.
// Sales sum the line totals of the SQL POS sales (schema 27) by invoice day, less the returns (schema 28) by return day. The screen adds the CABYS tax rate.
internal static class PerishablesApi
{
    internal sealed record Change(Guid[]? Add,Guid[]? Remove);
    internal sealed record Inventory(string? Period,string? Mode,long OpeningCents,long ClosingCents);
    const string Cents="CONVERT(bigint,ROUND(l.Total*100,0))";
    const string NonCrc="Hay compras en otra moneda. No se pueden sumar con colones sin su conversión histórica.";
    static bool Kind(string kind)=>kind is "vegetal" or "animal";
    static string Like(string value)=>"%"+value.Replace("[","[[]").Replace("%","[%]").Replace("_","[_]")+"%";
    static string Today()=>DateTime.UtcNow.AddHours(-6).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    static IResult Unavailable(WebApplication app,string where,SqlException ex)
    {
        app.Logger.LogWarning("Perishables {Where} SQL {Number}",where,ex.Number);
        return Results.Json(new {error="No se pudo consultar Análisis perecederos en SQL. Inicialice el esquema 24."},statusCode:503);
    }
    static async Task<List<string>> Products(SqlConnection db,SqlTransaction? tx,string kind,CancellationToken ct)
    {
        var ids=new List<string>();
        await using var cmd=new SqlCommand("SELECT ProductId FROM dbo.POS365_PerishableProduct WHERE Kind=@kind ORDER BY AddedAt,ProductId",db,tx);
        cmd.Parameters.Add("@kind",SqlDbType.VarChar,10).Value=kind;
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        while(await rd.ReadAsync(ct))ids.Add(rd.GetGuid(0).ToString());
        return ids;
    }
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/perishables").RequireAuthorization();
        // The list, the inventory of every month and the years that have purchases.
        group.MapGet("/{kind}/state",async Task<IResult> (string kind,CancellationToken ct)=>{
            if(!Kind(kind))return Results.NotFound();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var products=await Products(db,null,kind,ct);
                var inventory=new Dictionary<string,object>();
                await using(var cmd=new SqlCommand("SELECT Period,OpeningCents,ClosingCents,UpdatedAt FROM dbo.POS365_PerishableInventory WHERE Kind=@kind",db))
                {
                    cmd.Parameters.Add("@kind",SqlDbType.VarChar,10).Value=kind;
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))inventory[rd.GetString(0)]=new {openingCents=rd.GetInt64(1),closingCents=rd.GetInt64(2),updatedAt=DateTime.SpecifyKind(rd.GetDateTime(3),DateTimeKind.Utc)};
                }
                var years=new List<int>();
                await using(var cmd=new SqlCommand("SELECT DISTINCT YEAR(DATEADD(hour,-6,CreatedAt)) FROM dbo.POS365_Purchase",db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))years.Add(rd.GetInt32(0));
                return Results.Ok(new {products,inventory,years});
            }catch(SqlException ex){return Unavailable(app,"state",ex);}
        });
        group.MapGet("/{kind}/report",async Task<IResult> (string kind,string? from,string? to,CancellationToken ct)=>{
            if(!Kind(kind))return Results.NotFound();
            if(!DateTime.TryParseExact(from,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var start)||
               !DateTime.TryParseExact(to,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var end)||start>end)
                return Results.BadRequest(new {error="Revisá las fechas Desde y Hasta."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var cmd=new SqlCommand("""
                    SELECT p.ProductId,p.Barcode,p.Code,p.Name,ISNULL(c3.Value,N'Sin asignar'),p.Cabys,ISNULL(x.PurchaseCents,0),ISNULL(x.NonCrc,0),ISNULL(v.SalesCents,0)+ISNULL(w.ReturnCents,0)
                    FROM dbo.POS365_PerishableProduct m JOIN dbo.POS365_Product p ON p.ProductId=m.ProductId
                    OUTER APPLY(SELECT TOP(1) NULLIF(LTRIM(RTRIM(f.FieldValue)),N'') Value FROM dbo.POS365_ProductField f
                                WHERE f.ProductId=p.ProductId AND f.Section=N'General' AND f.FieldName=N'categoria3' ORDER BY f.FieldIndex) c3
                    OUTER APPLY(SELECT SUM(
                    """+Cents+"""
                    ) PurchaseCents,MAX(CASE WHEN RTRIM(pu.Currency)<>'CRC' THEN 1 ELSE 0 END) NonCrc
                                FROM dbo.POS365_PurchaseLine l JOIN dbo.POS365_Purchase pu ON pu.PurchaseId=l.PurchaseId
                                WHERE l.ProductId=p.ProductId AND pu.CreatedAt>=@start AND pu.CreatedAt<@end) x
                    OUTER APPLY(SELECT SUM(sl.TotalCents) SalesCents FROM dbo.POS365_PosSaleLine sl JOIN dbo.POS365_PosSale s ON s.SaleId=sl.SaleId
                                WHERE sl.ProductId=p.ProductId AND s.Status='completed' AND s.SaleDay>=@from AND s.SaleDay<=@to) v
                    OUTER APPLY(SELECT SUM(rl.TotalCents) ReturnCents FROM dbo.POS365_PosReturnLine rl JOIN dbo.POS365_PosReturn r ON r.ReturnId=rl.ReturnId
                                WHERE rl.ProductId=p.ProductId AND r.Status='recorded' AND r.ReturnDay>=@from AND r.ReturnDay<=@to) w
                    WHERE m.Kind=@kind ORDER BY m.AddedAt,m.ProductId
                    """,db);
                cmd.Parameters.Add("@kind",SqlDbType.VarChar,10).Value=kind;
                cmd.Parameters.Add("@start",SqlDbType.DateTime2).Value=start.AddHours(6);
                cmd.Parameters.Add("@end",SqlDbType.DateTime2).Value=end.AddDays(1).AddHours(6);
                cmd.Parameters.Add("@from",SqlDbType.Date).Value=start;
                cmd.Parameters.Add("@to",SqlDbType.Date).Value=end;
                var rows=new List<object>();long purchaseCents=0,salesCents=0;
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        if(rd.GetInt32(7)==1)return Results.Conflict(new {error=NonCrc});
                        var cents=rd.GetInt64(6);purchaseCents+=cents;var sold=rd.GetInt64(8);salesCents+=sold;
                        rows.Add(new {key=rd.GetGuid(0).ToString(),barcode=rd.GetString(1),code=rd.GetString(2),name=rd.GetString(3),category=rd.GetString(4),cabys=rd.GetString(5),salesCents=sold,purchaseCents=cents});
                    }
                return Results.Ok(new {title=kind=="animal"?"Ventas de origen animal":"Ventas de origen vegetal",from,to,rows,salesCents,purchaseCents,missingReceived=0});
            }catch(SqlException ex){return Unavailable(app,"report",ex);}
        });
        // Totals of each month of a year for the closed-periods table.
        group.MapGet("/{kind}/year",async Task<IResult> (string kind,int year,CancellationToken ct)=>{
            if(!Kind(kind))return Results.NotFound();
            if(year is <1901 or >9998)return Results.BadRequest(new {error="Año inválido."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var cmd=new SqlCommand("""
                    SELECT MONTH(DATEADD(hour,-6,pu.CreatedAt)),SUM(
                    """+Cents+"""
                    ),MAX(CASE WHEN RTRIM(pu.Currency)<>'CRC' THEN 1 ELSE 0 END)
                    FROM dbo.POS365_PurchaseLine l JOIN dbo.POS365_Purchase pu ON pu.PurchaseId=l.PurchaseId
                    JOIN dbo.POS365_PerishableProduct m ON m.ProductId=l.ProductId AND m.Kind=@kind
                    WHERE pu.CreatedAt>=@start AND pu.CreatedAt<@end
                    GROUP BY MONTH(DATEADD(hour,-6,pu.CreatedAt))
                    """,db);
                cmd.Parameters.Add("@kind",SqlDbType.VarChar,10).Value=kind;
                cmd.Parameters.Add("@start",SqlDbType.DateTime2).Value=new DateTime(year,1,1).AddHours(6);
                cmd.Parameters.Add("@end",SqlDbType.DateTime2).Value=new DateTime(year+1,1,1).AddHours(6);
                var purchases=new long[12];var sales=new long[12];
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        if(rd.GetInt32(2)==1)return Results.Conflict(new {error=NonCrc});
                        purchases[rd.GetInt32(0)-1]=rd.GetInt64(1);
                    }
                await using(var sold=new SqlCommand("""
                    SELECT MONTH(d),SUM(c) FROM(
                     SELECT s.SaleDay d,sl.TotalCents c FROM dbo.POS365_PosSaleLine sl JOIN dbo.POS365_PosSale s ON s.SaleId=sl.SaleId
                     JOIN dbo.POS365_PerishableProduct m ON m.ProductId=sl.ProductId AND m.Kind=@kind WHERE s.Status='completed' AND YEAR(s.SaleDay)=@year
                     UNION ALL
                     SELECT r.ReturnDay,rl.TotalCents FROM dbo.POS365_PosReturnLine rl JOIN dbo.POS365_PosReturn r ON r.ReturnId=rl.ReturnId
                     JOIN dbo.POS365_PerishableProduct m ON m.ProductId=rl.ProductId AND m.Kind=@kind WHERE r.Status='recorded' AND YEAR(r.ReturnDay)=@year
                    ) t GROUP BY MONTH(d)
                    """,db))
                {
                    sold.Parameters.Add("@kind",SqlDbType.VarChar,10).Value=kind;sold.Parameters.Add("@year",SqlDbType.Int).Value=year;
                    await using var rd=await sold.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))sales[rd.GetInt32(0)-1]=rd.GetInt64(1);
                }
                return Results.Ok(new {year,months=purchases.Select((cents,i)=>new {month=i+1,salesCents=sales[i],purchaseCents=cents})});
            }catch(SqlException ex){return Unavailable(app,"year",ex);}
        });
        // Adding a listed product or removing one that is not listed changes nothing, so a retry is safe.
        group.MapPost("/{kind}/products",async Task<IResult> (string kind,Change change,HttpContext context,CancellationToken ct)=>{
            if(!Kind(kind))return Results.NotFound();
            var add=(change.Add??[]).Distinct().ToArray();var remove=(change.Remove??[]).Distinct().ToArray();
            if(add.Length+remove.Length is 0 or >10000)return Results.BadRequest(new {error="Seleccioná al menos un producto."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                foreach(var id in add)
                {
                    await using var cmd=new SqlCommand("""
                        IF NOT EXISTS(SELECT 1 FROM dbo.POS365_Product WHERE ProductId=@id AND DeletedAt IS NULL) THROW 51024,'Producto inexistente',1;
                        IF NOT EXISTS(SELECT 1 FROM dbo.POS365_PerishableProduct WITH (UPDLOCK,HOLDLOCK) WHERE Kind=@kind AND ProductId=@id)
                         INSERT dbo.POS365_PerishableProduct(Kind,ProductId,AddedAt,AddedBy) VALUES(@kind,@id,SYSUTCDATETIME(),@user);
                        """,db,tx);
                    cmd.Parameters.Add("@kind",SqlDbType.VarChar,10).Value=kind;
                    cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
                    cmd.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=context.User.Identity?.Name??"";
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                foreach(var id in remove)
                {
                    await using var cmd=new SqlCommand("DELETE dbo.POS365_PerishableProduct WHERE Kind=@kind AND ProductId=@id",db,tx);
                    cmd.Parameters.Add("@kind",SqlDbType.VarChar,10).Value=kind;
                    cmd.Parameters.Add("@id",SqlDbType.UniqueIdentifier).Value=id;
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                var products=await Products(db,tx,kind,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {products});
            }catch(SqlException ex) when(ex.Number==51024){return Results.Conflict(new {error="Un producto ya no existe. Vuelva a buscarlo."});}
            catch(SqlException ex){return Unavailable(app,"products",ex);}
        });
        // Ingresar only for a closed month without inventory; Modificar only for one that has it.
        group.MapPost("/{kind}/inventory",async Task<IResult> (string kind,Inventory req,HttpContext context,CancellationToken ct)=>{
            if(!Kind(kind))return Results.NotFound();
            var period=req.Period??"";
            if(!DateTime.TryParseExact(period+"-01","yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _)||req.Mode is not ("new" or "edit"))
                return Results.BadRequest(new {error="Elegí año y mes."});
            if(string.CompareOrdinal(period,Today()[..7])>=0)return Results.BadRequest(new {error="Solo se ingresan inventarios de meses cerrados."});
            const long max=9007199254740991;
            if(req.OpeningCents is <0 or >max||req.ClosingCents is <0 or >max)return Results.BadRequest(new {error="Ingresá dos montos válidos iguales o mayores que cero."});
            var user=context.User.Identity?.Name??"";
            if(user.Length is <1 or >256)return Results.Forbid();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                await using var cmd=new SqlCommand("""
                    DECLARE @now datetime2=SYSUTCDATETIME();
                    IF @mode='new'
                    BEGIN
                     IF EXISTS(SELECT 1 FROM dbo.POS365_PerishableInventory WITH (UPDLOCK,HOLDLOCK) WHERE Kind=@kind AND Period=@period) THROW 51025,'Ya existe',1;
                     INSERT dbo.POS365_PerishableInventory(Kind,Period,OpeningCents,ClosingCents,UpdatedAt,UpdatedBy) VALUES(@kind,@period,@opening,@closing,@now,@user);
                    END
                    ELSE
                    BEGIN
                     IF NOT EXISTS(SELECT 1 FROM dbo.POS365_PerishableInventory WITH (UPDLOCK,HOLDLOCK) WHERE Kind=@kind AND Period=@period) THROW 51026,'No existe',1;
                     INSERT dbo.POS365_PerishableInventoryHistory(Kind,Period,OpeningCents,ClosingCents,ChangedAt,ChangedBy)
                      SELECT Kind,Period,OpeningCents,ClosingCents,@now,@user FROM dbo.POS365_PerishableInventory WHERE Kind=@kind AND Period=@period;
                     UPDATE dbo.POS365_PerishableInventory SET OpeningCents=@opening,ClosingCents=@closing,UpdatedAt=@now,UpdatedBy=@user WHERE Kind=@kind AND Period=@period;
                    END;
                    SELECT @now;
                    """,db,tx);
                cmd.Parameters.Add("@kind",SqlDbType.VarChar,10).Value=kind;
                cmd.Parameters.Add("@period",SqlDbType.Char,7).Value=period;
                cmd.Parameters.Add("@mode",SqlDbType.VarChar,4).Value=req.Mode;
                cmd.Parameters.Add("@opening",SqlDbType.BigInt).Value=req.OpeningCents;
                cmd.Parameters.Add("@closing",SqlDbType.BigInt).Value=req.ClosingCents;
                cmd.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=user;
                var updated=(DateTime)(await cmd.ExecuteScalarAsync(ct))!;
                await tx.CommitAsync(ct);
                return Results.Ok(new {entry=new {openingCents=req.OpeningCents,closingCents=req.ClosingCents,updatedAt=DateTime.SpecifyKind(updated,DateTimeKind.Utc)}});
            }catch(SqlException ex) when(ex.Number==51025){return Results.Conflict(new {error="Este mes ya tiene inventarios. Usá Modificar."});}
            catch(SqlException ex) when(ex.Number==51026){return Results.Conflict(new {error="Este mes aún no tiene inventarios. Usá Ingresar."});}
            catch(SqlException ex){return Unavailable(app,"inventory",ex);}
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
                await using(var cmd=new SqlCommand("SELECT p.ProductId,p.Barcode,p.Name,pr.Amount,pr.Currency,p.Cabys FROM dbo.POS365_Product p LEFT JOIN dbo.POS365_ProductPrice pr ON pr.ProductId=p.ProductId AND pr.ListNumber=0 "+where+" ORDER BY p.Name,p.Code OFFSET @skip ROWS FETCH NEXT 20 ROWS ONLY",db))
                {
                    Params(cmd);cmd.Parameters.Add("@skip",SqlDbType.Int).Value=current*20;
                    await using var rd=await cmd.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))items.Add(new {id=rd.GetGuid(0).ToString(),barcode=rd.GetString(1),name=rd.GetString(2),price=rd.IsDBNull(3)?(decimal?)null:rd.GetDecimal(3),currency=rd.IsDBNull(4)?"Colón":rd.GetString(4),cabys=rd.GetString(5)});
                }
                return Results.Ok(new {items,total,page=current,pages});
            }catch(SqlException ex){return Unavailable(app,"catalog",ex);}
        });
    }
}
