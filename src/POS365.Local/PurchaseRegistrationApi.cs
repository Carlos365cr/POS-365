using Microsoft.Data.SqlClient;
using System.Data;

internal static class PurchaseRegistrationApi
{
    internal sealed record Line(Guid ProductId, decimal Quantity, decimal UnitCost, decimal Discount, decimal Tax);
    internal sealed record Request(string SupplierId, string SupplierName, string Reference, DateTimeOffset IssuedAt, string Currency, string PaymentType, string? DocumentKey, Line[] Lines);
    internal static void Map(WebApplication app, string cs)
    {
        var group = app.MapGroup("/api/purchases/registration").RequireAuthorization(p => p.RequireRole("Admin"));
        // Read-only reconciliation: match each incoming XML line against the SQL catalog.
        group.MapGet("/reconcile/{key}", async (string key, CancellationToken ct) =>
        {
            if (key.Length != 50 || key.Any(c => c < '0' || c > '9'))
                return Results.BadRequest(new { error = "Clave XML invalida." });
            await using var db = new SqlConnection(cs);
            await db.OpenAsync(ct);
            await using var cmd = new SqlCommand("SELECT XmlContent FROM dbo.POS365_PurchaseInbox WHERE DocumentKey=@key AND DocumentType=N'FacturaElectronica' AND Status=N'Pending'", db);
            cmd.Parameters.Add("@key", SqlDbType.Char, 50).Value = key;
            if (await cmd.ExecuteScalarAsync(ct) is not string xml)
                return Results.NotFound(new { error = "Factura pendiente no encontrada." });
            using var input = new StringReader(xml);
            using var reader = System.Xml.XmlReader.Create(input, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 5000000 });
            var doc = System.Xml.Linq.XDocument.Load(reader);
            string Value(System.Xml.Linq.XElement e, string name) => e.Elements().FirstOrDefault(x => x.Name.LocalName == name)?.Value.Trim() ?? "";
            var rows = new List<object>();
            foreach (var line in doc.Descendants().Where(x => x.Name.LocalName == "LineaDetalle"))
            {
                var codes = line.Elements().Where(x => x.Name.LocalName == "CodigoComercial")
                    .Select(x => Value(x,"Codigo")).Append(Value(line,"Codigo"))
                    .Where(x => x.Length > 0 && x.Length <= 100).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                var candidates = new Dictionary<Guid, object>();
                foreach (var code in codes)
                {
                    await using var lookup = new SqlCommand("""
                        SELECT TOP(51) p.ProductId,p.Code,p.Barcode,p.Name,p.Cabys
                        FROM dbo.POS365_Product p
                        WHERE p.Code=@code OR p.Barcode=@code OR EXISTS
                        (SELECT 1 FROM dbo.POS365_ProductIdentifier i WHERE i.ProductId=p.ProductId AND i.Identifier=@code)
                        ORDER BY p.ProductId
                        """, db);
                    lookup.Parameters.Add("@code",SqlDbType.NVarChar,100).Value=code;
                    await using var rd=await lookup.ExecuteReaderAsync(ct);
                    while(await rd.ReadAsync(ct))
                        candidates[rd.GetGuid(0)]=new { id=rd.GetGuid(0),code=rd.GetString(1),barcode=rd.GetString(2),name=rd.GetString(3),cabys=rd.GetString(4) };
                }
                rows.Add(new { number=Value(line,"NumeroLinea"), name=Value(line,"Detalle"), quantity=Value(line,"Cantidad"), codes, status=candidates.Count==1?"Matched":candidates.Count==0?"Missing":"Ambiguous", candidates=candidates.Values.Take(50).ToArray() });
            }
            return Results.Ok(rows);
        });
        group.MapPost("/", async (Request request, HttpContext context, CancellationToken ct) =>
        {
            // Initial manual purchase foundation only. XML and inventory posting require their own validated transaction.
            if (!string.IsNullOrWhiteSpace(request.DocumentKey))
                return Results.BadRequest(new { error = "Registro XML pendiente de conciliacion." });
            if (string.IsNullOrWhiteSpace(request.SupplierId) || request.SupplierId.Length > 50 ||
                string.IsNullOrWhiteSpace(request.SupplierName) || request.SupplierName.Length > 250 ||
                string.IsNullOrWhiteSpace(request.Reference) || request.Reference.Length > 100 ||
                request.Currency is not ("CRC" or "USD") || request.PaymentType is not ("Cash" or "Credit") ||
                request.Lines is null || request.Lines.Length is < 1 or > 1000 ||
                request.Lines.Any(l => l is null || l.ProductId == Guid.Empty || l.Quantity <= 0 || l.Quantity > 1000000 ||
                    l.UnitCost < 0 || l.UnitCost > 100000000 || l.Discount < 0 || l.Tax < 0 || l.Tax > 100000000 ||
                    l.Discount > l.Quantity*l.UnitCost))
                return Results.BadRequest(new { error = "Datos de compra invalidos." });
            decimal Round(decimal n) => Math.Round(n, 5, MidpointRounding.AwayFromZero);
            var totals = request.Lines.Select(l => Round(Round(l.Quantity)*Round(l.UnitCost)-Round(l.Discount)+Round(l.Tax))).ToArray();
            if (totals.Any(t => t < 0 || t >= 100000000000000m) || totals.Sum() >= 100000000000000m)
                return Results.BadRequest(new { error = "Importe fuera de rango." });
            // Keep this endpoint explicitly non-posting until inventory and accounts payable are migrated.
            return Results.Json(new { error = "Registro definitivo pendiente de inventario y cuentas por pagar.", validated = true, total = totals.Sum() }, statusCode: 501);
        });
    }
}
