using System.Text.Json;
using Microsoft.Data.SqlClient;

public static class PosLookupApi
{
    public static void Map(WebApplication app, string connectionString)
    {
        // Solo consulta de articulos: NO confirma ventas, inventario ni pagos.
        app.MapGet("/api/pos/product", async (string? code, int? list, CancellationToken ct) =>
        {
            code = code?.Trim();
            var priceList = list ?? 0;
            if (string.IsNullOrWhiteSpace(code) || code.Length > 100 || priceList is < 0 or > 99)
                return Results.BadRequest(new { error = "Indique un codigo valido y una lista de precios entre 0 y 99." });
            try
            {
                await using var db = new SqlConnection(connectionString);
                await db.OpenAsync(ct);
                const string sql = """
                    SELECT TOP (1) p.ProductId, p.Code, p.Barcode, p.Name,
                           p.Cabys, p.IncludesVAT, r.Amount, r.Currency, e.PricesJson,
                           CASE WHEN CHARINDEX(N'"promotions"', e.OtherJson) > 0 THEN e.OtherJson END
                    FROM dbo.POS365_ProductIdentifier AS i
                    INNER JOIN dbo.POS365_Product AS p ON p.ProductId = i.ProductId
                    LEFT JOIN dbo.POS365_ProductExtended AS e ON e.ProductId = p.ProductId
                    LEFT JOIN dbo.POS365_ProductPrice AS r
                        ON r.ProductId = p.ProductId AND r.ListNumber = @list
                    WHERE i.Identifier = @code
                    """;
                await using var cmd = new SqlCommand(sql, db);
                cmd.Parameters.Add("@code", System.Data.SqlDbType.NVarChar, 100).Value = code;
                cmd.Parameters.Add("@list", System.Data.SqlDbType.Int).Value = priceList;
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                if (!await reader.ReadAsync(ct))
                    return Results.NotFound(new { error = "Articulo no encontrado.", code });
                // Dynamics (Venta escaner / Venta escala) are defined on Precio 1, so the till only
                // receives them for list 0. Same fields and flags as Articulos > Precios and Dinamicas.
                var prices = JsonSerializer.Deserialize<JsonElement>("[]");
                var promotions = JsonSerializer.Deserialize<JsonElement>("{}");
                if (priceList == 0)
                {
                    try
                    {
                        if (!reader.IsDBNull(8)) prices = JsonSerializer.Deserialize<JsonElement>(reader.GetString(8));
                        if (!reader.IsDBNull(9))
                        {
                            using var other = JsonDocument.Parse(reader.GetString(9));
                            if (other.RootElement.ValueKind == JsonValueKind.Object && other.RootElement.TryGetProperty("promotions", out var p) && p.ValueKind == JsonValueKind.Object)
                                promotions = p.Clone();
                        }
                    }
                    catch (JsonException) { prices = JsonSerializer.Deserialize<JsonElement>("[]"); promotions = JsonSerializer.Deserialize<JsonElement>("{}"); }
                }
                return Results.Ok(new
                {
                    id = reader.GetGuid(0),
                    code = reader.GetString(1),
                    barcode = reader.GetString(2),
                    name = reader.GetString(3),
                    cabys = reader.GetString(4),
                    includesVAT = reader.GetBoolean(5),
                    price = reader.IsDBNull(6) ? (decimal?)null : reader.GetDecimal(6),
                    currency = reader.IsDBNull(7) ? null : reader.GetString(7),
                    priceList,
                    prices,
                    promotions,
                    canInvoice = false,
                    message = "Consulta de catalogo SQL; la facturacion transaccional sigue pendiente."
                });
            }
            catch (SqlException ex)
            {
                app.Logger.LogWarning("Consulta POS SQL fallo. Codigo {Number}", ex.Number);
                return Results.Json(new { error = "No se pudo consultar SQL Server.", sqlError = ex.Number }, statusCode: 503);
            }
        });
    }
}
