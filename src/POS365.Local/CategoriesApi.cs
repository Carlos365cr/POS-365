using System.Data;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.Data.SqlClient;

// Categorías of the original screen in SQL Server (schema 14). Products store the category NAME in
// General categoria1..4 (POS365_ProductField and the GeneralJson copy), so a rename or a level change
// in area Artículos is applied to every product that uses it, in the same transaction, as the
// original's catalogProductChange() does. Deleting a category that products still use is refused.
internal static class CategoriesApi
{
    internal sealed record Category(Guid Id,string? Area,int Level,string? Code,string? Name,string? Description,
        string? Type,string? Cash,string? Card,string? Number,bool Menu,string? Photo,int Revision);
    internal sealed record SaveRequest(string? Operation,Guid Id,int Revision,Category? Category);
    const string Columns="CategoryId,Area,[Level],Code,Name,Description,[Type],Cash,Card,Number,Menu,Photo,Revision";
    const string Unassigned="Sin asignar";
    static readonly JsonSerializerOptions JsonText=new(){Encoder=JavaScriptEncoder.UnsafeRelaxedJsonEscaping};
    static Category Read(SqlDataReader r)=>new(r.GetGuid(0),r.GetString(1),r.GetByte(2),r.GetString(3),r.GetString(4),r.GetString(5),
        r.GetString(6),r.GetString(7),r.GetString(8),r.GetString(9),r.GetBoolean(10),r.IsDBNull(11)?null:r.GetString(11),r.GetInt32(12));
    static string T(string? s)=>s?.Trim()??"";
    // Same idea as the original normalizeCabysText: no accents, no case, single spaces.
    static string Norm(string s)
    {
        var d=s.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var b=new StringBuilder();
        foreach(var ch in d)if(CharUnicodeInfo.GetUnicodeCategory(ch)!=UnicodeCategory.NonSpacingMark)b.Append(char.IsWhiteSpace(ch)?' ':ch);
        return string.Join(' ',b.ToString().Split(' ',StringSplitOptions.RemoveEmptyEntries));
    }
    // The exact text the screen writes in GeneralJson for one category field: ["categoria2","NAME",
    static string Token(int level,string name)=>"[\"categoria"+level+"\","+JsonSerializer.Serialize(name,JsonText)+",";
    static SqlCommand Cmd(SqlConnection db,SqlTransaction? tx,string sql,params (string,object?)[] values)
    {
        var cmd=new SqlCommand(sql,db,tx){CommandTimeout=300};
        foreach(var (k,v) in values)cmd.Parameters.AddWithValue(k,v??DBNull.Value);
        return cmd;
    }
    static async Task<List<Category>> All(SqlConnection db,SqlTransaction? tx,CancellationToken ct)
    {
        var list=new List<Category>();
        await using var cmd=Cmd(db,tx,"SELECT "+Columns+" FROM dbo.POS365_Category ORDER BY Area,[Level],Name");
        await using var rd=await cmd.ExecuteReaderAsync(ct);
        while(await rd.ReadAsync(ct))list.Add(Read(rd));
        return list;
    }
    internal static void Map(WebApplication app,string cs)
    {
        var group=app.MapGroup("/api/categories").RequireAuthorization();
        group.MapGet("",async Task<IResult> (CancellationToken ct)=>{
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                var items=await All(db,null,ct);
                // Articles that use each Artículos category: "level|name" -> count, with the exact name, the
                // same comparison the exclusion check uses. Excluded articles have no fields left.
                var usage=new Dictionary<string,int>(StringComparer.Ordinal);
                await using(var cmd=Cmd(db,null,"""
                    SELECT RIGHT(FieldName,1),FieldValue COLLATE Latin1_General_BIN2,COUNT(DISTINCT ProductId)
                    FROM dbo.POS365_ProductField
                    WHERE Section=N'General' AND FieldName IN(N'categoria1',N'categoria2',N'categoria3',N'categoria4')
                      AND FieldValue NOT IN(N'',N'Sin asignar')
                    GROUP BY RIGHT(FieldName,1),FieldValue COLLATE Latin1_General_BIN2
                    """))
                await using(var rd=await cmd.ExecuteReaderAsync(ct))
                    while(await rd.ReadAsync(ct))usage[rd.GetString(0)+"|"+rd.GetString(1)]=rd.GetInt32(2);
                return Results.Ok(new {items,usage});
            }catch(SqlException ex){app.Logger.LogWarning("Categories GET SQL {Number}",ex.Number);return Results.Json(new {error="No se pudieron consultar las categorías. Inicialice el esquema 14."},statusCode:503);}
        });
        group.MapPost("/save",async Task<IResult> (SaveRequest req,HttpContext context,CancellationToken ct)=>{
            var op=T(req.Operation);
            if(op is not ("Inclusion" or "Modificacion" or "Exclusion"))return Results.BadRequest(new {error="Operación inválida."});
            Category? next=null;
            if(op!="Exclusion")
            {
                var c=req.Category;
                if(c is null||c.Id!=req.Id)return Results.BadRequest(new {error="Categoría inválida."});
                next=c with{Area=T(c.Area),Code=T(c.Code),Name=T(c.Name),Description=T(c.Description),Type=T(c.Type),
                    Cash=T(c.Cash).Length==0?"0":T(c.Cash),Card=T(c.Card).Length==0?"0":T(c.Card),Number=T(c.Number).Length==0?"0":T(c.Number)};
                if(next.Area is not ("Artículos" or "Contabilidad")||next.Level is <1 or >4)return Results.BadRequest(new {error="Área o nivel inválido."});
                if(next.Code!.Length is <1 or >50||next.Name!.Length is <1 or >200||Norm(next.Name)==Norm(Unassigned))
                    return Results.BadRequest(new {error="Ingrese un código y un nombre de categoría válidos."});
                if(next.Description!.Length>1000||next.Type!.Length>200||next.Cash!.Length>30||next.Card!.Length>30||next.Number!.Length>30)
                    return Results.BadRequest(new {error="Algún dato de la categoría es demasiado largo."});
                if(next.Photo is {Length:>3000000})return Results.BadRequest(new {error="La imagen de la categoría es demasiado grande."});
            }
            var user=context.User.Identity?.Name??"";
            try{
                await using var db=new SqlConnection(cs);await db.OpenAsync(ct);
                await using var tx=(SqlTransaction)await db.BeginTransactionAsync(IsolationLevel.Serializable,ct);
                var all=await All(db,tx,ct);
                var old=all.FirstOrDefault(c=>c.Id==req.Id);
                if(op=="Inclusion"&&old is not null)return Results.Conflict(new {error="La categoría ya existe. Actualice la pantalla."});
                if(op!="Inclusion"&&(old is null||old.Revision!=req.Revision))
                    return Results.Conflict(new {error="Otro usuario cambió o eliminó esta categoría. Actualice la pantalla."});
                if(next is not null&&all.Any(c=>c.Id!=next.Id&&c.Area==next.Area&&(Norm(c.Code!)==Norm(next.Code!)||(c.Level==next.Level&&Norm(c.Name!)==Norm(next.Name!)))))
                    return Results.Conflict(new {error="El código o el nombre ya existe en esta área y nivel."});
                var products=0;
                if(old is {Area:"Artículos"}&&(next is null||next.Name!=old.Name||next.Level!=old.Level))
                {
                    // Products classified with the old category (exact name, as the original compares).
                    // The temp table is created without parameters so it lives for the whole connection
                    // (a parameterized command runs inside sp_executesql and would drop it at the end).
                    await using(var create=Cmd(db,tx,"CREATE TABLE #used(ProductId uniqueidentifier PRIMARY KEY);"))
                        await create.ExecuteNonQueryAsync(ct);
                    await using(var mark=Cmd(db,tx,"""
                        INSERT #used SELECT DISTINCT ProductId FROM dbo.POS365_ProductField
                        WHERE Section=N'General' AND FieldName=@field AND FieldValue COLLATE Latin1_General_BIN2=@name;
                        SELECT COUNT(*) FROM #used;
                        """,("@field","categoria"+old.Level),("@name",old.Name)))
                        products=(int)(await mark.ExecuteScalarAsync(ct))!;
                    if(products>0&&next is null)
                        return Results.Conflict(new {error="No se puede excluir: "+(products==1?"1 artículo usa":products.ToString("N0",CultureInfo.GetCultureInfo("es-CR"))+" artículos usan")+" esta categoría. Cámbieles la categoría (por ejemplo en Propiedad artículo) y vuelva a intentarlo."});
                    if(products>0&&next!.Level!=old.Level)
                    {
                        await using var busy=Cmd(db,tx,"""
                            SELECT COUNT(*) FROM dbo.POS365_ProductField f JOIN #used u ON u.ProductId=f.ProductId
                            WHERE f.Section=N'General' AND f.FieldName=@dest AND LTRIM(RTRIM(f.FieldValue)) NOT IN(N'',N'Sin asignar')
                            """,("@dest","categoria"+next.Level));
                        if((int)(await busy.ExecuteScalarAsync(ct))!>0)
                            return Results.Conflict(new {error="Un artículo ya tiene otra categoría en el nivel de destino. Cambie primero su clasificación."});
                    }
                    if(products>0)
                    {
                        // Same change as catalogProductChange(): old level -> Sin asignar, destination level -> new name.
                        var sameLevel=next!.Level==old.Level;
                        await using var apply=Cmd(db,tx,sameLevel?"""
                            UPDATE f SET FieldValue=@new FROM dbo.POS365_ProductField f JOIN #used u ON u.ProductId=f.ProductId
                            WHERE f.Section=N'General' AND f.FieldName=@field AND f.FieldValue COLLATE Latin1_General_BIN2=@name;
                            UPDATE e SET GeneralJson=REPLACE(e.GeneralJson COLLATE Latin1_General_BIN2,@oldToken,@newToken),UpdatedAt=SYSUTCDATETIME()
                            FROM dbo.POS365_ProductExtended e JOIN #used u ON u.ProductId=e.ProductId;
                            UPDATE p SET Code=p.Code FROM dbo.POS365_Product p JOIN #used u ON u.ProductId=p.ProductId;
                            """:"""
                            UPDATE f SET FieldValue=N'Sin asignar' FROM dbo.POS365_ProductField f JOIN #used u ON u.ProductId=f.ProductId
                            WHERE f.Section=N'General' AND f.FieldName=@field AND f.FieldValue COLLATE Latin1_General_BIN2=@name;
                            UPDATE f SET FieldValue=@new FROM dbo.POS365_ProductField f JOIN #used u ON u.ProductId=f.ProductId
                            WHERE f.Section=N'General' AND f.FieldName=@dest;
                            UPDATE e SET GeneralJson=REPLACE(REPLACE(REPLACE(e.GeneralJson COLLATE Latin1_General_BIN2,@oldToken,@clearOld),@emptyDest,@newToken),@blankDest,@newToken),UpdatedAt=SYSUTCDATETIME()
                            FROM dbo.POS365_ProductExtended e JOIN #used u ON u.ProductId=e.ProductId;
                            UPDATE p SET Code=p.Code FROM dbo.POS365_Product p JOIN #used u ON u.ProductId=p.ProductId;
                            """,("@field","categoria"+old.Level),("@name",old.Name),("@new",next.Name),("@dest","categoria"+next.Level),
                            ("@oldToken",Token(old.Level,old.Name!)),("@newToken",Token(next.Level,next.Name!)),
                            ("@clearOld",Token(old.Level,Unassigned)),("@emptyDest",Token(next.Level,Unassigned)),("@blankDest",Token(next.Level,"")));
                        await apply.ExecuteNonQueryAsync(ct);
                    }
                }
                if(next is null)
                {
                    await using var del=Cmd(db,tx,"DELETE dbo.POS365_Category WHERE CategoryId=@id",("@id",req.Id));
                    await del.ExecuteNonQueryAsync(ct);
                }
                else
                {
                    await using var save=Cmd(db,tx,old is null?"""
                        INSERT dbo.POS365_Category(CategoryId,Area,[Level],Code,Name,Description,[Type],Cash,Card,Number,Menu,Photo,Revision,CreatedAt,UpdatedAt,CreatedBy,UpdatedBy)
                        VALUES(@id,@area,@level,@code,@name,@description,@type,@cash,@card,@number,@menu,@photo,1,SYSUTCDATETIME(),SYSUTCDATETIME(),@user,@user)
                        """:"""
                        UPDATE dbo.POS365_Category SET Area=@area,[Level]=@level,Code=@code,Name=@name,Description=@description,[Type]=@type,
                            Cash=@cash,Card=@card,Number=@number,Menu=@menu,Photo=@photo,Revision=Revision+1,UpdatedAt=SYSUTCDATETIME(),UpdatedBy=@user
                        WHERE CategoryId=@id
                        """,("@id",next.Id),("@area",next.Area),("@level",(byte)next.Level),("@code",next.Code),("@name",next.Name),
                        ("@description",next.Description),("@type",next.Type),("@cash",next.Cash),("@card",next.Card),("@number",next.Number),
                        ("@menu",next.Menu),("@photo",string.IsNullOrEmpty(next.Photo)?null:next.Photo),("@user",user));
                    save.Parameters["@photo"].SqlDbType=SqlDbType.NVarChar;save.Parameters["@photo"].Size=-1;
                    await save.ExecuteNonQueryAsync(ct);
                }
                var items=await All(db,tx,ct);
                await tx.CommitAsync(ct);
                return Results.Ok(new {category=next is null?null:items.First(c=>c.Id==next.Id),items,products});
            }catch(SqlException ex) when(ex.Number is 2601 or 2627 or 1205){
                return Results.Conflict(new {error="El código ya existe o hubo un conflicto simultáneo. Intente de nuevo."});
            }catch(SqlException ex){app.Logger.LogWarning("Categories save SQL {Number}",ex.Number);return Results.Json(new {error="No se guardó la categoría en SQL. Inicialice el esquema 14."},statusCode:503);}
        });
    }
}
