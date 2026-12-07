using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using static CxcApi;

// The PDF of a purchase or a purchase return (WhatsApp copy, Envío por correo and the PDF button of Compras):
// landscape letter page with the company band, supplier and invoice boxes, the lines in a table and the totals.
// Control de salidas and Pago CXP use VoucherPdf.cs; the other documents keep the text PDF of Pdf(lines).
internal static partial class WhatsappApi
{
    internal static byte[] DocumentPdf(string kind,JsonObject payload,Presentation doc,IReadOnlyDictionary<string,string>? warehouses=null,IReadOnlyDictionary<string,string>? supplierCodes=null)
    {
        if(kind is "purchase" or "purchase-return")
            try{return PurchasePdf(payload,warehouses,supplierCodes);}catch(Exception ex) when(ex is InvalidOperationException or FormatException or JsonException or ArgumentException){}
        // Control de salidas and Pago CXP have their own vouchers (VoucherPdf.cs).
        if(kind is "cash-out" or "cxp-payment")
            try{return kind=="cash-out"?CashOutPdf(payload):CxpPaymentPdf(payload);}catch(Exception ex) when(ex is InvalidOperationException or FormatException or JsonException or ArgumentException or IndexOutOfRangeException){}
        return Pdf(doc.Lines);
    }

    // The purchase keeps the warehouse key (Desamparados); the report shows its name in Bodegas (Principal).
    internal static async Task<byte[]> DocumentPdf(SqlConnection db,SqlTransaction? tx,string kind,JsonObject payload,Presentation doc,CancellationToken ct)
    {
        Dictionary<string,string>? names=null;
        if(kind is "purchase" or "purchase-return")
        {
            names=new(StringComparer.OrdinalIgnoreCase);
            try
            {
                await using var cmd=new SqlCommand("SELECT [Key],Name FROM dbo.POS365_Warehouse",db,tx);
                await using var rd=await cmd.ExecuteReaderAsync(ct);
                while(await rd.ReadAsync(ct))if(!rd.IsDBNull(0)&&!rd.IsDBNull(1))names[rd.GetString(0)]=rd.GetString(1);
            }
            catch(SqlException){names=null;}
        }
        return DocumentPdf(kind,payload,doc,names,kind is "purchase" or "purchase-return"?await SupplierCodes(db,tx,payload,ct):null);
    }

    // Helvetica widths (1/1000 em) of the characters 32 to 126.
    static readonly int[] HelveticaWidths=[278,278,355,556,556,889,667,191,333,333,389,584,278,333,278,278,556,556,556,556,556,556,556,556,556,556,278,278,584,584,584,556,
        1015,667,667,722,722,667,611,778,722,278,500,667,556,833,722,778,667,778,722,667,611,722,667,944,667,667,611,278,278,278,469,556,
        333,556,556,500,556,556,278,556,556,222,222,500,222,833,556,556,556,556,333,500,278,556,500,722,500,500,500,334,260,334,584];

