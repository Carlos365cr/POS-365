using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

// Compras 1.97 → XML loaded on the screen. The amounts come from the original XML the screen sends (not from the
// numbers typed in the browser): every XML line must be in the purchase once, with its article in SQL. A line kept
// as in the XML takes its exact amounts; a line whose quantity, cost or discounts were changed is recalculated the
// way 1.97 does (lines with several taxes cannot change). The XML is kept in Cargas XML as registered, so the same
// electronic key cannot be entered twice.
internal static partial class PurchaseOriginalApi
{
    // Moved: taxes of the line that are not IVA and that the issuer does not assume (selective consumption tax 02, for
    // example). They are part of Oc and not of Tax; Total is still the XML line total.
    sealed record XmlRow(decimal Qty,decimal Cost,decimal Gross,decimal Discount,decimal Net,decimal TaxBase,decimal Rate,int Taxes,decimal Tax,decimal Total,decimal Oc,decimal Moved=0);
    static XElement? XChild(XElement? x,string name)=>x?.Elements().FirstOrDefault(e=>e.Name.LocalName==name);
    static IEnumerable<XElement> XAll(XElement? x,string name)=>x?.Elements().Where(e=>e.Name.LocalName==name)??[];
    static string XText(XElement? x,string name)=>XChild(x,name)?.Value.Trim()??"";
    static decimal XNum(string s,string what)=>decimal.TryParse(s,NumberStyles.AllowDecimalPoint|NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out var v)&&Math.Abs(v)<100_000_000_000_000m?v:throw new ArgumentException("El XML tiene un monto inválido en "+what+".");
    static decimal XOpt(string s,string what)=>s.Length==0?0:XNum(s,what);
    static decimal R5(decimal x)=>Math.Round(x,5,MidpointRounding.AwayFromZero);
    static long C(decimal x)=>(long)Math.Round(x*100m,MidpointRounding.AwayFromZero);

