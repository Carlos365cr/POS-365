using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

// Aviso automatico de fin de Dinamicas in SQL Server (schema 30), a port of the original dynamic notice code.
// When an administrator turns it on, every scanner or scale promotion of the catalog that ends that day or later
// is scheduled for 1:00 p. m. (Costa Rica) of its last day. Whenever a screen polls its Avisos inbox, due
// schedules become one notice per day for every active cashier (non-administrator user); the notice shows as a
// receipt that can be printed and confirmed with Entendido. The catalog is rescheduled when it changes.
// GET /api/dynamic-notice-settings gives the switch; ?view=day-list&day= gives the products and the cashier
// confirmations of one expiration day. POST {enabled} turns it on or off (administrators only).
internal static partial class DynamicNoticesApi
{
    internal sealed record Body(bool? Enabled);
    static readonly TimeSpan CostaRica=TimeSpan.FromHours(-6);
    static readonly JsonSerializerOptions JsJson=new(){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    static readonly CultureInfo Es=CultureInfo.GetCultureInfo("es-CR");
    [GeneratedRegex(@"^\d{4}-\d{2}-\d{2}$")] private static partial Regex DayPattern();
    // The catalog check reads every product; screens poll often, so it runs at most every 10 seconds.
    static long lastCatalogCheck;

    static string Today(DateTime utc)=>new DateTimeOffset(DateTime.SpecifyKind(utc,DateTimeKind.Utc)).ToOffset(CostaRica).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
    static long Ms(DateTime utc)=>new DateTimeOffset(DateTime.SpecifyKind(utc,DateTimeKind.Utc)).ToUnixTimeMilliseconds();
    static Guid? Me(HttpContext context)=>Guid.TryParse(context.User.FindFirstValue(ClaimTypes.NameIdentifier),out var id)?id:null;
    internal static bool ValidDay(string? day)=>day is not null&&DayPattern().IsMatch(day)&&DateOnly.TryParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _);

    // Number() of the original for the text of a price field: blank is 0, otherwise a plain decimal number.
    static double JsNumber(string text)
    {
        var t=text.Trim();
        if(t.Length==0)return 0;
        if(t is "Infinity" or "+Infinity")return double.PositiveInfinity;
        if(t=="-Infinity")return double.NegativeInfinity;
        if(!Regex.IsMatch(t,@"^[+-]?(\d+\.?\d*|\.\d+)([eE][+-]?\d+)?$"))return double.NaN;
        return double.Parse(t,NumberStyles.Float,CultureInfo.InvariantCulture);
    }
    // Intl.NumberFormat('es-CR',{style:'currency'}) of the original: ₡ for colones, the ISO code otherwise,
    // a no-break space between thousands and a decimal comma (no decimals for yen).
    internal static string Money(double amount,string currency)
    {
        var code=currency switch{"Dólar"=>"USD","Euro"=>"EUR","Yen"=>"JPY",_=>"CRC"};
        int places=code=="JPY"?0:2;
        var value=Math.Round(decimal.Parse(amount.ToString("R",CultureInfo.InvariantCulture),NumberStyles.Float,CultureInfo.InvariantCulture),places,MidpointRounding.AwayFromZero);
        var sign=value<0?"-":"";
        var text=Math.Abs(value).ToString(places==0?"#,0":"#,0.00",CultureInfo.InvariantCulture).Replace(","," ").Replace('.',',');
        return sign+(code=="CRC"?"₡"+text:code+" "+text);
    }
    // toLocaleString('es-CR') of a discount: up to three decimals with a decimal comma.
    static string Percent(double value)=>Math.Round((decimal)value,3,MidpointRounding.AwayFromZero).ToString("0.###",CultureInfo.InvariantCulture).Replace('.',',');