    // Código proveedor of each line: the code this supplier uses for the article (Artículos → Código proveedor);
    // when the article has it only for another supplier, that one. Keyed by the article (lotProductKey), so an article
    // still without Código interno also shows it.
    static async Task<IReadOnlyDictionary<string,string>?> SupplierCodes(SqlConnection db,SqlTransaction? tx,JsonObject payload,CancellationToken ct)
    {
        var data=payload["document"] as JsonObject??new JsonObject();
        var codes=(data["lines"] as JsonArray??[]).OfType<JsonObject>().Select(l=>Guid.TryParse(JsText(l["lotProductKey"]),out var g)?g:Guid.Empty).Where(g=>g!=Guid.Empty).Distinct().Take(2000).ToList();
        if(codes.Count==0)return null;
        var supplier=JsText((data["supplier"] as JsonObject)?["id"]).Trim();
        var found=new Dictionary<string,(string Code,bool Own)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            await using var cmd=new SqlCommand("""
                SELECT CONVERT(nvarchar(36),p.ProductId),LTRIM(RTRIM(r.FieldValue)),CASE WHEN LTRIM(RTRIM(ISNULL(s.FieldValue,N'')))=@s THEN 1 ELSE 0 END
                FROM dbo.POS365_Product p
                JOIN dbo.POS365_ProductField r ON r.ProductId=p.ProductId AND r.Section=N'General' AND r.FieldName=N'referencia' AND LTRIM(RTRIM(r.FieldValue))<>N''
                LEFT JOIN dbo.POS365_ProductField s ON s.ProductId=p.ProductId AND s.Section=N'General' AND s.FieldName=N'proveedor'
                WHERE p.ProductId IN ({IN})
                """.Replace("{IN}",string.Join(",",codes.Select((_,i)=>"@c"+i))),db,tx);
            cmd.Parameters.Add("@s",System.Data.SqlDbType.NVarChar,200).Value=supplier;
            for(var i=0;i<codes.Count;i++)cmd.Parameters.Add("@c"+i,System.Data.SqlDbType.UniqueIdentifier).Value=codes[i];
            await using var rd=await cmd.ExecuteReaderAsync(ct);
            while(await rd.ReadAsync(ct))
            {
                var code=rd.GetString(0);var own=rd.GetInt32(2)==1;
                if(!found.TryGetValue(code,out var had)||own&&!had.Own)found[code]=(rd.GetString(1),own);
            }
        }
        catch(SqlException){return null;}
        return found.ToDictionary(k=>k.Key,v=>v.Value.Code,StringComparer.OrdinalIgnoreCase);
    }

    static byte[] PurchasePdf(JsonObject p,IReadOnlyDictionary<string,string>? warehouses,IReadOnlyDictionary<string,string>? supplierCodes=null)
    {
        var d=p["document"] as JsonObject??new JsonObject();var company=p["companyHeader"] as JsonObject??new JsonObject();
        const double W=792,H=612,M=28,Right=W-M;
        var returning=Str(d["documentKind"])=="return";
        var currency=Currency(d["currency"]);
        var number=JsText(First(d["sequence"],d["number"],d["id"]));
        string Clean(string v)=>new string(v.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ').Select(c=>c is '–' or '—' or '‐' or '‑' or '‒'?'-':c is '‘' or '’'?'\'':c is '“' or '”'?'"':c=='₡'?'C':c>255?'?':c).ToArray());
        double Width(string v,double size,bool bold)
        {
            double n=0;
            foreach(var c in Clean(v))
            {
                var b=c;
                if(c>126){var plain=c.ToString().Normalize(NormalizationForm.FormD);b=plain.Length>0&&plain[0]<127?plain[0]:'o';}
                n+=b>=32&&b<=126?HelveticaWidths[b-32]:556;
            }
            return n/1000*size*(bold?1.07:1);
        }
        string Fit(string v,double size,double max,bool bold)
        {
            v=Clean(v);if(Width(v,size,bold)<=max)return v;
            while(v.Length>1&&Width(v+"...",size,bold)>max)v=v[..^1];
            return v.TrimEnd()+"...";
        }
        List<string> Wrap(string v,double size,double max,bool bold,int maxLines=3)
        {
            var output=new List<string>();var line="";
            foreach(var word in Clean(v).Split(' ',StringSplitOptions.RemoveEmptyEntries))
            {
                var next=line.Length>0?line+" "+word:word;
                if(Width(next,size,bold)<=max){line=next;continue;}
                if(line.Length>0)output.Add(line);
                line=Width(word,size,bold)<=max?word:Fit(word,size,max,bold);
            }
            if(line.Length>0)output.Add(line);
            if(output.Count>maxLines){output=output.Take(maxLines).ToList();output[^1]=Fit(output[^1]+" ...",size,max,bold);}
            return output.Count>0?output:[""];
        }
        static string Hex(string value)
        {
            var sb=new StringBuilder();
            foreach(var c in value)sb.Append(((int)(c>255?'?':c)).ToString("x2",CultureInfo.InvariantCulture));
            return sb.ToString();
        }
        static string F(double v)=>v.ToString("0.##",CultureInfo.InvariantCulture);
        static string Amount(double cents)=>(cents/100).ToString("#,##0.00",CultureInfo.InvariantCulture);
        static string Qty(double v)=>v==Math.Floor(v)?v.ToString("#,##0",CultureInfo.InvariantCulture):v.ToString("#,##0.00###",CultureInfo.InvariantCulture);
        static string Day(string v)=>DateTime.TryParse(v,CultureInfo.InvariantCulture,DateTimeStyles.None,out var t)?t.ToString("dd/MM/yyyy",CultureInfo.InvariantCulture):v;

        // Colors: the green of POS 365, a soft green for boxes and stripes, dark text.
        const string Green="0.118 0.384 0.263",Soft="0.925 0.957 0.937",Stripe="0.965 0.980 0.969",Ink="0.13 0.17 0.15",Muted="0.38 0.45 0.41",Line="0.80 0.86 0.82";
        var pages=new List<string>();var ops=new StringBuilder();double y=0;int page=0;
        string TextOp(string v,double x,double top,double size,bool bold,bool right,string color)
        {
            var s=Clean(v);if(s.Length==0)return "";
            var at=right?x-Width(s,size,bold):x;
            return "BT /"+(bold?"F2":"F1")+" "+F(size)+" Tf "+color+" rg 1 0 0 1 "+F(at)+" "+F(H-top-size*0.82)+" Tm <"+Hex(s)+"> Tj ET\n";
        }
        void Text(string v,double x,double top,double size,bool bold=false,bool right=false,string color=Ink)=>ops.Append(TextOp(v,x,top,size,bold,right,color));
        void Box(double x,double top,double w,double h,string? fill,string? stroke=null,double lineWidth=0.6)
        {
            if(fill is not null)ops.Append(fill).Append(" rg ");
            if(stroke is not null)ops.Append(stroke).Append(" RG ").Append(F(lineWidth)).Append(" w ");
            ops.Append(F(x)).Append(' ').Append(F(H-top-h)).Append(' ').Append(F(w)).Append(' ').Append(F(h)).Append(" re ").Append(fill is not null&&stroke is not null?"B":fill is not null?"f":"S").Append('\n');
        }
        void Rule(double top,double x1=M,double x2=Right,string color=Line)=>ops.Append(color).Append(" RG 0.5 w ").Append(F(x1)).Append(' ').Append(F(H-top)).Append(" m ").Append(F(x2)).Append(' ').Append(F(H-top)).Append(" l S\n");

        var companyName=JsText(First(company["tradeName"],company["legalName"])) is {Length:>0} cn?cn:"POS 365";
        var title=returning?"DEVOLUCIÓN DE COMPRA":"COMPRA";
        var supplier=d["supplier"] as JsonObject??new JsonObject();
        // Vía, Pedido and FOB are only in the screen fields saved with the purchase.
        string Header(string name)=>(d["header"] as JsonArray??[]).OfType<JsonArray>().Where(h=>h.Count>1&&JsText(h[0])==name).Select(h=>JsText(h[1])).FirstOrDefault()??"";
        var warehouseKey=JsText(d["warehouse"]);
        var warehouse=warehouses is not null&&warehouses.TryGetValue(warehouseKey,out var wn)&&wn.Length>0?wn:warehouseKey;
        var state=JsText(First(d["state"],d["status"]));
        state=state switch{"active"=>"Procesado","annulled"=>"Anulado",""=>"Procesado",_=>state};

        // Columns of the lines (736 pt): label, width, right aligned.
        // Código interno, Código de barras and Código proveedor each in its own column; a code it lacks prints as a dash.
        var cols=new (string Title,double Width,bool Right)[]{("#",18,true),("Código",62,false),("Cód. barras",56,false),("Cód. proveedor",60,false),("Descripción",106,false),("Cant.",30,true),("Cajas",28,true),("Costo unit.",52,true),("Costo C/IVA",54,true),("Desc. %",34,true),("Descuento",50,true),("Subtotal neto",58,true),("IVA %",26,true),("IVA",46,true),("Total",56,true)};
        const int Last=14;
        void TableHead()
        {
            Box(M,y,Right-M,18,Green);
            var x=M;foreach(var c in cols){Text(c.Title,c.Right?x+c.Width-4:x+4,y+5,7.5,true,c.Right,"1 1 1");x+=c.Width;}
            y+=18;
        }
        void Begin()
        {
            page++;y=M;
            if(page>1)
            {
                Box(M,y,Right-M,26,Green);
                Text(companyName,M+10,y+8,10,true,false,"1 1 1");
                Text(title.ToLowerInvariant() is var t&&t.Length>0?char.ToUpperInvariant(t[0])+t[1..]+" "+number+" (continuación)":number,Right-10,y+8,10,true,true,"1 1 1");
                y+=34;TableHead();return;
            }
            // Company band.
            Box(M,y,Right-M,58,Green);
            Text(companyName,M+12,y+10,17,true,false,"1 1 1");
            var details=string.Join("   |   ",new[]{("Cédula",company["legalId"]),("Tel.",company["phone"]),("Correo",company["email"])}.Where(x=>JsText(x.Item2).Length>0).Select(x=>x.Item1+" "+JsText(x.Item2)));
            var legal=JsText(company["legalName"]);
            if(legal.Length>0&&legal!=companyName)details=details.Length>0?legal+"   |   "+details:legal;
            Text(Fit(details,8,430,false),M+12,y+32,8,false,false,"0.88 0.95 0.91");
            if(JsText(company["address"]) is {Length:>0} address)Text(Fit(address,7.5,430,false),M+12,y+44,7.5,false,false,"0.88 0.95 0.91");
            Text(title,Right-12,y+9,18,true,true,"1 1 1");
            Text("N.º "+number,Right-12,y+31,11,true,true,"1 1 1");
            Text("Estado: "+state,Right-12,y+45,8,false,true,"0.88 0.95 0.91");
            y+=68;
            // Supplier, invoice and conditions. Orden de compra shows only when the purchase came from one
            // (Modificación keeps it), under the supplier.
            var boxes=new (string Title,double Width,(string Label,string Value)[] Rows)[]{
                ("PROVEEDOR",272,[("Nombre",JsText(supplier["name"])),("Cédula",JsText(supplier["cedula"])),("Orden de compra",JsText(d["orderSequence"]))]),
                ("FACTURA",224,[("Número",JsText(d["invoice"])),("Fecha de factura",Day(JsText(d["invoiceDate"]))),("Fecha de registro",Day(JsText(First(d["systemDate"],d["date"]))))]),
                ("CONDICIONES",224,[("Condición",JsText(d["credit"])),("Bodega",warehouse),("Moneda",currency=="USD"?"Dólares (USD)":"Colones (CRC)")])};
            var x=M;double tallest=0;
            foreach(var b in boxes)
            {
                var rows=b.Rows.Where(r=>r.Value.Length>0).ToList();
                var lines=new List<(string Label,string Value)>();
                foreach(var r in rows)foreach(var (part,i) in Wrap(r.Value,8.5,b.Width-102,false,2).Select((s,i)=>(s,i)))lines.Add((i==0?r.Label:"",part));
                tallest=Math.Max(tallest,20+Math.Max(1,lines.Count)*12+6);
            }
            foreach(var b in boxes)
            {
                Box(x,y,b.Width,tallest,null,Line);
                Box(x,y,b.Width,16,Soft);
                Text(b.Title,x+8,y+4.5,7.5,true,false,Green);
                var yy=y+22;
                foreach(var r in b.Rows.Where(r=>r.Value.Length>0))
                {
                    var parts=Wrap(r.Value,8.5,b.Width-102,false,2);
                    Text(r.Label,x+8,yy,8,false,false,Muted);
                    foreach(var part in parts){Text(part,x+94,yy,8.5,r.Label=="Nombre"||r.Label=="Número");yy+=12;}
                }
                x+=b.Width+8;
            }
            y+=tallest+12;
            TableHead();
        }
        void Finish()
        {
            Rule(580);
            Text("Generado por POS 365"+(JsText(First(d["user"],d["userName"])) is {Length:>0} u?" · Usuario: "+u:"")+" · Documento interno, no es comprobante electrónico.",M,586,7,false,false,Muted);
            ops.Append("%%FOOTER\n");
            pages.Add(ops.ToString());ops.Clear();
        }

        Begin();
        var items=(d["lines"] as JsonArray??new JsonArray()).OfType<JsonObject>().ToList();
        for(var i=0;i<items.Count;i++)
        {
            var l=items[i];
            var net=Num(l["netSubtotalCents"]??l["netCents"]??l["subtotalCents"]);var vat=Num(l["vatCents"]);
            var rate=l["vatRate"] is not null?Num(l["vatRate"])*100:net>0?Math.Round(vat/net*100):0;
            var d1=Num(l["discount1"]);var d2=Num(l["discount2"]);
            var description=JsText(l["name"]);
            if(JsText(l["lot"]) is {Length:>0} lot)description+=" · Lote "+lot;
            // Bonif.: free units that enter stock with the paid ones; both costs are per unit received (paid + Bonif.).
            var bonus=Num(l["bonus"]);var paid=Num(l["quantity"]);var units=paid+bonus;
            if(bonus>0)description+=" · Bonif. "+Qty(bonus);
            // Código: the code typed on the line (or the one of the XML), as the person wrote it; older purchases, which did
            // not keep it, show the code of the XML line or the article's.
            var internalCode=new[]{JsText(l["enteredCode"]),JsText((l["xmlSource"] as JsonObject)?["providerCode"]),JsText(l["code"])}.Select(c=>c.Trim()).FirstOrDefault(c=>c.Length>0)??"";var barcode=JsText(l["barcode"]).Trim();
            var providerCode=supplierCodes is not null&&Guid.TryParse(JsText(l["lotProductKey"]),out var article)&&supplierCodes.TryGetValue(article.ToString(),out var pc)?pc:"";
            static string Dash(string v)=>v.Length>0?v:"—";
            var cells=new[]{(i+1).ToString(CultureInfo.InvariantCulture),Dash(internalCode),Dash(barcode),Dash(providerCode),description,Qty(Num(l["quantity"])),Num(l["boxes"]) is var bx&&bx>0?Qty(bx):"",
                (bonus>0&&units!=0?Num(l["cost"])*paid/units:Num(l["cost"])).ToString("#,##0.00",CultureInfo.InvariantCulture),
                // Costo C/IVA as in the Compras screen: line total with VAT divided by the quantity.
                units is var qn&&qn!=0?(Num(l["totalCents"])/100/qn).ToString("#,##0.00",CultureInfo.InvariantCulture):"",d1>0||d2>0?F(d1)+(d2>0?"+"+F(d2):""):"",Num(l["discountCents"])!=0?Amount(Num(l["discountCents"])):"",
                Amount(net),F(rate),Amount(vat),Amount(Num(l["totalCents"]))};
            var described=Wrap(cells[4],7.5,cols[4].Width-8,false,4);
            var height=described.Count*9.5+7;
            if(y+height>566){Finish();Begin();}
            if(i%2==1)Box(M,y,Right-M,height,Stripe);
            // A line with a negative quantity or total (a Servicio such as FMG at -1) is printed all in red.
            var lineColor=Num(l["quantity"])<0||Num(l["totalCents"])<0?"0.78 0.11 0.11":Ink;
            var x=M;
            for(var c=0;c<cols.Length;c++)
            {
                var col=cols[c];
                // The codes go a little smaller so a 15-digit code fits on one line.
                var size=c is >=1 and <=3?6.8:7.5;
                var lines=c==4?described:[Fit(cells[c],size,col.Width-(c is >=1 and <=3?5:6),c==Last)];
                for(var k=0;k<lines.Count;k++)Text(lines[k],col.Right?x+col.Width-4:x+4,y+4+k*9.5+(size<7.5?0.5:0),size,c==Last,col.Right,lineColor);
                x+=col.Width;
            }
            y+=height;Rule(y);
        }
        if(items.Count==0){Text("Sin líneas.",M+4,y+5,8,false,false,Muted);y+=18;}

        // Totals on the right; comment and line count on the left.
        var totals=new List<(string Label,double Cents)>{("Subtotal",Num(d["subtotalCents"])),("Descuento",Num(d["discountCents"]))};
        var charges=Num(First(d["otherChargesCents"],d["chargesCents"]));
        totals.Add(("Impuesto (IVA)",Num(d["vatCents"])));
        totals.Add(("Otros cargos",charges));
        // Total XML: the invoice total exactly as it came in the XML; only for purchases loaded from an XML.
        double? xmlTotal=d["xmlDocument"] is JsonObject xd&&xd["totals"] is JsonObject xt&&decimal.TryParse(JsText(xt["total"]),NumberStyles.Number,CultureInfo.InvariantCulture,out var xmlValue)?(double)Math.Round(xmlValue*100,0,MidpointRounding.AwayFromZero):null;
        var totalHeight=totals.Count*15+30+(xmlTotal is null?0:20);
        // Left box: Vía, Pedido, FOB and the comment, always shown (empty when not filled).
        const double tw=250;var lw=Right-M-tw-12;
        var comment=JsText(d["comment"]) is {Length:>0} cm?cm:Header("compraComentario");
        var commentLines=comment.Length>0?Wrap(comment,8,lw-20,false,4):new List<string>();
        // Sum of the line totals of the fund and credit articles, usually negative (shown in red).
        string[] specialCodes=["FMG","FMV","FMB","NC","D","UTC","TABLA","CE"];
        var specials=specialCodes.Select(code=>(Code:code,Cents:items.Where(l=>new[]{JsText(l["code"]),JsText(l["barcode"])}.Any(c=>string.Equals(c.Trim(),code,StringComparison.OrdinalIgnoreCase))).Sum(l=>Num(l["totalCents"])))).ToList();
        const double specialHeight=48;
        // Detalles + Sumatoria on the left and the totals on the right share the same top and bottom.
        var leftHeight=Math.Max(totalHeight-8-specialHeight,58+Math.Max(1,commentLines.Count)*11+4);
        var blockHeight=leftHeight+8+specialHeight;
        if(y+12+blockHeight>566){Finish();Begin();}
        y+=12;
        var tx=Right-tw;var ty=y;
        Box(M,y,lw,leftHeight,null,Line);
        Box(M,y,lw,16,Soft);
        Text("DETALLES",M+8,y+4.5,7.5,true,false,Green);
        Text(items.Count+(items.Count==1?" línea":" líneas"),M+lw-8,y+4.5,7.5,true,true,Muted);
        var fields=new[]{("Vía",Header("compraVia")),("Marchamo",Header("compraPedido")),("FOB",Header("compraFOB"))};
        var colW=lw/3;
        for(var f=0;f<fields.Length;f++)
        {
            var fx=M+8+f*colW;
            Text(fields[f].Item1,fx,y+23,8,false,false,Muted);
            var value=fields[f].Item2;
            Text(value.Length>0?Fit(value,8.5,colW-66,false):"-",fx+50,y+22.5,8.5,false,false,value.Length>0?Ink:Muted);
        }
        Rule(y+38,M+8,M+lw-8);
        Text("Comentario",M+8,y+44,8,false,false,Muted);
        var cy=y+57;foreach(var c in commentLines){Text(c,M+8,cy,8.5);cy+=11;}
        var sy=y+leftHeight+8;
        Box(M,sy,lw,specialHeight,null,Line);
        Box(M,sy,lw,16,Soft);
        Text("SUMATORIA "+string.Join(" · ",specialCodes),M+8,sy+4.5,7.5,true,false,Green);
        var sw=lw/specials.Count;
        for(var k=0;k<specials.Count;k++)
        {
            var sx=M+k*sw;
            if(k>0)ops.Append(Line).Append(" RG 0.5 w ").Append(F(sx)).Append(' ').Append(F(H-sy-20)).Append(" m ").Append(F(sx)).Append(' ').Append(F(H-sy-specialHeight+4)).Append(" l S\n");
            // Code on top, amount below, both centered in the cell so eight fit across.
            var label=specials[k].Code;var amount=Amount(specials[k].Cents);
            Text(label,sx+(sw-Width(label,7.5,true))/2,sy+21,7.5,true,false,Muted);
            var size=Width(amount,8.5,true)<=sw-6?8.5:7.5;
            Text(amount,sx+(sw-Width(amount,size,true))/2,sy+32,size,true,false,specials[k].Cents<0?"0.78 0.11 0.11":Ink);
        }
        Box(tx,ty,tw,blockHeight,null,Line);
        var bandY=ty+blockHeight-30-(xmlTotal is null?0:20);
        foreach(var (label,cents) in totals){Text(label,tx+10,ty+6,8.5,false,false,Muted);Text(Amount(cents),Right-10,ty+6,8.5,false,true);ty+=15;}
        ty=Math.Max(ty,bandY);
        Box(tx,ty+6,tw,24,Green);
        Text("TOTAL "+currency,tx+10,ty+13,10,true,false,"1 1 1");
        Text(Amount(Num(d["totalCents"])),Right-10,ty+13,11,true,true,"1 1 1");
        if(xmlTotal is double xmlCents)
        {
            Text("Total XML",tx+10,ty+36,8.5,true,false,Muted);
            Text(Amount(xmlCents),Right-10,ty+36,8.5,true,true,xmlCents<0?"0.78 0.11 0.11":Ink);
        }
        // NOTA under the totals: the words the Compras screen showed after Procesar (consecutive, stock, cash, XML codes).
        y+=blockHeight;
        if(PurchaseNote(d) is {Length:>0} note)
        {
            var noteLines=Wrap(note,8.5,Right-M-20,false,10);var noteHeight=22+noteLines.Count*11;
            if(y+10+noteHeight>566){Finish();Begin();}else y+=10;
            Box(M,y,Right-M,noteHeight,null,Line);Box(M,y,Right-M,16,Soft);
            Text("NOTA",M+8,y+4.5,7.5,true,false,Green);
            var ny=y+21;foreach(var line in noteLines){Text(line,M+8,ny,8.5);ny+=11;}
            y+=noteHeight;
        }
        Finish();

        var objects=new List<string>{"","<< /Type /Catalog /Pages 2 0 R >>","","<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>","<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"};
        var kids=new List<string>();
        foreach(var (content,index) in pages.Select((c,i)=>(c,i)))
        {
            // "Página n de N" is written once the number of pages is known.
            var body=content.Replace("%%FOOTER\n",TextOp("Página "+(index+1)+" de "+pages.Count,Right,586,7,false,true,Muted));
            int id=objects.Count;kids.Add(id+" 0 R");
            objects.Add("<< /Type /Page /Parent 2 0 R /MediaBox [0 0 "+F(W)+" "+F(H)+"] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents "+(id+1)+" 0 R >>");
            objects.Add("<< /Length "+body.Length+" >>\nstream\n"+body+"\nendstream");
        }
        objects[2]="<< /Type /Pages /Count "+pages.Count+" /Kids ["+string.Join(" ",kids)+"] >>";
        var pdf=new StringBuilder("%PDF-1.4\n");var offsets=new List<int>{0};
        for(int i=1;i<objects.Count;i++){offsets.Add(pdf.Length);pdf.Append(i).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");}
        var start=pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Count).Append("\n0000000000 65535 f \n");
        foreach(var o in offsets.Skip(1))pdf.Append(o.ToString("D10",CultureInfo.InvariantCulture)).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Count).Append(" /Root 1 0 R >>\nstartxref\n").Append(start).Append("\n%%EOF");
        return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
