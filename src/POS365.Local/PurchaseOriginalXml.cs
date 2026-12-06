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
            while(await rd.ReadAsync(ct))supplierCodes.TryAdd(rd.GetString(0),rd.GetString(1)+" · "+rd.GetString(2));
        long next;
        await using(var max=Cmd(db,tx,"SELECT ISNULL(MAX(CONVERT(bigint,Code)),0) FROM dbo.POS365_Product WITH(UPDLOCK,HOLDLOCK) WHERE Code NOT LIKE N'%[^0-9]%' AND LEN(Code) BETWEEN 1 AND 15"))
            next=Convert.ToInt64(await max.ExecuteScalarAsync(ct));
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
            if(name.Length is 0 or >250||!Regex.IsMatch(cabys,@"^\d{13}$")||Field("referencia").Length==0)throw new ArgumentException("El artículo nuevo "+name+" necesita nombre, CABYS y código de proveedor.");
            if(supplierCodes.TryGetValue(Field("referencia"),out var owner))
                throw new ArgumentException("Producto repetido: este proveedor ya utiliza el código "+Field("referencia")+" en el artículo "+owner+".");
            // Código de barras typed on the Compras line (optional): it must not belong to another article.
            var barcode=Str(a["barcode"]).Trim();
            if(barcode.Length>100)throw new ArgumentException("El código de barras de "+name+" es demasiado largo.");
            if(barcode.Length>0&&(usedBarcodes.Contains(barcode)||await CodeUsed(db,tx,barcode,ct)))
                throw new ArgumentException("El código de barras "+barcode+" de "+name+" ya está en otro artículo.");
            if(barcode.Length>0)usedBarcodes.Add(barcode);
            string code;
            do{next++;code=next.ToString(CultureInfo.InvariantCulture).PadLeft(5,'0');}while(await CodeUsed(db,tx,code,ct)||code==barcode);
            SetGeneral(general,"codigo",code);SetGeneral(general,"barras",barcode);SetGeneral(general,"nombre",name);SetGeneral(general,"cabys",cabys);SetGeneral(general,"proveedor",articleSupplier);
            // The other commercial codes of the XML line go as extra codes, unless another article already has them.
            var codes=new List<string>{code};
            if(barcode.Length>0)codes.Add(barcode);
            foreach(var c in (a["codes"] as JsonArray)?.Select(Str)??[])
                if(c.Trim() is {Length:>0 and <=100} extra&&extra!=browserCode&&!codes.Contains(extra,StringComparer.OrdinalIgnoreCase)&&!await CodeUsed(db,tx,extra,ct))codes.Add(extra);
            var id=Guid.NewGuid();
            static System.Text.Json.JsonElement El(JsonNode node)=>System.Text.Json.JsonSerializer.Deserialize<System.Text.Json.JsonElement>(node.ToJsonString());
            var other=new JsonObject{["promotions"]=a["promotions"]?.DeepClone()??new JsonObject{["scannerEnabled"]=false,["scaleEnabled"]=false},["origin"]="xml"};
            await CatalogApi.SaveNative(db,tx,new(new CatalogProduct(id,code,barcode,name,cabys,true,codes.ToArray(),[new CatalogPrice(0,null,"Colón")],null,null),
                El(general),El(costs),El(prices),El(other),row.Rate),checkSupplierCode:false);
            supplierCodes.TryAdd(Field("referencia"),code+" · "+name);
            created[key]=(id,code);
        }
        return created;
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
            items[number-1]=new(number,product,R5(units/factor),factor,units,R5(gross),R5(discount),R5(net+oc),R5(tax),R5(total),lot);
            sumCents+=Cents(line["totalCents"],"total");
        }
        var grand=R5(items.Sum(i=>i.Total)+charges);
        if(Math.Abs(Cents(record["totalCents"],"total del documento")-C(grand))>1)throw new ArgumentException("Los totales del documento no coinciden con el XML.");
        record["totalCents"]=C(grand);

        // Cargas XML: the same XML, kept as pending until the purchase registers it in this transaction.
        string? status=null;
        await using(var read=Cmd(db,tx,"SELECT Status FROM dbo.POS365_PurchaseInbox WITH(UPDLOCK,HOLDLOCK) WHERE DocumentKey=@key",("@key",key)))
            status=await read.ExecuteScalarAsync(ct) as string;
        if(status is not null&&status!="Pending")throw new ArgumentException("Esta clave electrónica ya tiene una compra registrada. Revisá Compras registradas.");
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