    static void SetGeneral(JsonArray fields,string name,string value)
    {
        foreach(var f in fields)if(f is JsonArray e&&e.Count>=2&&Str(e[0])==name){e[1]=value;return;}
        fields.Add(new JsonArray(name,value,null));
    }
    static async Task<bool> CodeUsed(SqlConnection db,SqlTransaction tx,string code,CancellationToken ct)
    {
        await using var cmd=Cmd(db,tx,"SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.POS365_Product WITH(UPDLOCK,HOLDLOCK) WHERE Code=@c OR Barcode=@c) OR EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier WITH(UPDLOCK,HOLDLOCK) WHERE Identifier=@c) THEN 1 ELSE 0 END",("@c",code));
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct))==1;
    }
    // The articles the screen offered to create for XML lines without one ("¿Desea crear este producto nuevo?"),
    // saved in SQL as the Artículos screen does, with the next numeric code, this supplier and its supplier code.
    // Supplier name without accents, punctuation or S.A./S.R.L./Ltda. (the same rule as the Compras screen).
    static string NameKey(string value)
    {
        var plain=new string(value.Normalize(System.Text.NormalizationForm.FormD).Where(ch=>CharUnicodeInfo.GetUnicodeCategory(ch)!=UnicodeCategory.NonSpacingMark).ToArray());
        var t=" "+Regex.Replace(plain.ToLowerInvariant(),"[^a-z0-9]+"," ").Trim()+" ";
        string prev;
        do{prev=t;t=Regex.Replace(t," (s a|sa|s r l|srl|ltda|limitada|sociedad anonima|de r l|inc) $"," ");}while(t!=prev);
        return t.Trim();
    }
    static async Task<Dictionary<string,(Guid Id,string Code)>> NewArticles(SqlConnection db,SqlTransaction tx,JsonObject record,string supplierId,List<XmlRow> rows,CancellationToken ct)
    {
        var created=new Dictionary<string,(Guid Id,string Code)>();
        var list=record["sqlNewArticles"] as JsonArray;record.Remove("sqlNewArticles");
        if(list is null||list.Count==0)return created;
        if(list.Count>1000)throw new ArgumentException("Demasiados artículos nuevos en el XML.");
        var lines=(record["lines"] as JsonArray)?.OfType<JsonObject>().ToList()??[];
        // The articles go to the supplier of the old list when its name is the same (e.g. "DISAL S.A." for the contact
        // "DISAL"), so they sit with that supplier's other articles; otherwise to the supplier of the purchase.
        var articleSupplier=supplierId;
        var supplierName=NameKey(Str((record["supplier"] as JsonObject)?["name"]));
        if(supplierName.Length>0)
        {
            var same=new List<string>();
            await using(var find=Cmd(db,tx,"SELECT SupplierId,SupplierName FROM dbo.POS365_PurchaseSupplier WHERE SupplierId LIKE N'CSV-%'"))
            await using(var rd=await find.ExecuteReaderAsync(ct))
                while(await rd.ReadAsync(ct))if(NameKey(rd.GetString(1))==supplierName)same.Add(rd.GetString(0));
            if(same.Count==1)articleSupplier=same[0];
        }
        var usedBarcodes=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Código de proveedor: each article of this supplier keeps its own. One read of the supplier's codes replaces a
        // check per article (half a second each, 24 s for 47 new articles); the new articles of this XML count too.
        var supplierCodes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        await using(var read=Cmd(db,tx,"""
            SELECT LTRIM(RTRIM(r.FieldValue)),p.Code,p.Name
            FROM dbo.POS365_ProductField r WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.POS365_ProductField s WITH (UPDLOCK,HOLDLOCK) ON s.ProductId=r.ProductId
                AND s.Section=N'General' AND s.FieldName=N'proveedor' AND LTRIM(RTRIM(s.FieldValue))=@supplier
            JOIN dbo.POS365_Product p ON p.ProductId=r.ProductId
            WHERE r.Section=N'General' AND r.FieldName=N'referencia' AND LTRIM(RTRIM(r.FieldValue))<>N''
            ORDER BY p.Code
            """,("@supplier",articleSupplier)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
            while(await rd.ReadAsync(ct))supplierCodes.TryAdd(rd.GetString(0),rd.GetString(1).Length>0?rd.GetString(1)+" · "+rd.GetString(2):rd.GetString(2));
        foreach(var node in list)
        {
            if(node is not JsonObject a||Str(a["id"]) is not {Length:>4 and <=200} key||!key.StartsWith("xml-")||created.ContainsKey(key)
               ||a["general"] is not JsonArray general||a["costs"] is not JsonArray costs||a["prices"] is not JsonArray prices)
                throw new ArgumentException("Un artículo nuevo del XML no es válido. Vuelva a cargar el XML.");
            var used=lines.FirstOrDefault(l=>Str(l["xmlProductId"])==key);
            if(used is null)continue;
            var row=int.TryParse(Str((used["xmlSource"] as JsonObject)?["number"]),out var n)&&n>=1&&n<=rows.Count?rows[n-1]:throw new ArgumentException("Un artículo nuevo no corresponde a una línea del XML.");
            general=(JsonArray)general.DeepClone();
            string Field(string name)=>general.OfType<JsonArray>().Where(f=>f.Count>=2&&Str(f[0])==name).Select(f=>Str(f[1]).Trim()).FirstOrDefault()??"";
            var name=Str(a["name"]).Trim();var cabys=Str(a["cabys"]).Trim();var browserCode=Field("codigo");
            var reference=Field("referencia");
            if(name.Length is 0 or >250||!Regex.IsMatch(cabys,@"^\d{13}$")||reference.Length==0)throw new ArgumentException("El artículo nuevo "+name+" necesita nombre, CABYS y código de proveedor.");
            // Código de barras typed on the Compras line (optional): it must not belong to another article.
            var barcode=Str(a["barcode"]).Trim();
            if(barcode.Length>100)throw new ArgumentException("El código de barras de "+name+" es demasiado largo.");
            // An XML code that is a bar code (UPC-A, EAN-13, DUN-14/ITF-14) is not kept as Código proveedor: it is the
            // article's Código de barras when none was typed, otherwise one of its Otros códigos.
            string? extraBarcode=null;
            if(CatalogApi.IsBarcode(reference))
            {
                SetGeneral(general,"referencia","");
                if(barcode.Length==0)barcode=reference;else if(!barcode.Equals(reference,StringComparison.OrdinalIgnoreCase))extraBarcode=reference;
                reference="";
            }
            else if(supplierCodes.TryGetValue(reference,out var owner))
                throw new ArgumentException("Producto repetido: este proveedor ya utiliza el código "+reference+" en el artículo "+owner+".");
            foreach(var taken in new[]{barcode,extraBarcode??""})
                if(taken.Length>0&&(usedBarcodes.Contains(taken)||await CodeUsed(db,tx,taken,ct)))
                    throw new ArgumentException("El código de barras "+taken+" de "+name+" ya está en otro artículo.");
            if(barcode.Length>0)usedBarcodes.Add(barcode);
            if(extraBarcode is not null)usedBarcodes.Add(extraBarcode);
            // Schema 56: the system never invents a Código interno. The article is saved without it, with the code of
            // the XML as its Código proveedor; the person assigns the internal code later in Artículos.
            const string code="";
            SetGeneral(general,"codigo",code);SetGeneral(general,"barras",barcode);SetGeneral(general,"nombre",name);SetGeneral(general,"cabys",cabys);SetGeneral(general,"proveedor",articleSupplier);
            // The other commercial codes of the XML line go as extra codes, unless another article already has them.
            var codes=new List<string>();
            if(barcode.Length>0)codes.Add(barcode);
            if(extraBarcode is not null)codes.Add(extraBarcode);
            foreach(var c in (a["codes"] as JsonArray)?.Select(Str)??[])
                if(c.Trim() is {Length:>0 and <=100} extra&&extra!=browserCode&&!codes.Contains(extra,StringComparer.OrdinalIgnoreCase)&&!await CodeUsed(db,tx,extra,ct))codes.Add(extra);
            var id=Guid.NewGuid();
            static System.Text.Json.JsonElement El(JsonNode node)=>System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(node.ToJsonString());
            var other=new JsonObject{["promotions"]=a["promotions"]?.DeepClone()??new JsonObject{["scannerEnabled"]=false,["scaleEnabled"]=false},["origin"]="xml"};
            await CatalogApi.SaveNative(db,tx,new(new CatalogProduct(id,code,barcode,name,cabys,true,codes.ToArray(),[new CatalogPrice(0,null,"Colón")],null,null),
                El(general),El(costs),El(prices),El(other),row.Rate),checkSupplierCode:false);
            if(reference.Length>0)supplierCodes.TryAdd(reference,name);
            created[key]=(id,code);
        }
        return created;
    }

    // A General field of an article (Proveedor, Código proveedor), kept the same way as Artículos: in GeneralJson and in
    // its POS365_ProductField row.
    static async Task SetProductGeneral(SqlConnection db,SqlTransaction tx,Guid id,string field,string value,CancellationToken ct)
    {
        await using(var init=Cmd(db,tx,"IF NOT EXISTS(SELECT 1 FROM dbo.POS365_ProductExtended WHERE ProductId=@id) INSERT dbo.POS365_ProductExtended(ProductId,GeneralJson,CostsJson,PricesJson,OtherJson) VALUES(@id,N'[]',N'[]',N'[]',N'{}')",("@id",id)))
            await init.ExecuteNonQueryAsync(ct);
        string raw;
        await using(var read=Cmd(db,tx,"SELECT GeneralJson FROM dbo.POS365_ProductExtended WITH(UPDLOCK) WHERE ProductId=@id",("@id",id)))raw=(string)(await read.ExecuteScalarAsync(ct))!;
        JsonArray array;
        try{array=JsonNode.Parse(raw) as JsonArray??[];}catch(System.Text.Json.JsonException){array=[];}
        var index=-1;
        for(var i=0;i<array.Count;i++)if(array[i] is JsonArray a&&a.Count>=2&&Str(a[0])==field){a[1]=value;index=i;break;}
        if(index<0){array.Add(new JsonArray(field,value,null));index=array.Count-1;}
        await using var save=Cmd(db,tx,"""
            UPDATE dbo.POS365_ProductExtended SET GeneralJson=@json,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id;
            UPDATE dbo.POS365_ProductField SET FieldValue=@value,IsChecked=NULL WHERE ProductId=@id AND Section=N'General' AND FieldName=@field;
            IF @@ROWCOUNT=0
            BEGIN
                DECLARE @at int=(SELECT ISNULL(MAX(FieldIndex)+1,0) FROM dbo.POS365_ProductField WHERE ProductId=@id AND Section=N'General');
                IF @at<@index AND NOT EXISTS(SELECT 1 FROM dbo.POS365_ProductField WHERE ProductId=@id AND Section=N'General' AND FieldIndex=@index)SET @at=@index;
                INSERT dbo.POS365_ProductField(ProductId,Section,FieldIndex,FieldName,FieldValue,IsChecked) VALUES(@id,N'General',@at,@field,@value,NULL);
            END
            UPDATE dbo.POS365_Product SET UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id;
            """,("@json",array.ToJsonString()),("@id",id),("@value",value),("@field",field),("@index",index));
        await save.ExecuteNonQueryAsync(ct);
    }
    // Compras "Buscar coincidencia": an XML line linked by hand to an article that already exists in SQL. The XML code
    // stays with that article (KeepCode), so the next purchase of this supplier finds it by itself. A code that already
    // belongs to another article is not moved: the purchase is saved anyway and the screen says which code was not kept.
    static async Task CodeLinks(SqlConnection db,SqlTransaction tx,JsonObject record,string supplierId,CancellationToken ct)
    {
        var list=record["sqlCodeLinks"] as JsonArray;record.Remove("sqlCodeLinks");record.Remove("codeLinks");
        if(list is null||list.Count==0)return;
        if(list.Count>1000)throw new ArgumentException("Demasiadas coincidencias elegidas en el XML.");
        var lines=(record["lines"] as JsonArray)?.OfType<JsonObject>().ToList()??[];
        var result=new JsonArray();var done=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var node in list)
        {
            if(node is not JsonObject link||!Guid.TryParse(Str(link["product"]),out var product)||Str(link["code"]).Trim() is not {Length:>0 and <=100} code)
                throw new ArgumentException("Una coincidencia elegida no es válida. Vuelva a cargar el XML.");
            // Only a code of a line of this XML that is in the purchase with that article.
            if(!lines.Any(l=>Guid.TryParse(Str(l["xmlProductId"]) is {Length:>0} x?x:Str(l["lotProductKey"]),out var g)&&g==product&&Str((l["xmlSource"] as JsonObject)?["providerCode"]).Trim()==code))
                throw new ArgumentException("La coincidencia elegida para el código "+code+" no corresponde a una línea del XML. Vuelva a cargar el XML.");
            if(!done.Add(product+"|"+code))continue;
            if(await KeepCode(db,tx,product,code,supplierId,true,ct) is {} note)result.Add(note);
        }
        record["codeLinks"]=result;
    }

    // The code of every line of a purchase (Inclusión or Modificación, typed, from Excel or from XML) stays with its
    // article so the supplier's code finds it next time: the code typed in Código (any code of the article selects it)
    // or the code of the XML line. Lines already handled by "Buscar coincidencia" and the articles created by this XML
    // are left out. Only what was saved is listed for the screen.
    static async Task LineCodes(SqlConnection db,SqlTransaction tx,JsonObject record,string supplierId,bool xmlPurchase,CancellationToken ct)
    {
        var lines=(record["lines"] as JsonArray)?.OfType<JsonObject>().ToList()??[];
        var result=record["codeLinks"] as JsonArray??new JsonArray();
        var done=new HashSet<string>(result.OfType<JsonObject>().Select(n=>Str(n["product"])+"|"+Str(n["code"])),StringComparer.OrdinalIgnoreCase);
        var added=false;
        foreach(var l in lines)
        {
            if(!Guid.TryParse(Str(l["lotProductKey"]),out var product)||Str(l["xmlProductId"]).StartsWith("xml-",StringComparison.Ordinal))continue;
            // The XML code counts as such only in a purchase entered from its XML; anything else must already be a code of
            // the article (that is how the screen found it).
            var fromXml=xmlPurchase&&l["xmlSource"] is JsonObject;
            var code=(fromXml?Str((l["xmlSource"] as JsonObject)?["providerCode"]):Str(l["enteredCode"])).Trim();
            if(code.Length is 0 or >100||!done.Add(product+"|"+code))continue;
            if(!fromXml)
            {
                await using var own=Cmd(db,tx,"""
                    SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.POS365_Product WHERE ProductId=@id AND (Code=@c OR Barcode=@c))
                      OR EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier WHERE ProductId=@id AND Identifier=@c)
                      OR EXISTS(SELECT 1 FROM dbo.POS365_ProductField WHERE ProductId=@id AND Section=N'General' AND FieldName=N'referencia' AND LTRIM(RTRIM(FieldValue))=@c)
                    THEN 1 ELSE 0 END
                    """,("@id",product),("@c",code));
                if(Convert.ToInt32(await own.ExecuteScalarAsync(ct))!=1)continue;
            }
            if(await KeepCode(db,tx,product,code,supplierId,fromXml,ct) is {} note&&Str(note["savedAs"]) is not ("kept" or "skipped"))
            {result.Add(note);added=true;}
        }
        if(added||result.Count>0)record["codeLinks"]=result;
    }

    // Where the code of a purchase line is kept in its article (rules of 2026-12-06):
    // · already this supplier's Código proveedor → nothing changes;
    // · a bar code (UPC-A, EAN-13, DUN-14/ITF-14) never goes to Código proveedor: from an XML it becomes the article's
    //   Código de barras when it has none, otherwise one of its Otros códigos;
    // · otherwise, when the article has no Código proveedor (and no other supplier), it becomes its Código proveedor
    //   with this supplier, unless this supplier already uses it on another article; this holds for its own Código
    //   interno too (the user's decision);
    // · otherwise, its own Código interno or Código de barras stays as it is;
    // · otherwise, a code from an XML goes to Otros códigos (one article per code in all the system). A typed code is
    //   already one of the article's codes, so it stays where it is.
    static async Task<JsonObject?> KeepCode(SqlConnection db,SqlTransaction tx,Guid product,string code,string supplierId,bool fromXml,CancellationToken ct)
    {
        string articleCode,articleBarcode,articleName,reference,supplier;
        await using(var read=Cmd(db,tx,"""
            SELECT p.Code,ISNULL(p.Barcode,N''),p.Name,
                ISNULL((SELECT TOP(1) LTRIM(RTRIM(FieldValue)) FROM dbo.POS365_ProductField WHERE ProductId=p.ProductId AND Section=N'General' AND FieldName=N'referencia'),N''),
                ISNULL((SELECT TOP(1) LTRIM(RTRIM(FieldValue)) FROM dbo.POS365_ProductField WHERE ProductId=p.ProductId AND Section=N'General' AND FieldName=N'proveedor'),N'')
            FROM dbo.POS365_Product p WITH(UPDLOCK,HOLDLOCK) WHERE p.ProductId=@id AND p.DeletedAt IS NULL
            """,("@id",product)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
        {
            if(!await rd.ReadAsync(ct))throw new ArgumentException("El artículo del código "+code+" ya no existe en SQL.");
            articleCode=rd.GetString(0);articleBarcode=rd.GetString(1);articleName=rd.GetString(2);reference=rd.GetString(3);supplier=rd.GetString(4);
        }
        var article=articleCode.Length>0?articleCode+" · "+articleName:articleName;
        JsonObject Note(string savedAs,string text)=>new(){["code"]=code,["product"]=product.ToString(),["article"]=article,["savedAs"]=savedAs,["text"]=text};
        if(reference.Equals(code,StringComparison.OrdinalIgnoreCase)&&supplier==supplierId)return Note("kept","ya era su código proveedor");
        if(CatalogApi.IsBarcode(code))
        {
            if(fromXml&&articleBarcode.Length==0)
            {
                bool other;
                await using(var find=Cmd(db,tx,"""
                    SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier WITH(UPDLOCK,HOLDLOCK) WHERE Identifier=@c AND ProductId<>@id)
                      OR EXISTS(SELECT 1 FROM dbo.POS365_Product WITH(UPDLOCK,HOLDLOCK) WHERE (Code=@c OR Barcode=@c) AND ProductId<>@id AND DeletedAt IS NULL) THEN 1 ELSE 0 END
                    """,("@c",code),("@id",product)))
                    other=Convert.ToInt32(await find.ExecuteScalarAsync(ct))==1;
                if(!other)
                {
                    await using(var save=Cmd(db,tx,"""
                        UPDATE dbo.POS365_Product SET Barcode=@c,UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id;
                        IF NOT EXISTS(SELECT 1 FROM dbo.POS365_ProductIdentifier WHERE Identifier=@c) INSERT dbo.POS365_ProductIdentifier(Identifier,ProductId) VALUES(@c,@id);
                        """,("@c",code),("@id",product)))
                        await save.ExecuteNonQueryAsync(ct);
                    await SetProductGeneral(db,tx,product,"barras",code,ct);
                    return Note("barcode","guardado como código de barras");
                }
            }
        }
        else if(reference.Length==0&&(supplier.Length==0||supplier=="Sin asignar"||supplier==supplierId))
        {
            // The supplier keeps one article per Código proveedor (the same rule as Artículos).
            string? owner=null;
            await using(var other=Cmd(db,tx,"""
                SELECT TOP(1) CASE WHEN p.Code=N'' THEN p.Name ELSE p.Code COLLATE DATABASE_DEFAULT+N' · '+p.Name COLLATE DATABASE_DEFAULT END FROM dbo.POS365_ProductField r WITH(UPDLOCK,HOLDLOCK)
                JOIN dbo.POS365_ProductField s ON s.ProductId=r.ProductId AND s.Section=N'General' AND s.FieldName=N'proveedor' AND LTRIM(RTRIM(s.FieldValue))=@supplier
                JOIN dbo.POS365_Product p ON p.ProductId=r.ProductId AND p.DeletedAt IS NULL
                WHERE r.Section=N'General' AND r.FieldName=N'referencia' AND LTRIM(RTRIM(r.FieldValue))=@code AND r.ProductId<>@id
                """,("@supplier",supplierId),("@code",code),("@id",product)))
                owner=await other.ExecuteScalarAsync(ct) as string;
            if(owner is null)
            {
                await SetProductGeneral(db,tx,product,"referencia",code,ct);
                await SetProductGeneral(db,tx,product,"proveedor",supplierId,ct);
                return Note("reference","guardado como código proveedor");
            }
        }
        if(code.Equals(articleCode,StringComparison.OrdinalIgnoreCase))return Note("kept","ya es su código interno");
        if(code.Equals(articleBarcode,StringComparison.OrdinalIgnoreCase))return Note("kept","ya es su código de barras");
        if(!fromXml)return null;
        // Otros códigos: one article per code in all the system.
        Guid? holder=null;
        await using(var find=Cmd(db,tx,"""
            SELECT TOP(1) x.ProductId FROM(
                SELECT ProductId FROM dbo.POS365_ProductIdentifier WITH(UPDLOCK,HOLDLOCK) WHERE Identifier=@code
                UNION ALL SELECT ProductId FROM dbo.POS365_Product WITH(UPDLOCK,HOLDLOCK) WHERE (Code=@code OR Barcode=@code) AND DeletedAt IS NULL) x
            ORDER BY CASE WHEN x.ProductId=@id THEN 0 ELSE 1 END
            """,("@code",code),("@id",product)))
            if(await find.ExecuteScalarAsync(ct) is Guid g)holder=g;
        if(holder==product)return Note("kept","ya estaba en sus códigos");
        if(holder is not null)
        {
            string other="";
            await using(var name=Cmd(db,tx,"SELECT CASE WHEN Code=N'' THEN Name ELSE Code COLLATE DATABASE_DEFAULT+N' · '+Name COLLATE DATABASE_DEFAULT END FROM dbo.POS365_Product WHERE ProductId=@id",("@id",holder.Value)))other=await name.ExecuteScalarAsync(ct) as string??"";
            return Note("skipped","no se guardó: ya es del artículo "+other);
        }
        await using(var add=Cmd(db,tx,"INSERT dbo.POS365_ProductIdentifier(Identifier,ProductId) VALUES(@code,@id); UPDATE dbo.POS365_Product SET UpdatedAt=SYSUTCDATETIME() WHERE ProductId=@id;",("@code",code),("@id",product)))
            await add.ExecuteNonQueryAsync(ct);
        return Note("identifier","guardado en otros códigos");
    }

    static async Task<(PurchasePosting.Item[] Items,decimal Charges,decimal Total,string Key,Dictionary<string,(Guid Id,string Code)> Created)> XmlLines(SqlConnection db,SqlTransaction tx,JsonObject record,string supplierKey,string supplierId,CancellationToken ct)
    {
        var document=record["xmlDocument"] as JsonObject;
        var base64=Str((document?["originalXml"] as JsonObject)?["base64"]);
        if(base64.Length==0)throw new ArgumentException("Falta el XML original. Vuelva a cargar el archivo XML.");
        byte[] bytes;
        try{bytes=Convert.FromBase64String(base64);}catch(FormatException){throw new ArgumentException("El XML original está dañado. Vuelva a cargar el archivo.");}
        if(bytes.Length is 0 or >2_000_000)throw new ArgumentException("El XML supera 2 MB.");
        XDocument doc;
        try
        {
            using var stream=new MemoryStream(bytes);
            using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=5_000_000});
            doc=XDocument.Load(reader);
        }
        catch(XmlException){throw new ArgumentException("El archivo XML no se puede leer.");}
        var root=doc.Root;
        if(root?.Name.LocalName!="FacturaElectronica")throw new ArgumentException("Esta carga admite FacturaElectronica.");
        var key=XText(root,"Clave");
        if(!Regex.IsMatch(key,"^[0-9]{50}$")||key!=Str(document!["key"]))throw new ArgumentException("La clave electrónica no corresponde al XML cargado.");
        var summary=XChild(root,"ResumenFactura");var issuer=XChild(root,"Emisor");
        if(XText(XChild(summary,"CodigoTipoMoneda"),"CodigoMoneda")!="CRC")throw new ArgumentException("Por ahora solo se ingresan XML en colones (CRC).");
        var issuerId=Regex.Replace(XText(XChild(issuer,"Identificacion"),"Numero"),@"\D","");
        if(issuerId.Length==0||issuerId!=Regex.Replace(supplierKey,@"\D",""))throw new ArgumentException("El proveedor seleccionado no es el emisor del XML (cédula "+issuerId+").");

        // Dos Pinos: the tax it assumes goes on each line as OC and leaves the document charges.
        var dosPinos=issuerId=="3004045002";
        var rows=new List<XmlRow>();var assumed=0m;
        foreach(var (line,i) in XAll(XChild(root,"DetalleServicio"),"LineaDetalle").Select((x,i)=>(x,i)))
        {
            var what="la línea "+(i+1)+" del XML";
            var taxes=XAll(line,"Impuesto").ToList();
            var primary=taxes.FirstOrDefault(t=>XText(t,"Codigo") is "01" or "07")??taxes.FirstOrDefault();
            var rate=XText(primary,"Tarifa");
            if(taxes.Count==0||rate.Length==0||taxes.Any(t=>XChild(t,"Exoneracion") is not null))throw new ArgumentException("Línea "+(i+1)+": impuesto sin tarifa o exoneración requiere revisión antes de cargar.");
            var taxText=XText(line,"ImpuestoNeto");
            var tax=taxText.Length>0?XNum(taxText,what):taxes.Sum(t=>XNum(XText(t,"Monto"),what));
            var oc=dosPinos?XOpt(XText(line,"ImpuestoAsumidoEmisorFabrica"),what):0;assumed+=oc;
            // Same rule as the screen: a tax that is not IVA and is not assumed by the issuer goes to Otros C.
            var others=taxes.Where(t=>XText(t,"Codigo") is not ("01" or "07" or "08")).ToList();var moved=0m;
            if(others.Count>0&&others.Count<taxes.Count)
                moved=Math.Max(0m,others.Sum(t=>XNum(XText(t,"Monto"),what))-XOpt(XText(line,"ImpuestoAsumidoEmisorFabrica"),what));
            rows.Add(new(XNum(XText(line,"Cantidad"),what),XNum(XText(line,"PrecioUnitario"),what),XNum(XText(line,"MontoTotal"),what),
                XAll(line,"Descuento").Sum(d=>XNum(XText(d,"MontoDescuento"),what)),XNum(XText(line,"SubTotal"),what),XOpt(XText(line,"BaseImponible"),what),
                XNum(rate,what),taxes.Count,tax-moved,XNum(XText(line,"MontoTotalLinea"),what),oc+moved,moved));
        }
        if(rows.Count is 0 or >1000)throw new ArgumentException("El XML no tiene líneas o supera 1000 líneas.");
        var charges=XAll(root,"OtrosCargos").Sum(c=>XNum(XText(c,"MontoCargo"),"otros cargos"));
        if(charges!=XOpt(XText(summary,"TotalOtrosCargos"),"otros cargos"))throw new ArgumentException("Los otros cargos no coinciden con el resumen XML.");
        // Some issuers round TotalComprobante a few céntimos away from their own lines (e.g. ₡0.03): up to ₡1.00 is
        // accepted as rounding and the purchase keeps the sum of its lines, as the screen does.
        if(Math.Abs(rows.Sum(r=>r.Total)+charges-XNum(XText(summary,"TotalComprobante"),"el total"))>1m)throw new ArgumentException("La suma de las líneas no coincide con el total del XML.");
        if(dosPinos){if(assumed>charges)throw new ArgumentException("Los impuestos asumidos de Dos Pinos superan los otros cargos: revisá la conciliación.");charges-=assumed;}

        if(record["lines"] is not JsonArray lines||lines.Count!=rows.Count)throw new ArgumentException("Todas las líneas del XML deben quedar en la compra, una vez cada una ("+rows.Count+" líneas).");
        var created=await NewArticles(db,tx,record,supplierId,rows,ct);
        var items=new PurchasePosting.Item[rows.Count];long sumCents=0;
        foreach(var (node,n) in lines.Select((x,n)=>(x,n+1)))
        {
            if(node is not JsonObject line||line["xmlSource"] is not JsonObject source||!int.TryParse(Str(source["number"]),out var number)||number<1||number>rows.Count||items[number-1] is not null)
                throw new ArgumentException("Línea "+n+": no corresponde a una línea del XML. Vuelva a cargar el XML.");
            var src=rows[number-1];
            var keyText=Str(line["xmlProductId"]) is {Length:>0} x?x:Str(line["lotProductKey"]);
            if(created.TryGetValue(keyText,out var made))
            {
                keyText=made.Id.ToString();line["xmlProductId"]=keyText;line["lotProductKey"]=keyText;line["code"]=made.Code;
            }
            if(!Guid.TryParse(keyText,out var product))throw new ArgumentException("Línea "+n+": "+Str(source["providerCode"])+" no tiene artículo. Vuelva a cargar el XML y créelo cuando la pantalla lo pregunte.");
            await using(var exists=Cmd(db,tx,"SELECT COUNT(*) FROM dbo.POS365_Product WHERE ProductId=@id AND DeletedAt IS NULL",("@id",product)))
                if((int)(await exists.ExecuteScalarAsync(ct))! == 0)throw new ArgumentException("Línea "+n+": el artículo ya no existe en SQL.");
            var factorValue=Number(line["xmlBoxFactor"])??1;
            if(factorValue is < 1 or > 100000||factorValue!=Math.Floor(factorValue))throw new ArgumentException("Línea "+n+": configurá la cantidad por caja del artículo.");
            var factor=(decimal)factorValue;
            var qty=Number(line["quantity"]);var cost=Number(line["cost"]);var d1=Number(line["discount1"])??0;var d2=Number(line["discount2"])??0;
            var lineOc=Cents(line["otherChargesCents"],"de otros cargos")/100m;
            if(qty is not > 0||qty>1_000_000_000||cost is not >= 0||d1 is < 0 or > 100||d2 is < 0 or > 100||lineOc<0)throw new ArgumentException("Línea "+n+": revisá cantidad, costo y descuentos.");
            // Same test as 1.97: the line still has the XML quantity, cost, discount and OC.
            var srcPct=src.Gross!=0?(double)src.Discount/(double)src.Gross*100:0;
            static bool Same(double a,double b)=>Math.Abs(a-b)<=1e-9*Math.Max(1,Math.Abs(b));
            var unchanged=Same(qty.Value,(double)src.Qty*factorValue)&&Same(cost.Value,(double)src.Cost/factorValue)&&Same(d1,srcPct)&&d2==0&&lineOc==src.Oc;
            decimal gross,discount,net,tax,total,oc;
            if(unchanged){gross=src.Gross;discount=src.Discount;net=src.Net;tax=src.Tax;oc=src.Oc;total=src.Total+src.Oc-src.Moved;}
            else
            {
                if(src.Taxes>1)throw new ArgumentException("Línea "+n+": conservá la cantidad, costo, descuentos y OC originales del XML con varios impuestos.");
                var q=(decimal)qty.Value;var u=(decimal)cost.Value;gross=q*u;
                var first=Same(d1,srcPct)?gross*src.Discount/(src.Gross!=0?src.Gross:1):gross*(decimal)d1/100m;
                net=(gross-first)*(1-(decimal)d2/100m);oc=lineOc;
                var taxable=(src.TaxBase>src.Net&&src.Net==0?gross:net)+oc;
                tax=taxable*src.Rate/100m;total=net+oc+tax;discount=gross-net;
            }
            if(Math.Abs(C(gross)-Cents(line["subtotalCents"],"subtotal"))>1||Math.Abs(C(discount)-Cents(line["discountCents"],"de descuento"))>1||Math.Abs(C(oc)-Cents(line["otherChargesCents"],"de otros cargos"))>1
               ||Math.Abs(C(tax)-Cents(line["vatCents"],"de IVA"))>1||Math.Abs(C(total)-Cents(line["totalCents"],"total"))>1)
                throw new ArgumentException("Línea "+n+": los montos no coinciden con el XML. Vuelva a cargar el XML.");
            var lot=Str(line["lot"]).Trim();if(lot.Length>100)throw new ArgumentException("El lote debe tener como máximo 100 caracteres.");
            var units=R5((decimal)qty.Value);
            items[number-1]=new(number,product,R5(units/factor),factor,units+Bonus(line,n),R5(gross),R5(discount),R5(net+oc),R5(tax),R5(total),lot);
            sumCents+=Cents(line["totalCents"],"total");
        }
        var grand=R5(items.Sum(i=>i.Total)+charges);
        if(Math.Abs(Cents(record["totalCents"],"total del documento")-C(grand))>1)throw new ArgumentException("Los totales del documento no coinciden con el XML.");
        record["totalCents"]=C(grand);
        await CodeLinks(db,tx,record,supplierId,ct);

        // Cargas XML: the same XML, kept as pending until the purchase registers it in this transaction.
        string? status=null;bool active=true;
        await using(var read=Cmd(db,tx,"SELECT Status,IsActive FROM dbo.POS365_PurchaseInbox WITH(UPDLOCK,HOLDLOCK) WHERE DocumentKey=@key",("@key",key)))
        await using(var rd=await read.ExecuteReaderAsync(ct))
            if(await rd.ReadAsync(ct)){status=rd.GetString(0);active=rd.GetBoolean(1);}
        if(status is not null&&status!="Pending")throw new ArgumentException("Esta clave electrónica ya tiene una compra registrada. Revisá Compras registradas.");
        if(!active)throw new ArgumentException("Este XML está desactivado en Cargas XML. Actívelo allí antes de ingresar la compra.");
        if(status is null)
        {
            var name=XText(issuer,"Nombre");if(name.Length==0)name=issuerId;if(name.Length>250)name=name[..250];
            var receiver=Regex.Replace(XText(XChild(XChild(root,"Receptor"),"Identificacion"),"Numero"),@"\s","");if(receiver.Length>50)receiver=receiver[..50];
            if(!DateTimeOffset.TryParse(XText(root,"FechaEmision"),CultureInfo.InvariantCulture,DateTimeStyles.None,out var issued))throw new ArgumentException("El XML no tiene una fecha de emisión válida.");
            await using var save=Cmd(db,tx,"INSERT dbo.POS365_PurchaseInbox(DocumentKey,DocumentType,SupplierId,SupplierName,ReceiverId,IssuedAt,Currency,Total,XmlContent,ContentHash) VALUES(@key,N'FacturaElectronica',@supplier,@name,@receiver,@date,'CRC',@total,@xml,@hash)",
                ("@key",key),("@supplier",issuerId),("@name",name),("@receiver",receiver),("@date",issued),("@total",XNum(XText(summary,"TotalComprobante"),"el total")),("@xml",doc.ToString(SaveOptions.DisableFormatting)),("@hash",SHA256.HashData(bytes)));
            await save.ExecuteNonQueryAsync(ct);
        }
        return (items,charges,grand,key,created);
    }
}
