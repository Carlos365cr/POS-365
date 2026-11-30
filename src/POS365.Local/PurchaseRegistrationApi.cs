using Microsoft.Data.SqlClient;
using System.Data;

internal static class PurchaseRegistrationApi
{
    internal sealed record Line(Guid ProductId, decimal Quantity, decimal UnitCost, decimal Discount, decimal Tax);
    internal sealed record Request(string SupplierId, string SupplierName, string Reference, DateTimeOffset IssuedAt, string Currency, string PaymentType, string? DocumentKey, Line[] Lines);
    internal static void Map(WebApplication app, string cs)
    {
        var group = app.MapGroup("/api/purchases/registration").RequireAuthorization(p => p.RequireRole("Admin"));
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