    // Port of dynamicNoticeProducts: one entry per product with an active scanner or scale promotion whose
    // dates are valid and whose last day is on or after the day the notice was turned on.
    internal static JsonObject? Product(Guid id,string code,string barcode,string name,string? currency,string? pricesJson,string? otherJson,string since)
    {
        JsonArray fields;
        try{fields=JsonNode.Parse(pricesJson??"[]") as JsonArray??new JsonArray();}catch(JsonException){return null;}
        JsonObject settings=new();
        try{if(JsonNode.Parse(otherJson??"{}") is JsonObject other&&other["promotions"] is JsonObject p)settings=p;}catch(JsonException){}
        JsonArray? Field(string key){foreach(var f in fields)if(f is JsonArray row&&row.Count>0&&row[0] is JsonValue k&&k.TryGetValue<string>(out var s)&&s==key)return row;return null;}
        JsonNode? Raw(string key){var row=Field(key);return row is {Count:>1}?row[1]:null;}
        string Value(string key){var node=Raw(key);if(node is null)return "";if(node is JsonValue v&&v.TryGetValue<string>(out var s))return s;return node.ToJsonString();}
        bool IsTrue(JsonNode? n)=>n is JsonValue v&&v.GetValueKind()==JsonValueKind.True;
        string? type=IsTrue(settings["scaleEnabled"])?"scale":
            IsTrue(settings["scannerEnabled"])||(!settings.ContainsKey("scannerEnabled")&&Field("descScanner") is {Count:>2} d&&IsTrue(d[2]))?"scanner":null;
        if(type is null)return null;
        // The original only accepts dates written as text.
        bool IsText(string key)=>Raw(key) is JsonValue v&&v.GetValueKind()==JsonValueKind.String;
        var startKey=type=="scale"?"escalaInicio":"scannerInicio";var endKey=type=="scale"?"escalaFin":"scannerFin";
        string start=Value(startKey),day=Value(endKey);
        if(!IsText(endKey)||!IsText(startKey)||!ValidDay(day)||!ValidDay(start)||string.CompareOrdinal(start,day)>0||string.CompareOrdinal(day,since)<0)return null;
        string promotion;
        if(type=="scale")
        {
            double units=JsNumber(Value("escalaCantidad")),price=JsNumber(Value("escalaPrecio"));
            if(double.IsNaN(units)||double.IsInfinity(units)||units!=Math.Floor(units)||units<=0||Value("escalaPrecio")==""||!double.IsFinite(price)||price<0)return null;
            promotion=units.ToString("R",CultureInfo.InvariantCulture)+" unidades por "+Money(units*price,currency??"Colón");
        }
        else
        {
            double discount=JsNumber(Value("scannerDescuento"));
            if(Value("scannerDescuento")==""||!double.IsFinite(discount)||discount<0||discount>100)return null;
            promotion=Percent(discount)+"% de descuento";
        }
        var key=id.ToString();
        var due=new DateTimeOffset(DateTime.ParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture).AddHours(13),CostaRica).ToUnixTimeMilliseconds();
        return new JsonObject{["id"]=JsonSerializer.Serialize(new[]{key,type,day},JsJson),["day"]=day,["due"]=due,["barcode"]=barcode,["code"]=code,["name"]=name,["type"]=type,["promotion"]=promotion};
    }

    static async Task<(bool Enabled,string? Since,string? Revision)> Setting(SqlConnection db,SqlTransaction tx,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("SELECT Enabled,SinceDay,Revision FROM dbo.POS365_DynamicNoticeSetting WITH(UPDLOCK) WHERE Id=1",db,tx);
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        if(!await rd.ReadAsync(ct))return (false,null,null);
        return (rd.GetBoolean(0),rd.IsDBNull(1)?null:rd.GetDateTime(1).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),rd.IsDBNull(2)?null:rd.GetString(2));
    }

    // Port of deliverDynamicSchedules: due schedules become one notice per expiration day for every active
    // cashier. Without cashiers the schedules stay pending.
    static async Task Deliver(SqlConnection db,SqlTransaction tx,DateTime now,CancellationToken ct)
    {
        var due=new List<(string Id,string Day,DateTime Due,string Payload)>();
        await using(var cmd=new SqlCommand("SELECT ScheduleId,Day,Due,Payload FROM dbo.POS365_DynamicNoticeSchedule WHERE Delivered=0 AND Due<=@now ORDER BY Day,ScheduleId",db,tx))
        {
            cmd.Parameters.Add("@now",SqlDbType.DateTime2).Value=now;
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))due.Add((rd.GetString(0),rd.GetDateTime(1).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture),rd.GetDateTime(2),rd.GetString(3)));
        }
        if(due.Count==0)return;
        var recipients=new List<(Guid Id,string Name)>();
        await using(var cmd=new SqlCommand("SELECT UserId,CASE WHEN LTRIM(RTRIM(DisplayName))<>N'' THEN LTRIM(RTRIM(DisplayName)) ELSE Username END FROM dbo.POS365_User WHERE IsActive=1 AND IsDeleted=0 AND CashierBox IS NOT NULL AND PasswordHash IS NOT NULL",db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))recipients.Add((rd.GetGuid(0),rd.GetString(1)));
        if(recipients.Count==0)return;
        var recipientsKey=string.Join(",",recipients.Select(r=>r.Id.ToString()).Order(StringComparer.Ordinal));
        foreach(var group in due.GroupBy(r=>r.Day))
        {
            var rows=group.ToList();
            var ids=rows.Select(r=>r.Id).Order(StringComparer.Ordinal).ToArray();
            var noticeId="dynamics:"+Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(ids,JsJson))));
            var products=new JsonArray(rows.Select(r=>(JsonNode?)JsonNode.Parse(r.Payload)).ToArray());
            var company=products[0]?["company"] is JsonValue c&&c.TryGetValue<string>(out var name)&&name!=""?name:"POS 365";
            var message=new JsonObject{["kind"]="dynamic-expiry",["day"]=group.Key,["company"]=company,["products"]=products}.ToJsonString(JsJson);
            await using(var cmd=new SqlCommand("IF NOT EXISTS(SELECT 1 FROM dbo.POS365_DynamicNotice WHERE NoticeId=@id) INSERT dbo.POS365_DynamicNotice(NoticeId,Day,Message,RecipientsKey,CreatedAt) VALUES(@id,@day,@message,@key,@created)",db,tx))
            {
                cmd.Parameters.Add("@id",SqlDbType.VarChar,80).Value=noticeId;
                cmd.Parameters.Add("@day",SqlDbType.Date).Value=DateTime.ParseExact(group.Key,"yyyy-MM-dd",CultureInfo.InvariantCulture);
                cmd.Parameters.Add("@message",SqlDbType.NVarChar,-1).Value=message;
                cmd.Parameters.Add("@key",SqlDbType.NVarChar,-1).Value=recipientsKey;
                cmd.Parameters.Add("@created",SqlDbType.DateTime2).Value=rows[0].Due;
                await cmd.ExecuteNonQueryAsync(ct);
            }
            foreach(var r in recipients)
            {
                await using var cmd=new SqlCommand("IF NOT EXISTS(SELECT 1 FROM dbo.POS365_DynamicNoticeReceipt WHERE NoticeId=@id AND RecipientId=@user) INSERT dbo.POS365_DynamicNoticeReceipt(NoticeId,RecipientId,RecipientName) VALUES(@id,@user,@name)",db,tx);
                cmd.Parameters.Add("@id",SqlDbType.VarChar,80).Value=noticeId;
                cmd.Parameters.Add("@user",SqlDbType.UniqueIdentifier).Value=r.Id;
                cmd.Parameters.Add("@name",SqlDbType.NVarChar,150).Value=r.Name.Length>150?r.Name[..150]:r.Name;
                await cmd.ExecuteNonQueryAsync(ct);
            }
            foreach(var r in rows)
            {
                await using var cmd=new SqlCommand("UPDATE dbo.POS365_DynamicNoticeSchedule SET Delivered=1 WHERE ScheduleId=@id",db,tx);
                cmd.Parameters.Add("@id",SqlDbType.NVarChar,300).Value=r.Id;
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
    }

    // A short fingerprint of everything the schedule depends on: the products (any edit changes their
    // rowversion), their main currency and the company header.
    static async Task<string> Revision(SqlConnection db,SqlTransaction tx,CancellationToken ct)
    {
        await using var cmd=new SqlCommand("""
            SELECT CONCAT(COUNT_BIG(*),':',ISNULL(CHECKSUM_AGG(CHECKSUM(p.ProductId,p.Version,r.Currency)),0),':',
                (SELECT ISNULL(MAX(Revision),0) FROM dbo.POS365_AppState WHERE StateKey='companyHeader'))
            FROM dbo.POS365_Product p LEFT JOIN dbo.POS365_ProductPrice r ON r.ProductId=p.ProductId AND r.ListNumber=0
            """,db,tx);
        return (string)(await cmd.ExecuteScalarAsync(ct))!;
    }

    // Port of processDynamicNoticesUnlocked: deliver what is due, and when the catalog changed, replace the
    // future schedules with the current promotions and deliver again.
    static async Task ProcessLocked(SqlConnection db,SqlTransaction tx,bool force,CancellationToken ct)
    {
        var setting=await Setting(db,tx,ct);
        if(!setting.Enabled)return;
        var now=DateTime.UtcNow;
        await Deliver(db,tx,now,ct);
        var tick=Environment.TickCount64;
        if(!force&&tick-Interlocked.Read(ref lastCatalogCheck)<10_000)return;
        Interlocked.Exchange(ref lastCatalogCheck,tick);
        var revision=await Revision(db,tx,ct);
        if(revision==setting.Revision)return;
        var since=setting.Since??Today(now);
        var company=await ClosingsApi.Company(db,tx,ct);
        if(company=="")company="POS 365";
        var products=new List<JsonObject>();
        await using(var cmd=new SqlCommand("""
            SELECT p.ProductId,p.Code,p.Barcode,p.Name,r.Currency,e.PricesJson,e.OtherJson
            FROM dbo.POS365_Product p JOIN dbo.POS365_ProductExtended e ON e.ProductId=p.ProductId
            LEFT JOIN dbo.POS365_ProductPrice r ON r.ProductId=p.ProductId AND r.ListNumber=0
            WHERE e.PricesJson LIKE N'%Fin"%'
            """,db,tx))
        await using(var rd=await cmd.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))
                if(Product(rd.GetGuid(0),rd.GetString(1),rd.GetString(2),rd.GetString(3),rd.IsDBNull(4)?null:rd.GetString(4),rd.IsDBNull(5)?null:rd.GetString(5),rd.IsDBNull(6)?null:rd.GetString(6),since) is JsonObject p)
                {p["company"]=company;products.Add(p);}
        await using(var cmd=new SqlCommand("DELETE dbo.POS365_DynamicNoticeSchedule WHERE Delivered=0 AND Due>@now",db,tx))
        {
            cmd.Parameters.Add("@now",SqlDbType.DateTime2).Value=now;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        foreach(var p in products)
        {
            await using var cmd=new SqlCommand("""
                IF EXISTS(SELECT 1 FROM dbo.POS365_DynamicNoticeSchedule WHERE ScheduleId=@id)
                 UPDATE dbo.POS365_DynamicNoticeSchedule SET Payload=@payload WHERE ScheduleId=@id AND Delivered=0;
                ELSE
                 INSERT dbo.POS365_DynamicNoticeSchedule(ScheduleId,Day,Due,Payload,Delivered) VALUES(@id,@day,@due,@payload,0);
                """,db,tx);
            cmd.Parameters.Add("@id",SqlDbType.NVarChar,300).Value=(string)p["id"]!;
            cmd.Parameters.Add("@day",SqlDbType.Date).Value=DateTime.ParseExact((string)p["day"]!,"yyyy-MM-dd",CultureInfo.InvariantCulture);
            cmd.Parameters.Add("@due",SqlDbType.DateTime2).Value=DateTimeOffset.FromUnixTimeMilliseconds((long)p["due"]!).UtcDateTime;
            cmd.Parameters.Add("@payload",SqlDbType.NVarChar,-1).Value=p.ToJsonString(JsJson);
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await using(var cmd=new SqlCommand("UPDATE dbo.POS365_DynamicNoticeSetting SET Revision=@revision WHERE Id=1 AND Enabled=1",db,tx))
        {
            cmd.Parameters.Add("@revision",SqlDbType.NVarChar,200).Value=revision;
            await cmd.ExecuteNonQueryAsync(ct);
        }
        await Deliver(db,tx,now,ct);
    }

    static async Task<bool> Lock(SqlConnection db,SqlTransaction tx,int timeout,CancellationToken ct)
    {
        await using var lk=new SqlCommand("DECLARE @r int; EXEC @r=sys.sp_getapplock @Resource=N'POS365.DynamicNotices',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=@t; SELECT @r;",db,tx);
        lk.Parameters.Add("@t",SqlDbType.Int).Value=timeout;
        return Convert.ToInt32(await lk.ExecuteScalarAsync(ct))>=0;
    }

    // Called before every inbox read. If another screen is already processing, this one skips it.
    internal static async Task Process(SqlConnection db,CancellationToken ct)
    {
        await using var tx=(SqlTransaction)await db.BeginTransactionAsync(ct);
        if(!await Lock(db,tx,0,ct)){await tx.RollbackAsync(ct);return;}
        await ProcessLocked(db,tx,false,ct);
        await tx.CommitAsync(ct);
    }

    static IResult Unavailable(WebApplication app,string where,SqlException ex)
    {
        app.Logger.LogWarning("DynamicNotices {Where} SQL {Number}",where,ex.Number);
        return Results.Json(new {error="No se confirmó el aviso de dinámicas en SQL. Puede reintentar. Inicialice el esquema 30."},statusCode:503);
    }

    // Port of dynamicNoticeDayList: all the products notified for one expiration day and, per cashier, how many
    // of those notices were confirmed. An administrator sees every cashier; a cashier sees only their own.
    static async Task<IResult> DayList(SqlConnection db,string day,Guid me,bool admin,CancellationToken ct)
    {
        var scope=admin?"":" AND EXISTS(SELECT 1 FROM dbo.POS365_DynamicNoticeReceipt m WHERE m.NoticeId=n.NoticeId AND m.RecipientId=@me)";
        var date=DateTime.ParseExact(day,"yyyy-MM-dd",CultureInfo.InvariantCulture);
        var products=new Dictionary<string,JsonObject>();var company="POS 365";int count=0;
        await using(var cmd=new SqlCommand("SELECT n.NoticeId,n.Message FROM dbo.POS365_DynamicNotice n WHERE n.Day=@day"+scope+" ORDER BY n.CreatedAt DESC,n.NoticeId",db))
        {
            cmd.Parameters.Add("@day",SqlDbType.Date).Value=date;
            cmd.Parameters.Add("@me",SqlDbType.UniqueIdentifier).Value=me;
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
            {
                count++;
                if(JsonNode.Parse(rd.GetString(1)) is not JsonObject data)continue;
                if(products.Count==0&&data["company"] is JsonValue c&&c.TryGetValue<string>(out var name)&&name!="")company=name;
                if(data["products"] is JsonArray list)
                    foreach(var item in list)
                        if(item is JsonObject p&&(p["id"]?.ToString() is {Length:>0} key)&&!products.ContainsKey(key))products[key]=(JsonObject)p.DeepClone();
            }
        }
        var recipients=new Dictionary<Guid,(string Name,int Total,int Confirmed,long? AckAt)>();
        await using(var cmd=new SqlCommand("SELECT r.RecipientId,r.RecipientName,r.AckAt FROM dbo.POS365_DynamicNotice n JOIN dbo.POS365_DynamicNoticeReceipt r ON r.NoticeId=n.NoticeId WHERE n.Day=@day"+(admin?"":" AND r.RecipientId=@me"),db))
        {
            cmd.Parameters.Add("@day",SqlDbType.Date).Value=date;
            cmd.Parameters.Add("@me",SqlDbType.UniqueIdentifier).Value=me;
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
            {
                var id=rd.GetGuid(0);
                var entry=recipients.TryGetValue(id,out var e)?e:(Name:rd.GetString(1),Total:0,Confirmed:0,AckAt:(long?)null);
                entry.Total++;
                if(!rd.IsDBNull(2)){entry.Confirmed++;var ack=Ms(rd.GetDateTime(2));entry.AckAt=Math.Max(entry.AckAt??0,ack);}
                recipients[id]=entry;
            }
        }
        var compare=Es.CompareInfo;
        var sortedProducts=products.Values.OrderBy(p=>p["name"]?.ToString()??"",Comparer<string>.Create((a,b)=>compare.Compare(a,b))).ToArray();
        return Results.Ok(new JsonObject{
            ["day"]=day,
            ["model"]=new JsonObject{["kind"]="dynamic-expiry",["day"]=day,["company"]=company,["products"]=new JsonArray(sortedProducts.Select(p=>(JsonNode?)p).ToArray())},
            ["noticeCount"]=count,
            ["recipients"]=new JsonArray(recipients.OrderBy(r=>r.Value.Name,Comparer<string>.Create((a,b)=>compare.Compare(a,b))).Select(r=>(JsonNode?)new JsonObject{
                ["recipient"]=r.Key.ToString(),["name"]=r.Value.Name,["total"]=r.Value.Total,["confirmed"]=r.Value.Confirmed,
                ["state"]=r.Value.Confirmed==r.Value.Total?"Entendido":"Pendiente",
                ["ackAt"]=r.Value.Confirmed==r.Value.Total&&r.Value.AckAt is long at?at:null}).ToArray())});
    }

    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/dynamic-notice-settings").RequireAuthorization();
        group.MapGet("",async Task<IResult> (HttpContext context,string? view,string? day,CancellationToken ct)=>{
            if(Me(context) is not Guid me)return Results.Forbid();
            var admin=context.User.IsInRole("Admin");
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                if(view=="day-list")
                {
                    var selected=string.IsNullOrEmpty(day)?Today(DateTime.UtcNow):day;
                    if(!ValidDay(selected))return Results.BadRequest(new {error="Seleccione una fecha de vencimiento válida."});
                    return await DayList(db,selected,me,admin,ct);
                }
                await using var cmd=new SqlCommand("SELECT Enabled FROM dbo.POS365_DynamicNoticeSetting WHERE Id=1",db);
                return Results.Ok(new {enabled=await cmd.ExecuteScalarAsync(ct) is true,mayConfigure=admin});
            }catch(SqlException ex){return Unavailable(app,"get",ex);}
        });
        group.MapPost("",async Task<IResult> (Body body,HttpContext context,CancellationToken ct)=>{
            if(!context.User.IsInRole("Admin"))return Results.Json(new {error="Solo un administrador puede cambiar este aviso."},statusCode:403);
            if(body.Enabled is not bool enabled)return Results.BadRequest(new {error="Estado inválido."});
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(ct);
                if(!await Lock(db,tx,10000,ct))return Results.Conflict(new {error="Otro usuario está actualizando los avisos. Reintente."});
                var previous=await Setting(db,tx,ct);
                if(previous.Enabled!=enabled)
                {
                    // Turning it on or off drops the pending schedules; turning it on starts from today.
                    await using var cmd=new SqlCommand("""
                        DELETE dbo.POS365_DynamicNoticeSchedule WHERE Delivered=0;
                        UPDATE dbo.POS365_DynamicNoticeSetting SET Enabled=@enabled,SinceDay=@since,Revision=NULL,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user WHERE Id=1;
                        """,db,tx);
                    cmd.Parameters.Add("@enabled",SqlDbType.Bit).Value=enabled;
                    cmd.Parameters.Add("@since",SqlDbType.Date).Value=DateTime.ParseExact(Today(DateTime.UtcNow),"yyyy-MM-dd",CultureInfo.InvariantCulture);
                    cmd.Parameters.Add("@user",SqlDbType.NVarChar,256).Value=context.User.Identity?.Name??"";
                    await cmd.ExecuteNonQueryAsync(ct);
                }
                if(enabled)await ProcessLocked(db,tx,true,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {enabled,mayConfigure=true});
            }catch(SqlException ex){return Unavailable(app,"post",ex);}
        });
    }
}
