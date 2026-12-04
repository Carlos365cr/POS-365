using System.Data;
using Microsoft.Data.SqlClient;

// Lotes in SQL Server (schema 17). GET returns what the original's purchaseLotRows() needs:
// SQL purchases whose lines carry a lot (lot entries), the lot movements summed per product,
// warehouse and lot (adjustments) and the last 200 movements. Sales by lot are not migrated yet.
// POST saves a transfer, adjustment or copy; like the original it never changes the general stock,
// only an administrator may save, and resending the same movement id is accepted once.
internal static class LotsApi
{
    internal sealed record Movement(string? Id,string? Kind,string? ProductKey,string? Code,string? Name,string? Warehouse,
        string? Source,string? Target,decimal Quantity,string? Reason);
    static bool Valid(string? value,int max=100)=>value is not null&&value.Trim().Length>0&&value.Length<=max;
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/lots").RequireAuthorization();
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var purchases=new Dictionary<Guid,(object Header,List<object> Lines)>();
                await using(var cmd=new SqlCommand("""
                    SELECT p.PurchaseId,p.Reference,p.IssuedAt,p.CreatedAt,p.SupplierName,p.Warehouse,
                           l.LineNumber,l.ProductId,pr.Code,pr.Barcode,pr.Name,l.Quantity,l.Lot
                    FROM dbo.POS365_PurchaseLine l
                    JOIN dbo.POS365_Purchase p ON p.PurchaseId=l.PurchaseId
                    JOIN dbo.POS365_Product pr ON pr.ProductId=l.ProductId
                    WHERE l.Lot<>N''
                    ORDER BY p.CreatedAt,l.LineNumber
                    """,db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        var id=rd.GetGuid(0);
                        if(!purchases.TryGetValue(id,out var entry))
                        {
                            entry=(new {id,invoice=rd.GetString(1),sequence=rd.GetString(1),invoiceDate=rd.GetFieldValue<DateTimeOffset>(2).ToString("yyyy-MM-dd"),
                                receivedDate=rd.GetDateTime(3).ToString("yyyy-MM-dd"),supplier=new {name=rd.GetString(4)},warehouse=rd.GetString(5),status="saved"},new List<object>());
                            purchases[id]=entry;
                        }
                        entry.Lines.Add(new {lotProductKey=rd.GetGuid(7).ToString(),code=rd.GetString(8),barcode=rd.GetString(9),name=rd.GetString(10),
                            quantity=rd.GetDecimal(11),lot=rd.GetString(12)});
                    }
                var adjustments=new List<object>();
                await using(var cmd=new SqlCommand("""
                    SELECT ProductKey,Warehouse,Lot,MAX(Code),MAX(Name),SUM(Delta) FROM dbo.POS365_LotMovementEntry
                    GROUP BY ProductKey,Warehouse,Lot
                    """,db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                        adjustments.Add(new {productKey=rd.GetString(0),warehouse=rd.GetString(1),lot=rd.GetString(2),code=rd.GetString(3),name=rd.GetString(4),quantity=rd.GetDecimal(5)});
                // Facturación interna: the units of each lot taken out by invoices (returns put them back), as in 1.97.
                var sales=new List<object>();
                await using(var cmd=new SqlCommand("""
                    IF OBJECT_ID(N'dbo.POS365_InternalDocumentLine') IS NOT NULL
                    SELECT CONVERT(nvarchar(36),ProductId),Warehouse,Lot,MAX(Code),MAX(Name),SUM(Units) FROM dbo.POS365_InternalDocumentLine
                    WHERE Lot<>N'' GROUP BY ProductId,Warehouse,Lot
                    """,db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                        sales.Add(new {productKey=rd.GetString(0).ToLowerInvariant(),warehouse=rd.GetString(1),lot=rd.GetString(2),code=rd.GetString(3),name=rd.GetString(4),quantity=rd.GetDecimal(5)});
                var history=new List<object>();
                await using(var cmd=new SqlCommand("""
                    SELECT TOP(200) MovementId,Kind,Source,Target,Quantity,Reason,Author,CreatedAt FROM dbo.POS365_LotMovement
                    ORDER BY CreatedAt DESC,MovementId DESC
                    """,db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                        history.Add(new {id=rd.GetString(0),kind=rd.GetString(1),source=rd.GetString(2),target=rd.GetString(3),quantity=rd.GetDecimal(4),
                            reason=rd.GetString(5),author=rd.GetString(6),date=rd.GetDateTime(7).ToString("yyyy-MM-dd HH:mm:ss")});
                return Results.Ok(new {purchases=purchases.Values.Select(p=>new {header=p.Header,lines=p.Lines}),sales,adjustments,history});
            }catch(SqlException ex){app.Logger.LogWarning("Lots GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar los lotes. Inicialice el esquema 17."},statusCode:503);}
        });
        group.MapPost("",async Task<IResult> (Movement body,HttpContext context,CancellationToken ct)=>{
            if(!context.User.IsInRole("Admin"))return Results.Json(new {error="Solo un administrador puede ajustar lotes."},statusCode:403);
            // Same validation as the original lotMovement().
            if(!Valid(body.Id)||body.Kind is not ("transfer" or "adjust" or "copy")||!Valid(body.ProductKey,200)||!Valid(body.Code,200)||!Valid(body.Name,1000)||
               !Valid(body.Warehouse)||!Valid(body.Source)||!Valid(body.Reason,500)||body.Quantity==0||Math.Abs(body.Quantity)>1000000000000m||decimal.Round(body.Quantity,6)!=body.Quantity)
                return Results.BadRequest(new {error="Revise producto, lote, cantidad y motivo."});
            var source=body.Source!.Trim();var target=body.Kind=="adjust"?"":body.Target?.Trim()??"";
            if(body.Kind!="adjust"&&(!Valid(target)||target==source||body.Quantity<=0))
                return Results.BadRequest(new {error="Elija otro lote de destino y una cantidad positiva."});
            var entries=body.Kind=="adjust"?new[]{(Lot:source,Delta:body.Quantity)}:
                body.Kind=="transfer"?new[]{(Lot:source,Delta:-body.Quantity),(Lot:target,Delta:body.Quantity)}:new[]{(Lot:target,Delta:body.Quantity)};
            var user=context.User.Identity?.Name??"";
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                await using(var existing=new SqlCommand("SELECT Kind,ProductKey,Warehouse,Source,Target,Quantity,Reason FROM dbo.POS365_LotMovement WITH (UPDLOCK,HOLDLOCK) WHERE MovementId=@id",db,tx))
                {
                    existing.Parameters.Add("@id",SqlDbType.NVarChar,100).Value=body.Id;
                    await using var rd=await existing.ExecuteReaderAsync(ct);
                    if(await rd.ReadAsync(ct))
                    {
                        // A retry of the same movement is confirmed without applying it twice.
                        var same=rd.GetString(0)==body.Kind&&rd.GetString(1)==body.ProductKey&&rd.GetString(2)==body.Warehouse&&rd.GetString(3)==source&&
                            rd.GetString(4)==target&&rd.GetDecimal(5)==body.Quantity&&rd.GetString(6)==body.Reason!.Trim();
                        return same?Results.Ok(new {ok=true,id=body.Id}):Results.Conflict(new {error="El movimiento ya existe con otros datos. Recargue el historial."});
                    }
                }
                await using(var save=new SqlCommand("""
                    INSERT dbo.POS365_LotMovement(MovementId,Kind,ProductKey,Code,Name,Warehouse,Source,Target,Quantity,Reason,Author,CreatedAt)
                    VALUES(@id,@kind,@product,@code,@name,@warehouse,@source,@target,@quantity,@reason,@user,SYSUTCDATETIME())
                    """,db,tx))
                {
                    save.Parameters.Add("@id",SqlDbType.NVarChar,100).Value=body.Id;save.Parameters.Add("@kind",SqlDbType.VarChar,10).Value=body.Kind;
                    save.Parameters.Add("@product",SqlDbType.NVarChar,200).Value=body.ProductKey;save.Parameters.Add("@code",SqlDbType.NVarChar,200).Value=body.Code;
                    save.Parameters.Add("@name",SqlDbType.NVarChar,1000).Value=body.Name;save.Parameters.Add("@warehouse",SqlDbType.NVarChar,100).Value=body.Warehouse;
                    save.Parameters.Add("@source",SqlDbType.NVarChar,100).Value=source;save.Parameters.Add("@target",SqlDbType.NVarChar,100).Value=target;
                    var q=save.Parameters.Add("@quantity",SqlDbType.Decimal);q.Precision=28;q.Scale=6;q.Value=body.Quantity;
                    save.Parameters.Add("@reason",SqlDbType.NVarChar,500).Value=body.Reason!.Trim();save.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=user;
                    await save.ExecuteNonQueryAsync(ct);
                }
                for(var i=0;i<entries.Length;i++)
                {
                    await using var entry=new SqlCommand("""
                        INSERT dbo.POS365_LotMovementEntry(MovementId,EntryNumber,ProductKey,Code,Name,Warehouse,Lot,Delta)
                        VALUES(@id,@number,@product,@code,@name,@warehouse,@lot,@delta)
                        """,db,tx);
                    entry.Parameters.Add("@id",SqlDbType.NVarChar,100).Value=body.Id;entry.Parameters.Add("@number",SqlDbType.Int).Value=i+1;
                    entry.Parameters.Add("@product",SqlDbType.NVarChar,200).Value=body.ProductKey;entry.Parameters.Add("@code",SqlDbType.NVarChar,200).Value=body.Code;
                    entry.Parameters.Add("@name",SqlDbType.NVarChar,1000).Value=body.Name;entry.Parameters.Add("@warehouse",SqlDbType.NVarChar,100).Value=body.Warehouse;
                    entry.Parameters.Add("@lot",SqlDbType.NVarChar,100).Value=entries[i].Lot;
                    var d=entry.Parameters.Add("@delta",SqlDbType.Decimal);d.Precision=28;d.Scale=6;d.Value=entries[i].Delta;
                    await entry.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
                return Results.Ok(new {ok=true,id=body.Id});
            }catch(SqlException ex){app.Logger.LogWarning("Lots POST SQL {Number}",ex.Number);return Results.Json(new {error="No se guardó el movimiento de lote en SQL. Inicialice el esquema 17."},statusCode:503);}
        });
    }
}
