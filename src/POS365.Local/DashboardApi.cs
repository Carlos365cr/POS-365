using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;

// Dashboard POS from SQL Server (no schema change). Returns every product with only what the
// original dashboard reads: codes, name, CABYS, price list 0, the General fields it filters and shows
// (supplier code, units per box, categories, supplier, warehouses, available stock), the replacement
// and average costs, the stored list 0 margin and the stock per warehouse kept by SQL purchases.
// The screen rebuilds the product objects and keeps its own filters, sorting and totals.
internal static class DashboardApi
{
    static readonly HashSet<string> General=["referencia","caja","categoria1","categoria2","categoria3","categoria4","proveedor","bodega","disponible"];
    static readonly HashSet<string> Costs=["crc_reposicion","crc_promedio"];
    static readonly HashSet<string> Prices=["lista0_ganancia"];
    static JsonArray Pick(string? json,HashSet<string> names)
    {
        var picked=new JsonArray();
        if(string.IsNullOrEmpty(json)||JsonNode.Parse(json) is not JsonArray rows)return picked;
        foreach(var row in rows)
            if(row is JsonArray f&&f.Count>0&&f[0] is JsonValue v&&v.TryGetValue<string>(out var name)&&names.Contains(name))picked.Add(f.DeepClone());
        return picked;
    }
    internal static void Map(WebApplication app,string cs)
    {
        app.MapGet("/api/dashboard/inventory",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var codes=new Dictionary<Guid,JsonArray>();
                await using(var cmd=new SqlCommand("SELECT i.ProductId,i.Identifier FROM dbo.POS365_ProductIdentifier i JOIN dbo.POS365_Product p ON p.ProductId=i.ProductId WHERE i.Identifier<>p.Code AND i.Identifier<>p.Barcode",db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct)){var id=rd.GetGuid(0);if(!codes.TryGetValue(id,out var list))codes[id]=list=new JsonArray();list.Add(rd.GetString(1));}
                var stocks=new Dictionary<Guid,JsonObject>();
                await using(var cmd=new SqlCommand("SELECT s.ProductId,s.Warehouse,s.Quantity FROM dbo.POS365_ProductStock s JOIN dbo.POS365_Product p ON p.ProductId=s.ProductId WHERE NOT "+PurchasePosting.ServiceSql,db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct)){var id=rd.GetGuid(0);if(!stocks.TryGetValue(id,out var s))stocks[id]=s=new JsonObject();s[rd.GetString(1)]=rd.GetDecimal(2);}
                var products=new JsonArray();
                await using(var cmd=new SqlCommand("""
                    SELECT p.ProductId,p.Code,p.Barcode,p.Name,p.Cabys,p.IncludesVAT,pr.Amount,pr.Currency,e.GeneralJson,e.CostsJson,e.PricesJson
                    FROM dbo.POS365_Product p
                    LEFT JOIN dbo.POS365_ProductPrice pr ON pr.ProductId=p.ProductId AND pr.ListNumber=0
                    LEFT JOIN dbo.POS365_ProductExtended e ON e.ProductId=p.ProductId
                    WHERE p.DeletedAt IS NULL
                    ORDER BY p.Name
                    """,db){CommandTimeout=120})
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        var id=rd.GetGuid(0);
                        products.Add(new JsonArray(id.ToString(),rd.GetString(1),rd.GetString(2),rd.GetString(3),rd.GetString(4),rd.GetBoolean(5),
                            rd.IsDBNull(6)?null:JsonValue.Create(rd.GetDecimal(6)),rd.IsDBNull(7)?"Colón":rd.GetString(7),
                            Pick(rd.IsDBNull(8)?null:rd.GetString(8),General),Pick(rd.IsDBNull(9)?null:rd.GetString(9),Costs),Pick(rd.IsDBNull(10)?null:rd.GetString(10),Prices),
                            codes.TryGetValue(id,out var c)?c:new JsonArray(),stocks.TryGetValue(id,out var s)?s:null));
                    }
                return Results.Text(new JsonObject{["products"]=products}.ToJsonString(),"application/json");
            }catch(SqlException ex){app.Logger.LogWarning("Dashboard SQL {Number}",ex.Number);return Results.Json(new {error="No se pudo consultar el inventario en SQL Server."},statusCode:503);}
        }).RequireAuthorization();
    }
}
