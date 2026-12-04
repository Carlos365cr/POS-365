using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;

// CXP payments in SQL Server (schema 21). The original kept up to 20 demo payments in its snapshot
// and mirrored each one in Control de salidas; here they are real records:
// GET returns the credit purchases (POS365_PurchasePayable) as invoices, the suppliers and the payments.
// POST includes, modifies or annuls a payment: it moves POS365_PurchasePayable.Balance (an abono can
// never exceed what is left), and writes the linked Control de salidas entry in the same transaction.
internal static class CxpApi
{
    internal sealed record Allocation(string? Invoice,long Amount);
    internal sealed record Request(string? Action,string? Id,int Revision,string? Supplier,string? Document,string? Date,string? Comment,long Cash,Allocation[]? Allocations);
    const string ExitType="AB - ABONO A FACTURA",Rubro="Pagos de facturas crédito";
    static void P(SqlCommand c,string name,SqlDbType type,object? value,int size=0)
    {
        var p=size==0?c.Parameters.Add(name,type):c.Parameters.Add(name,type,size);p.Value=value??DBNull.Value;
    }
    static async Task<bool> Lock(SqlConnection db,SqlTransaction tx,string resource,CancellationToken ct)
    {
        await using var lk=new SqlCommand("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=@res,@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @r;",db,tx);
        P(lk,"@res",SqlDbType.NVarChar,resource,255);
        return Convert.ToInt32(await lk.ExecuteScalarAsync(ct))>=0;
    }
    // Payments as the original screen keeps them: amounts in colones, allocations by purchase id.
    static async Task<List<Dictionary<string,object>>> Payments(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var list=new List<Dictionary<string,object>>();var byId=new Dictionary<string,Dictionary<string,decimal>>();
        await using(var cmd=new SqlCommand("SELECT PaymentId,SupplierId,Document,PaymentDate,Comment,CashCents,Status,CashOutId,Revision,UpdatedAt FROM dbo.POS365_CxpPayment ORDER BY CreatedAt,PaymentId",db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
            {
                var allocations=new Dictionary<string,decimal>();byId[rd.GetString(0)]=allocations;
                list.Add(new(){["id"]=rd.GetString(0),["supplier"]=rd.GetString(1),["document"]=rd.GetString(2),["date"]=CashOutApi.Day(rd.GetDateTime(3)),
                    ["comment"]=rd.GetString(4),["cash"]=rd.GetInt64(5)/100m,["status"]=rd.GetString(6),["sourceCashOutId"]=rd.GetGuid(7),["revision"]=rd.GetInt32(8),
                    ["updatedAt"]=DateTime.SpecifyKind(rd.GetDateTime(9),DateTimeKind.Utc),["allocations"]=allocations});
            }
        await using(var cmd=new SqlCommand("SELECT PaymentId,PurchaseId,AmountCents FROM dbo.POS365_CxpPaymentAllocation",db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
                if(byId.TryGetValue(rd.GetString(0),out var a))a[rd.GetGuid(1).ToString()]=rd.GetInt64(2)/100m;
        return list;
    }
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/cxp-payments").RequireAuthorization(p=>p.RequireRole("Admin"));
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var invoices=new List<object>();var providers=new List<object>();var seen=new HashSet<string>();
                await using(var cmd=new SqlCommand("""
                    SELECT p.PurchaseId,p.SupplierId,p.SupplierName,p.Warehouse,p.Reference,p.IssuedAt,a.DueDate,a.OriginalAmount,a.Currency
                    FROM dbo.POS365_PurchasePayable a JOIN dbo.POS365_Purchase p ON p.PurchaseId=a.PurchaseId AND p.Status='active'
                    ORDER BY p.SupplierName,p.IssuedAt,p.Reference
                    """,db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))
                    {
                        // balance is the amount before payments, as in the original: the screen subtracts the payments itself.
                        var original=decimal.Round(rd.GetDecimal(7),2);
                        invoices.Add(new {id=rd.GetGuid(0).ToString(),supplier=rd.GetString(1),warehouse=rd.GetString(3),account=rd.GetString(4)+(rd.GetString(8)=="USD"?" (USD)":""),
                            date=rd.GetFieldValue<DateTimeOffset>(5).ToString("yyyy-MM-dd"),due=CashOutApi.Day(rd.GetDateTime(6)),original,balance=original});
                        if(seen.Add(rd.GetString(1)))providers.Add(new {id=rd.GetString(1),name=rd.GetString(2)});
                    }
                return Results.Ok(new {invoices,providers,payments=await Payments(db,null,ct)});
            }catch(SqlException ex){app.Logger.LogWarning("CXP GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar los saldos CXP. Inicialice el esquema 21."},statusCode:503);}
        });
        group.MapPost("",async Task<IResult> (Request req,HttpContext context,CancellationToken ct)=>{
            var action=req.Action??"";var user=context.User.Identity?.Name??"";
            if(action is not ("include" or "modify" or "annul"))return Results.BadRequest(new {error="Operación de abono inválida."});
            if(user.Length is <1 or >256)return Results.Forbid();
            var document=(req.Document??"").Trim();var comment=req.Comment??"";
            var allocations=req.Allocations??[];
            DateTime date=default;
            if(action!="annul")
            {
                if(string.IsNullOrWhiteSpace(req.Supplier)||req.Supplier.Length>50)return Results.BadRequest(new {error="Seleccioná un proveedor."});
                if(allocations.Length is 0 or >500||allocations.Any(a=>!Guid.TryParse(a.Invoice,out _)||a.Amount<=0)||allocations.Select(a=>Guid.Parse(a.Invoice!)).Distinct().Count()!=allocations.Length)
                    return Results.BadRequest(new {error="Seleccioná al menos una factura con un abono mayor que cero."});
                if(req.Cash<=0||allocations.Sum(a=>a.Amount)!=req.Cash)return Results.BadRequest(new {error="El efectivo debe coincidir con el total del pago."});
                if(!DateTime.TryParseExact(req.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date))return Results.BadRequest(new {error="Ingresá una fecha válida."});
                if(document.Length>80||comment.Length>300)return Results.BadRequest(new {error="El documento admite 80 caracteres y el comentario 300."});
            }
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                if(!await Lock(db,tx,"POS365.Cxp",ct)||!await Lock(db,tx,"POS365.CashOut",ct))return Results.Conflict(new {error="Otro abono está en proceso. Reintente."});
                // The payment being changed, if any.
                (string Supplier,string SupplierName,string Status,Guid CashOut,int Revision)? previous=null;var oldAllocations=new Dictionary<Guid,long>();
                if(action!="include")
                {
                    await using(var read=new SqlCommand("SELECT SupplierId,SupplierName,Status,CashOutId,Revision FROM dbo.POS365_CxpPayment WHERE PaymentId=@id",db,tx))
                    {
                        P(read,"@id",SqlDbType.VarChar,req.Id,12);
                        await using var rd=await read.ExecuteReaderAsync(ct);
                        if(await rd.ReadAsync(ct))previous=(rd.GetString(0),rd.GetString(1),rd.GetString(2),rd.GetGuid(3),rd.GetInt32(4));
                    }
                    if(previous is null||previous.Value.Status!="active"||previous.Value.Revision!=req.Revision)
                        return Results.Conflict(new {error="El abono cambió o ya está anulado. Vuelva a abrir CXP."});
                    if(action=="modify"&&previous.Value.Supplier!=req.Supplier)return Results.BadRequest(new {error="Para cambiar de proveedor, anule el abono y registre uno nuevo."});
                    await using var old=new SqlCommand("SELECT PurchaseId,AmountCents FROM dbo.POS365_CxpPaymentAllocation WHERE PaymentId=@id",db,tx);
                    P(old,"@id",SqlDbType.VarChar,req.Id,12);
                    await using var ord=await old.ExecuteReaderAsync(ct);
                    while(await ord.ReadAsync(ct))oldAllocations[ord.GetGuid(0)]=ord.GetInt64(1);
                }
                var supplier=action=="annul"?previous!.Value.Supplier:req.Supplier!;
                string supplierName;
                if(action=="annul")supplierName=previous!.Value.SupplierName;
                else
                {
                    await using var name=new SqlCommand("SELECT SupplierName FROM dbo.POS365_PurchaseSupplier WHERE SupplierId=@s",db,tx);P(name,"@s",SqlDbType.NVarChar,supplier,50);
                    if(await name.ExecuteScalarAsync(ct) is not string n)return Results.Conflict(new {error="El proveedor no existe en SQL."});
                    supplierName=n;
                    if(document.Length>0)
                    {
                        // Same rule as the original: a supplier's document is registered once.
                        await using var dup=new SqlCommand("SELECT TOP(1) PaymentId FROM dbo.POS365_CxpPayment WHERE SupplierId=@s AND Document=@d AND PaymentId<>ISNULL(@id,'')",db,tx);
                        P(dup,"@s",SqlDbType.NVarChar,supplier,50);P(dup,"@d",SqlDbType.NVarChar,document,80);P(dup,"@id",SqlDbType.VarChar,action=="modify"?req.Id:null,12);
                        if(await dup.ExecuteScalarAsync(ct) is string)return Results.Conflict(new {error="Ese documento ya fue registrado para este proveedor."});
                    }
                }
                // Give back what this payment had taken, then take the new amounts.
                foreach(var (purchase,cents) in oldAllocations)
                {
                    await using var back=new SqlCommand("UPDATE dbo.POS365_PurchasePayable SET Balance=Balance+@a WHERE PurchaseId=@p",db,tx);
                    P(back,"@a",SqlDbType.Decimal,cents/100m);P(back,"@p",SqlDbType.UniqueIdentifier,purchase);await back.ExecuteNonQueryAsync(ct);
                }
                if(action!="annul")
                    foreach(var a in allocations)
                    {
                        await using var take=new SqlCommand("UPDATE dbo.POS365_PurchasePayable SET Balance=Balance-@a WHERE PurchaseId=@p AND SupplierId=@s AND Balance>=@a",db,tx);
                        P(take,"@a",SqlDbType.Decimal,a.Amount/100m);P(take,"@p",SqlDbType.UniqueIdentifier,Guid.Parse(a.Invoice!));P(take,"@s",SqlDbType.NVarChar,supplier,50);
                        if(await take.ExecuteNonQueryAsync(ct)!=1)
                            return Results.Conflict(new {error="El abono supera el saldo disponible de una factura. Revisá la selección."});
                    }
                var now=DateTime.UtcNow;var day=CashOutApi.Day(now.AddHours(-6));
                string id;Guid cashOut;
                if(action=="include")
                {
                    // Payment number per year, and its Control de salidas entry with the next sequence.
                    var year=day[..4];
                    await using(var next=new SqlCommand("SELECT ISNULL(MAX(CONVERT(int,RIGHT(PaymentId,7))),0)+1 FROM dbo.POS365_CxpPayment WHERE PaymentId LIKE @y",db,tx))
                    {
                        P(next,"@y",SqlDbType.VarChar,year+"-%",6);var n=Convert.ToInt32(await next.ExecuteScalarAsync(ct));
                        if(n>9999999)return Results.Conflict(new {error="Consecutivos de abonos agotados para este año."});
                        id=year+"-"+n.ToString("D7",CultureInfo.InvariantCulture);
                    }
                    string sequence;
                    await using(var next=new SqlCommand("SELECT ISNULL(MAX(CONVERT(int,RIGHT([Sequence],7))),0)+1 FROM dbo.POS365_CashOut WHERE [Sequence] LIKE @y",db,tx))
                    {
                        P(next,"@y",SqlDbType.VarChar,year+"-%",6);var n=Convert.ToInt32(await next.ExecuteScalarAsync(ct));
                        if(n>9999999)return Results.Conflict(new {error="Consecutivos de salidas agotados para este año."});
                        sequence=year+"-"+n.ToString("D7",CultureInfo.InvariantCulture);
                    }
                    cashOut=Guid.NewGuid();
                    await using var insert=new SqlCommand("INSERT dbo.POS365_CashOut("+CashOutApi.Columns+") VALUES(@id,@sequence,@system,@payment,@name,@ident,@reference,@rubro,@type,@comment,@cents,'active',1,@now,@now,NULL,@user,@user,N'[]')",db,tx);
                    P(insert,"@id",SqlDbType.UniqueIdentifier,cashOut);P(insert,"@sequence",SqlDbType.VarChar,sequence,12);
                    P(insert,"@system",SqlDbType.Date,DateTime.ParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture));P(insert,"@payment",SqlDbType.Date,date);
                    P(insert,"@name",SqlDbType.NVarChar,supplierName,500);P(insert,"@ident",SqlDbType.NVarChar,supplier,200);P(insert,"@reference",SqlDbType.NVarChar,document.Length>0?document:id,200);
                    P(insert,"@rubro",SqlDbType.NVarChar,Rubro,100);P(insert,"@type",SqlDbType.NVarChar,ExitType,200);P(insert,"@comment",SqlDbType.NVarChar,comment,4000);
                    P(insert,"@cents",SqlDbType.BigInt,req.Cash);P(insert,"@now",SqlDbType.DateTime2,now);P(insert,"@user",SqlDbType.NVarChar,user,256);
                    await insert.ExecuteNonQueryAsync(ct);
                    await using var payment=new SqlCommand("""
                        INSERT dbo.POS365_CxpPayment(PaymentId,SupplierId,SupplierName,Document,PaymentDate,Comment,CashCents,Status,CashOutId,Revision,CreatedAt,CreatedBy,UpdatedAt,UpdatedBy)
                        VALUES(@id,@s,@name,@doc,@date,@comment,@cash,'active',@cashout,1,@now,@user,@now,@user)
                        """,db,tx);
                    P(payment,"@id",SqlDbType.VarChar,id,12);P(payment,"@s",SqlDbType.NVarChar,supplier,50);P(payment,"@name",SqlDbType.NVarChar,supplierName,250);
                    P(payment,"@doc",SqlDbType.NVarChar,document,80);P(payment,"@date",SqlDbType.Date,date);P(payment,"@comment",SqlDbType.NVarChar,comment,300);
                    P(payment,"@cash",SqlDbType.BigInt,req.Cash);P(payment,"@cashout",SqlDbType.UniqueIdentifier,cashOut);P(payment,"@now",SqlDbType.DateTime2,now);P(payment,"@user",SqlDbType.NVarChar,user,256);
                    await payment.ExecuteNonQueryAsync(ct);
                }
                else
                {
                    id=req.Id!;cashOut=previous!.Value.CashOut;
                    CashOutApi.Entry? entry=null;
                    await using(var read=new SqlCommand("SELECT "+CashOutApi.Columns+" FROM dbo.POS365_CashOut WHERE Id=@id",db,tx))
                    {
                        P(read,"@id",SqlDbType.UniqueIdentifier,cashOut);
                        await using var rd=await read.ExecuteReaderAsync(ct);if(await rd.ReadAsync(ct))entry=CashOutApi.Read(rd);
                    }
                    if(entry is null)return Results.Conflict(new {error="No se encontró la salida vinculada al abono."});
                    // The linked entry keeps its history, as Control de salidas does.
                    var history=new List<CashOutApi.History>(entry.History){new(now,user,entry.ContactName,entry.Identification,entry.Reference,entry.Rubro,entry.ExitType,entry.Comment,entry.AmountCents,entry.PaymentDate,entry.Status)};
                    await using(var update=new SqlCommand(action=="annul"
                        ?"UPDATE dbo.POS365_CashOut SET Status='annulled',AnnulledAt=@now,UpdatedAt=@now,UpdatedBy=@user,Revision=Revision+1,HistoryJson=@history WHERE Id=@id AND Status='active'"
                        :"UPDATE dbo.POS365_CashOut SET PaymentDate=@payment,ContactName=@name,Identification=@ident,Reference=@reference,Comment=@comment,AmountCents=@cents,UpdatedAt=@now,UpdatedBy=@user,Revision=Revision+1,HistoryJson=@history WHERE Id=@id AND Status='active'",db,tx))
                    {
                        P(update,"@id",SqlDbType.UniqueIdentifier,cashOut);P(update,"@now",SqlDbType.DateTime2,now);P(update,"@user",SqlDbType.NVarChar,user,256);
                        P(update,"@history",SqlDbType.NVarChar,JsonSerializer.Serialize(history,CashOutApi.Json),-1);
                        P(update,"@payment",SqlDbType.Date,date==default?DBNull.Value:(object)date);P(update,"@name",SqlDbType.NVarChar,supplierName,500);P(update,"@ident",SqlDbType.NVarChar,supplier,200);
                        P(update,"@reference",SqlDbType.NVarChar,document.Length>0?document:id,200);P(update,"@comment",SqlDbType.NVarChar,comment,4000);P(update,"@cents",SqlDbType.BigInt,req.Cash);
                        if(await update.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new {error="La salida vinculada ya no está activa. Revise Control de salidas."});
                    }
                    await using var payment=new SqlCommand(action=="annul"
                        ?"UPDATE dbo.POS365_CxpPayment SET Status='annulled',Revision=Revision+1,UpdatedAt=@now,UpdatedBy=@user WHERE PaymentId=@id"
                        :"UPDATE dbo.POS365_CxpPayment SET Document=@doc,PaymentDate=@date,Comment=@comment,CashCents=@cash,Revision=Revision+1,UpdatedAt=@now,UpdatedBy=@user WHERE PaymentId=@id; DELETE dbo.POS365_CxpPaymentAllocation WHERE PaymentId=@id;",db,tx);
                    P(payment,"@id",SqlDbType.VarChar,id,12);P(payment,"@doc",SqlDbType.NVarChar,document,80);P(payment,"@date",SqlDbType.Date,date==default?DBNull.Value:(object)date);
                    P(payment,"@comment",SqlDbType.NVarChar,comment,300);P(payment,"@cash",SqlDbType.BigInt,req.Cash);P(payment,"@now",SqlDbType.DateTime2,now);P(payment,"@user",SqlDbType.NVarChar,user,256);
                    await payment.ExecuteNonQueryAsync(ct);
                }
                // An annulled payment keeps its allocations (they show what it had paid); they no longer count.
                if(action!="annul")
                    foreach(var a in allocations)
                    {
                        await using var add=new SqlCommand("INSERT dbo.POS365_CxpPaymentAllocation(PaymentId,PurchaseId,AmountCents) VALUES(@id,@p,@a)",db,tx);
                        P(add,"@id",SqlDbType.VarChar,id,12);P(add,"@p",SqlDbType.UniqueIdentifier,Guid.Parse(a.Invoice!));P(add,"@a",SqlDbType.BigInt,a.Amount);
                        await add.ExecuteNonQueryAsync(ct);
                    }
                // Envío por WhatsApp (schema 31): the payment and its Control de salidas copies are queued with it.
                await WhatsappApi.EnqueueCxpPayment(app.Logger,db,tx,id,ct);
                var payments=await Payments(db,tx,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {id,payments});
            }catch(SqlException ex){app.Logger.LogWarning("CXP POST SQL {Number}",ex.Number);return Results.Json(new {error="No se confirmó el abono en SQL. Abra CXP otra vez para revisar antes de reintentar."},statusCode:503);}
        });
    }
}
