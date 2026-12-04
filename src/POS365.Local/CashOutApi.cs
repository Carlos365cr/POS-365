using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.SqlClient;

internal static class CashOutApi
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Request(string? Operation, Guid? Id, int Revision, string? ContactName, string? Identification, string? Reference, string? Rubro, string? ExitType, string? Comment, string? PaymentDate, string? Amount);
    internal sealed record Entry(Guid Id,string Sequence,string SystemDate,string PaymentDate,string ContactName,string Identification,string Reference,string Rubro,string ExitType,string Comment,long AmountCents,string Status,int Revision,DateTime CreatedAt,DateTime UpdatedAt,DateTime? AnnulledAt,string CreatedBy,string UpdatedBy,List<History> History)
    {
        public string ContactId => "cash-"+Identification+"-"+ContactName;
    }
    internal sealed record History(DateTime ChangedAt,string ChangedBy,string ContactName,string Identification,string Reference,string Rubro,string ExitType,string Comment,long AmountCents,string PaymentDate,string Status);
    internal const string Columns="Id,[Sequence],SystemDate,PaymentDate,ContactName,Identification,Reference,Rubro,ExitType,Comment,AmountCents,Status,Revision,CreatedAt,UpdatedAt,AnnulledAt,CreatedBy,UpdatedBy,HistoryJson";
    internal static string Day(DateTime d)=>d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    static DateTime Utc(DateTime d)=>DateTime.SpecifyKind(d,DateTimeKind.Utc);
    internal static Entry Read(SqlDataReader r)=>new(r.GetGuid(0),r.GetString(1),Day(r.GetDateTime(2)),Day(r.GetDateTime(3)),r.GetString(4),r.GetString(5),r.GetString(6),r.GetString(7),r.GetString(8),r.GetString(9),r.GetInt64(10),r.GetString(11),r.GetInt32(12),Utc(r.GetDateTime(13)),Utc(r.GetDateTime(14)),r.IsDBNull(15)?null:Utc(r.GetDateTime(15)),r.GetString(16),r.GetString(17),JsonSerializer.Deserialize<List<History>>(r.GetString(18),Json)??new());
    static void P(SqlCommand c,string name,SqlDbType type,object? value,int size=0)
    {
        var p=size==0?c.Parameters.Add(name,type):c.Parameters.Add(name,type,size);p.Value=value??DBNull.Value;
    }
    static string Trim(string? s)=>s?.Trim()??"";
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/cash-outs").RequireAuthorization(p=>p.RequireRole("Admin"));
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try {
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var entries=new List<Entry>();
                await using(var cmd=new SqlCommand("SELECT "+Columns+" FROM dbo.POS365_CashOut ORDER BY [Sequence]",db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))entries.Add(Read(rd));
                var contacts=new List<object>();
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var e in entries.AsEnumerable().Reverse())
                    if(seen.Add(e.Identification.Length>0?e.Identification:"name:"+e.ContactName))contacts.Add(new {id=e.ContactId,name=e.ContactName,cedula=e.Identification});
                await using(var cmd=new SqlCommand("SELECT SupplierId,SupplierName FROM dbo.POS365_PurchaseSupplier ORDER BY SupplierName",db))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))if(seen.Add(rd.GetString(0)))contacts.Add(new {id=rd.GetString(0),name=rd.GetString(1),cedula=rd.GetString(0)});
                return Results.Ok(new {entries,contacts});
            }catch(SqlException ex){app.Logger.LogWarning("CashOut GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar las salidas. Inicialice el esquema 12."},statusCode:503);}
        });
        group.MapPost("",async Task<IResult> (Request req,HttpContext context,CancellationToken ct)=>{
            string op=Trim(req.Operation),name=Trim(req.ContactName),id=Trim(req.Identification),reference=Trim(req.Reference),rubro=Trim(req.Rubro),type=Trim(req.ExitType),comment=Trim(req.Comment);
            if(op is not ("incluir" or "modificar" or "anular"))return Results.BadRequest(new {error="Operación inválida."});
            if(op!="incluir" && (req.Id is null||req.Revision<=0))return Results.BadRequest(new {error="Seleccione una salida."});
            if(op=="incluir" && req.Id is not null)return Results.BadRequest(new {error="Identificador de inclusión inválido."});
            long cents=0;DateTime payment=default;
            if(op!="anular"){
                string amount=Trim(req.Amount).Replace(",",".");
                if(name.Length is <1 or >500||id.Length>200||reference.Length is <1 or >200||type.Length>200||comment.Length>4000||
                    rubro is not ("Pagos general" or "Pagos de facturas contado" or "Pagos de facturas crédito")||
                    !DateTime.TryParseExact(req.PaymentDate,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out payment)||
                    !System.Text.RegularExpressions.Regex.IsMatch(amount,@"^\d+(?:\.\d{0,2})?$")||
                    !decimal.TryParse(amount,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var money)||money<=0||money>90071992547409.91m)
                    return Results.BadRequest(new {error="Revise contacto, referencia, rubro, fecha y monto positivo (máximo dos decimales)."});
                cents=(long)(money*100m);
            }
            string user=context.User.Identity?.Name??"";
            if(user.Length is <1 or >256)return Results.Forbid();
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(ct);
                await using(var lk=new SqlCommand("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.CashOut',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=10000; SELECT @r;",db,tx))
                    if(Convert.ToInt32(await lk.ExecuteScalarAsync(ct))<0)return Results.Conflict(new {error="Otro registro está en proceso. Reintente."});
                Entry? previous=null;var now=DateTime.UtcNow;var day=Day(now.AddHours(-6));
                if(op!="incluir"){
                    await using var read=new SqlCommand("SELECT "+Columns+" FROM dbo.POS365_CashOut WHERE Id=@id",db,tx);P(read,"@id",SqlDbType.UniqueIdentifier,req.Id);
                    await using var rd=await read.ExecuteReaderAsync(ct);if(await rd.ReadAsync(ct))previous=Read(rd);
                    if(previous is null||previous.Status!="active"||previous.Revision!=req.Revision)return Results.Conflict(new {error="La salida cambió o ya está anulada. Actualice las salidas antes de continuar."});
                    // An entry created by a CXP payment follows that payment (schema 21).
                    await using var linked=new SqlCommand("SELECT PaymentId FROM dbo.POS365_CxpPayment WHERE CashOutId=@id",db,tx);P(linked,"@id",SqlDbType.UniqueIdentifier,req.Id);
                    if(await linked.ExecuteScalarAsync(ct) is string cxpPayment)return Results.Conflict(new {error="Esta salida viene del abono CXP "+cxpPayment+". Modifíquela o anúlela desde CXP."});
                    // An entry of a purchase Contado follows that purchase (schema 36).
                    await using var purchase=new SqlCommand("SELECT ISNULL(r.[Sequence],p.Reference) FROM dbo.POS365_PurchaseCashOut l JOIN dbo.POS365_Purchase p ON p.PurchaseId=l.PurchaseId LEFT JOIN dbo.POS365_PurchaseRecord r ON r.PurchaseId=l.PurchaseId WHERE l.CashOutId=@id",db,tx);P(purchase,"@id",SqlDbType.UniqueIdentifier,req.Id);
                    if(await purchase.ExecuteScalarAsync(ct) is string fromPurchase)return Results.Conflict(new {error="Esta salida viene de la compra "+fromPurchase+". Modifíquela o anúlela desde Compras."});
                }
                Entry record;
                if(previous is null){
                    var year=day[..4];int number;
                    await using(var cmd=new SqlCommand("SELECT ISNULL(MAX(CONVERT(int,RIGHT([Sequence],7))),0)+1 FROM dbo.POS365_CashOut WHERE [Sequence] LIKE @year",db,tx)){
                        P(cmd,"@year",SqlDbType.VarChar,year+"-%",6);number=Convert.ToInt32(await cmd.ExecuteScalarAsync(ct));
                    }
                    if(number>9999999)return Results.Conflict(new {error="Consecutivos agotados para este año."});
                    record=new(Guid.NewGuid(),year+"-"+number.ToString("D7",CultureInfo.InvariantCulture),day,Day(payment),name,id,reference,rubro,type,comment,cents,"active",1,now,now,null,user,user,new());
                }else{
                    var history=new List<History>(previous.History){new(now,user,previous.ContactName,previous.Identification,previous.Reference,previous.Rubro,previous.ExitType,previous.Comment,previous.AmountCents,previous.PaymentDate,previous.Status)};
                    record=op=="anular"?previous with{Status="annulled",AnnulledAt=now,UpdatedAt=now,UpdatedBy=user,Revision=previous.Revision+1,History=history}:previous with{ContactName=name,Identification=id,Reference=reference,Rubro=rubro,ExitType=type,Comment=comment,PaymentDate=Day(payment),AmountCents=cents,UpdatedAt=now,UpdatedBy=user,Revision=previous.Revision+1,History=history};
                }
                string statement=previous is null?"INSERT dbo.POS365_CashOut("+Columns+") VALUES(@id,@sequence,@system,@payment,@name,@ident,@reference,@rubro,@type,@comment,@cents,@status,@revision,@created,@updated,@annulled,@creator,@user,@history)":"UPDATE dbo.POS365_CashOut SET PaymentDate=@payment,ContactName=@name,Identification=@ident,Reference=@reference,Rubro=@rubro,ExitType=@type,Comment=@comment,AmountCents=@cents,Status=@status,Revision=@revision,UpdatedAt=@updated,AnnulledAt=@annulled,UpdatedBy=@user,HistoryJson=@history WHERE Id=@id AND Revision=@old";
                await using var save=new SqlCommand(statement,db,tx);
                P(save,"@id",SqlDbType.UniqueIdentifier,record.Id);P(save,"@sequence",SqlDbType.VarChar,record.Sequence,12);P(save,"@system",SqlDbType.Date,DateTime.ParseExact(record.SystemDate,"yyyy-MM-dd",CultureInfo.InvariantCulture));P(save,"@payment",SqlDbType.Date,DateTime.ParseExact(record.PaymentDate,"yyyy-MM-dd",CultureInfo.InvariantCulture));
                P(save,"@name",SqlDbType.NVarChar,record.ContactName,500);P(save,"@ident",SqlDbType.NVarChar,record.Identification,200);P(save,"@reference",SqlDbType.NVarChar,record.Reference,200);P(save,"@rubro",SqlDbType.NVarChar,record.Rubro,100);P(save,"@type",SqlDbType.NVarChar,record.ExitType,200);P(save,"@comment",SqlDbType.NVarChar,record.Comment,4000);
                P(save,"@cents",SqlDbType.BigInt,record.AmountCents);P(save,"@status",SqlDbType.VarChar,record.Status,10);P(save,"@revision",SqlDbType.Int,record.Revision);P(save,"@created",SqlDbType.DateTime2,record.CreatedAt);P(save,"@updated",SqlDbType.DateTime2,record.UpdatedAt);P(save,"@annulled",SqlDbType.DateTime2,record.AnnulledAt);P(save,"@creator",SqlDbType.NVarChar,record.CreatedBy,256);P(save,"@user",SqlDbType.NVarChar,record.UpdatedBy,256);P(save,"@history",SqlDbType.NVarChar,JsonSerializer.Serialize(record.History,Json),-1);P(save,"@old",SqlDbType.Int,req.Revision);
                if(await save.ExecuteNonQueryAsync(ct)!=1)return Results.Conflict(new {error="No se registró el cambio."});
                // Envío por WhatsApp (schema 31): the copy is queued with the entry.
                await WhatsappApi.EnqueueCashOut(app.Logger,db,tx,record.Id,ct);
                await tx.CommitAsync(ct);return Results.Ok(record);
            }catch(SqlException ex){app.Logger.LogWarning("CashOut POST SQL {Number}",ex.Number);return Results.Json(new {error="No se confirmó el registro SQL. Actualice las salidas antes de reintentar."},statusCode:503);}
        });
    }
}
