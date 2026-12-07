using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using static CxcApi;

// The PDFs of Control de salidas (cash-out) and Pago CXP (cxp-payment): portrait letter pages, each with its own
// colors and layout so the two are not confused: the salida in wine with the amount in a large panel, the pago in navy
// with a header band, the supplier and payment cards and the table of the invoices paid. Both close with the amount in
// words, two signature lines and the footer "Documento interno".
internal static partial class WhatsappApi
{
    // A page writer in points from the top-left corner, with Helvetica (F1) and Helvetica-Bold (F2) in WinAnsi.
    sealed class VoucherCanvas
    {
        internal const double W=612,H=792;
        readonly StringBuilder ops=new();readonly List<string> pages=[];

        internal static string Clean(string v)=>new string(v.Replace('\r',' ').Replace('\n',' ').Replace('\t',' ').Select(c=>c is '–' or '—' or '‐' or '‑' or '‒'?'-':c is '‘' or '’'?'\'':c is '“' or '”'?'"':c=='₡'?'C':c>255?'?':c).ToArray());
        internal static double Width(string v,double size,bool bold)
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
        internal static string Fit(string v,double size,double max,bool bold=false)
        {
            v=Clean(v);if(Width(v,size,bold)<=max)return v;
            while(v.Length>1&&Width(v+"...",size,bold)>max)v=v[..^1];
            return v.TrimEnd()+"...";
        }
        internal static List<string> Wrap(string v,double size,double max,bool bold=false,int maxLines=3)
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

        // align: 0 left, 1 right (x is the right edge), 2 centered on x.
        internal static string TextOp(string v,double x,double top,double size,bool bold,string color,int align=0)
        {
            var s=Clean(v);if(s.Length==0)return "";
            var w=Width(s,size,bold);var at=align==1?x-w:align==2?x-w/2:x;
            return "BT /"+(bold?"F2":"F1")+" "+F(size)+" Tf "+color+" rg 1 0 0 1 "+F(at)+" "+F(H-top-size*0.82)+" Tm <"+Hex(s)+"> Tj ET\n";
        }
        internal void Text(string v,double x,double top,double size,bool bold,string color,int align=0)=>ops.Append(TextOp(v,x,top,size,bold,color,align));
        void Paint(string? fill,string? stroke,double lineWidth)
        {
            if(fill is not null)ops.Append(fill).Append(" rg ");
            if(stroke is not null)ops.Append(stroke).Append(" RG ").Append(F(lineWidth)).Append(" w ");
        }
        static string Mode(string? fill,string? stroke)=>fill is not null&&stroke is not null?"B":fill is not null?"f":"S";
        internal void Box(double x,double top,double w,double h,string? fill,string? stroke=null,double lineWidth=0.6)
        {
            Paint(fill,stroke,lineWidth);
            ops.Append(F(x)).Append(' ').Append(F(H-top-h)).Append(' ').Append(F(w)).Append(' ').Append(F(h)).Append(" re ").Append(Mode(fill,stroke)).Append('\n');
        }
        // Rectangle with rounded corners (Bézier quarter circles).
        internal void Round(double x,double top,double w,double h,double r,string? fill,string? stroke=null,double lineWidth=0.6)
        {
            r=Math.Min(r,Math.Min(w,h)/2);var b=H-top-h;var t=H-top;var k=r*0.4477;
            Paint(fill,stroke,lineWidth);
            ops.Append(F(x+r)).Append(' ').Append(F(b)).Append(" m ")
               .Append(F(x+w-r)).Append(' ').Append(F(b)).Append(" l ")
               .Append(F(x+w-k)).Append(' ').Append(F(b)).Append(' ').Append(F(x+w)).Append(' ').Append(F(b+k)).Append(' ').Append(F(x+w)).Append(' ').Append(F(b+r)).Append(" c ")
               .Append(F(x+w)).Append(' ').Append(F(t-r)).Append(" l ")
               .Append(F(x+w)).Append(' ').Append(F(t-k)).Append(' ').Append(F(x+w-k)).Append(' ').Append(F(t)).Append(' ').Append(F(x+w-r)).Append(' ').Append(F(t)).Append(" c ")
               .Append(F(x+r)).Append(' ').Append(F(t)).Append(" l ")
               .Append(F(x+k)).Append(' ').Append(F(t)).Append(' ').Append(F(x)).Append(' ').Append(F(t-k)).Append(' ').Append(F(x)).Append(' ').Append(F(t-r)).Append(" c ")
               .Append(F(x)).Append(' ').Append(F(b+r)).Append(" l ")
               .Append(F(x)).Append(' ').Append(F(b+k)).Append(' ').Append(F(x+k)).Append(' ').Append(F(b)).Append(' ').Append(F(x+r)).Append(' ').Append(F(b)).Append(" c h ")
               .Append(Mode(fill,stroke)).Append('\n');
        }
        internal void Line(double x1,double top1,double x2,double top2,string color,double lineWidth=0.5)=>
            ops.Append(color).Append(" RG ").Append(F(lineWidth)).Append(" w ").Append(F(x1)).Append(' ').Append(F(H-top1)).Append(" m ").Append(F(x2)).Append(' ').Append(F(H-top2)).Append(" l S\n");
        // "Página n de N" goes where Footer() was called, once the number of pages is known.
        internal void Footer()=>ops.Append("%%FOOTER\n");
        internal void NewPage(){pages.Add(ops.ToString());ops.Clear();}
        internal byte[] Build(Func<int,int,string> footer)
        {
            if(ops.Length>0)NewPage();
            var objects=new List<string>{"","<< /Type /Catalog /Pages 2 0 R >>","","<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>","<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"};
            var kids=new List<string>();
            for(var i=0;i<pages.Count;i++)
            {
                var body=pages[i].Replace("%%FOOTER\n",footer(i+1,pages.Count));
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

    // Company name and its details (legal name, cédula, phone, e-mail) and address, as the purchase PDF shows them.
    static (string Name,string Details,string Address) VoucherCompany(JsonObject company)
    {
        var name=JsText(First(company["tradeName"],company["legalName"])) is {Length:>0} cn?cn:"POS 365";
        var details=string.Join("   |   ",new[]{("Cédula",company["legalId"]),("Tel.",company["phone"]),("Correo",company["email"])}.Where(x=>JsText(x.Item2).Length>0).Select(x=>x.Item1+" "+JsText(x.Item2)));
        var legal=JsText(company["legalName"]);
        if(legal.Length>0&&legal!=name)details=details.Length>0?legal+"   |   "+details:legal;
        return (name,details,JsText(company["address"]));
    }
    static string VoucherDay(string v)=>DateTime.TryParseExact(v.Length>=10?v[..10]:v,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var t)?t.ToString("dd/MM/yyyy",CultureInfo.InvariantCulture):v;
    // The record time is UTC; Costa Rica is UTC-6 all year.
    static string VoucherStamp(string v)=>DateTime.TryParse(v,CultureInfo.InvariantCulture,DateTimeStyles.AdjustToUniversal|DateTimeStyles.AssumeUniversal,out var t)?t.AddHours(-6).ToString("dd/MM/yyyy HH:mm",CultureInfo.InvariantCulture):v;
    static (string Text,bool Annulled) VoucherState(string v)=>v.Trim().ToLowerInvariant() switch{
        ""or"active"or"procesado"=>("PROCESADO",false),"annulled"or"voided"or"void"or"cancelled"or"anulado"=>("ANULADO",true),var s=>(s.ToUpperInvariant(),false)};

    // The amount in words, as on a cheque: "VEINTE MIL COLONES CON 00/100".
    internal static string AmountInWords(double cents,string currency)
    {
        var total=(long)Math.Round(Math.Abs(cents),MidpointRounding.AwayFromZero);var whole=total/100;var rest=total%100;
        string[] units=["","UNO","DOS","TRES","CUATRO","CINCO","SEIS","SIETE","OCHO","NUEVE","DIEZ","ONCE","DOCE","TRECE","CATORCE","QUINCE","DIECISÉIS","DIECISIETE","DIECIOCHO","DIECINUEVE",
            "VEINTE","VEINTIUNO","VEINTIDÓS","VEINTITRÉS","VEINTICUATRO","VEINTICINCO","VEINTISÉIS","VEINTISIETE","VEINTIOCHO","VEINTINUEVE"];
        string[] tens=["","","","TREINTA","CUARENTA","CINCUENTA","SESENTA","SETENTA","OCHENTA","NOVENTA"];
        string[] hundreds=["","CIENTO","DOSCIENTOS","TRESCIENTOS","CUATROCIENTOS","QUINIENTOS","SEISCIENTOS","SETECIENTOS","OCHOCIENTOS","NOVECIENTOS"];
        string Small(long x)
        {
            if(x==100)return "CIEN";
            var r=x%100;var tail=r<30?units[r]:tens[r/10]+(r%10>0?" Y "+units[r%10]:"");
            return (hundreds[x/100]+" "+tail).Trim();
        }
        // "UNO" before a noun or MIL becomes "UN" (VEINTIUNO → VEINTIÚN).
        static string Short(string s)=>s.EndsWith("VEINTIUNO",StringComparison.Ordinal)?s[..^9]+"VEINTIÚN":s.EndsWith("UNO",StringComparison.Ordinal)?s[..^3]+"UN":s;
        string Words(long n)
        {
            if(n==0)return "CERO";
            var parts=new List<string>();
            var millions=n/1_000_000;var thousands=n/1000%1000;var ones=n%1000;
            if(millions>0)parts.Add(millions==1?"UN MILLÓN":Short(Words(millions))+" MILLONES");
            if(thousands>0)parts.Add(thousands==1?"MIL":Short(Small(thousands))+" MIL");
            if(ones>0)parts.Add(Small(ones));
            return string.Join(" ",parts);
        }
        var noun=currency switch{"USD"=>whole==1?"DÓLAR":"DÓLARES","EUR"=>whole==1?"EURO":"EUROS",_=>whole==1?"COLÓN":"COLONES"};
        var words=Short(Words(whole));
        if(whole>=1_000_000&&whole%1_000_000==0)words+=" DE";
        return (cents<0?"MENOS ":"")+words+" "+noun+" CON "+rest.ToString("00",CultureInfo.InvariantCulture)+"/100";
    }

    // Control de salidas: wine top bar, the number in a card, the amount in a large panel, who received it and the details.
    static byte[] CashOutPdf(JsonObject p)
    {
        var d=p["document"] as JsonObject??new JsonObject();var company=VoucherCompany(p["companyHeader"] as JsonObject??new JsonObject());
        const string Wine="0.478 0.122 0.180",WineSoft="0.980 0.945 0.949",WinePale="0.965 0.855 0.871",Gold="0.776 0.596 0.318",Ink="0.149 0.122 0.129",Muted="0.455 0.404 0.412",Rule="0.878 0.839 0.847",White="1 1 1";
        const double M=42,Right=VoucherCanvas.W-M,CW=Right-M;
        var c=new VoucherCanvas();
        var number=JsText(First(d["sequence"],d["number"],d["id"]));var currency=Currency(d["currency"]);
        var cents=Num(d["amountCents"]);var user=JsText(First(d["user"],d["userName"]));
        var contact=JsText(First((p["contact"] as JsonObject)?["name"],d["contactName"]));
        var (state,annulled)=VoucherState(JsText(First(d["state"],d["status"])));
        string Dash(string v)=>v.Trim().Length>0?v.Trim():"-";

        // Top bars and the company.
        c.Box(0,0,VoucherCanvas.W,9,Wine);c.Box(0,9,VoucherCanvas.W,2.5,Gold);
        c.Text(VoucherCanvas.Fit(company.Name,19,CW-220,true),M,38,19,true,Wine);
        if(company.Details.Length>0)c.Text(VoucherCanvas.Fit(company.Details,8,CW-220),M,64,8,false,Muted);
        if(company.Address.Length>0)c.Text(VoucherCanvas.Fit(company.Address,8,CW-220),M,76,8,false,Muted);
        // Number card.
        const double cardW=196;var cx=Right-cardW;
        c.Round(cx,32,cardW,62,7,WineSoft,WinePale,0.8);
        c.Text("CONTROL DE SALIDAS",cx+cardW/2,41,7.5,true,Wine,2);
        c.Text("N.º "+number,cx+cardW/2,54,15,true,Ink,2);
        c.Text("Fecha "+VoucherDay(JsText(First(d["date"],d["paymentDate"]))),cx+cardW/2,76,8,false,Muted,2);

        // Title and state.
        c.Text("COMPROBANTE DE SALIDA DE DINERO",M,118,13,true,Ink);
        c.Line(M,138,Right,138,Rule,0.6);c.Line(M,138,M+70,138,Wine,2);
        var badgeW=VoucherCanvas.Width(state,7.5,true)+22;
        c.Round(Right-badgeW,115,badgeW,17,8.5,annulled?"0.773 0.157 0.157":WineSoft,annulled?null:WinePale,0.6);
        c.Text(state,Right-badgeW/2,120,7.5,true,annulled?White:Wine,2);

        // Amount panel.
        const double py=154,ph=92;
        c.Round(M,py,CW,ph,9,Wine);
        c.Box(M+CW-150,py+14,0.7,ph-28,"0.600 0.290 0.341");
        c.Text("MONTO DE LA SALIDA",M+20,py+15,8,true,WinePale);
        var amount=Money(cents,currency);var size=VoucherCanvas.Width(amount,28,true)<=CW-200?28:20;
        c.Text(amount,M+20,py+30+(28-size)/2,size,true,White);
        foreach(var (line,i) in VoucherCanvas.Wrap("Son: "+AmountInWords(cents,currency),8,CW-200,false,2).Select((l,i)=>(l,i)))c.Text(line,M+20,py+66+i*10,8,false,WinePale);
        c.Text("FECHA DE PAGO",Right-75,py+22,7.5,true,WinePale,2);
        c.Text(VoucherDay(JsText(First(d["date"],d["paymentDate"]))),Right-75,py+36,13,true,White,2);
        c.Text("MONEDA",Right-75,py+58,7.5,true,WinePale,2);
        c.Text(currency=="USD"?"Dólares (USD)":"Colones (CRC)",Right-75,py+70,9,false,White,2);

        // Who received the money.
        var y=py+ph+22;
        c.Text("PAGADO A",M,y,8,true,Wine);c.Line(M,y+14,Right,y+14,Rule);
        var names=VoucherCanvas.Wrap(Dash(contact),12.5,CW,true,2);
        for(var i=0;i<names.Count;i++)c.Text(names[i],M,y+22+i*15,12.5,true,Ink);
        y+=22+names.Count*15+3;
        c.Text("Cédula / identificación:",M,y,8.5,false,Muted);
        c.Text(Dash(JsText(d["identification"])),M+VoucherCanvas.Width("Cédula / identificación:",8.5,false)+6,y,8.5,true,Ink);

        // Details in two columns.
        y+=28;
        c.Text("DETALLE DE LA SALIDA",M,y,8,true,Wine);c.Line(M,y+14,Right,y+14,Rule);
        var fields=new (string Label,string Value)[]{
            ("Tipo de salida",JsText(d["exitType"])),("Rubro",JsText(d["rubro"])),
            ("Referencia",JsText(First(d["reference"],d["document"]))),("Fecha del sistema",VoucherDay(JsText(d["systemDate"]))),
            ("Compra vinculada",JsText(d["purchaseSequence"])),("Abono CXP vinculado",JsText(d["cxpPaymentId"]))};
        y+=22;var rows=(fields.Length+1)/2;const double rowH=34;var gridH=rows*rowH+8;
        c.Round(M,y,CW,gridH,7,WineSoft);
        c.Line(M+CW/2,y+10,M+CW/2,y+gridH-10,Rule,0.6);
        for(var i=0;i<fields.Length;i++)
        {
            var fx=M+16+(i%2)*(CW/2);var fy=y+9+(i/2)*rowH;
            if(i/2>0&&i%2==0)c.Line(M+14,fy-4,Right-14,fy-4,Rule,0.4);
            c.Text(fields[i].Label.ToUpperInvariant(),fx,fy,6.8,true,Muted);
            c.Text(VoucherCanvas.Fit(Dash(fields[i].Value),10,CW/2-30),fx,fy+11,10,false,Ink);
        }
        y+=gridH+20;

        // Comment.
        c.Text("COMENTARIO",M,y,8,true,Wine);c.Line(M,y+14,Right,y+14,Rule);
        var comment=JsText(d["comment"]).Trim();
        var commentLines=comment.Length>0?VoucherCanvas.Wrap(comment,9,CW,false,5):["Sin comentario."];
        for(var i=0;i<commentLines.Count;i++)c.Text(commentLines[i],M,y+22+i*12,9,false,comment.Length>0?Ink:Muted);

        // Signatures.
        const double sy=652,sw=220;
        c.Line(M,sy,M+sw,sy,Ink,0.7);c.Line(Right-sw,sy,Right,sy,Ink,0.7);
        c.Text("Entregado por",M+sw/2,sy+7,8.5,true,Ink,2);c.Text(Dash(user),M+sw/2,sy+19,8,false,Muted,2);
        c.Text("Recibido por",Right-sw/2,sy+7,8.5,true,Ink,2);c.Text("Nombre, cédula y firma",Right-sw/2,sy+19,8,false,Muted,2);

        // Footer.
        c.Line(M,730,Right,730,Rule,0.6);
        var stamp=VoucherStamp(JsText(First(d["processedAt"],d["updatedAt"],d["createdAt"])));
        c.Text(VoucherCanvas.Fit("Registrado por "+Dash(user)+(stamp.Length>0?" el "+stamp:"")+"  ·  Documento interno, no es un comprobante electrónico.",7,CW-80),M,738,7,false,Muted);
        c.Footer();
        c.Box(0,783,VoucherCanvas.W,9,Wine);
        return c.Build((n,count)=>VoucherCanvas.TextOp("Página "+n+" de "+count,Right,738,7,false,Muted,1));
    }

    // Pago CXP: navy header band with a teal stripe, supplier and payment cards, the invoices paid in a table,
    // the total in a navy box, signatures and a navy footer band.
    static byte[] CxpPaymentPdf(JsonObject p)
    {
        var d=p["document"] as JsonObject??new JsonObject();var company=VoucherCompany(p["companyHeader"] as JsonObject??new JsonObject());
        const string Navy="0.086 0.208 0.392",Teal="0.071 0.541 0.596",TealLight="0.553 0.851 0.878",Soft="0.937 0.953 0.976",Stripe="0.969 0.976 0.988",
            Ink="0.110 0.133 0.180",Muted="0.380 0.420 0.490",Rule="0.835 0.867 0.910",Light="0.792 0.851 0.933",White="1 1 1";
        const double M=42,Right=VoucherCanvas.W-M,CW=Right-M,Bottom=700;
        var c=new VoucherCanvas();
        var number=JsText(First(d["number"],d["id"],d["sequence"]));var currency=Currency(d["currency"]);
        var user=JsText(First(d["user"],d["userName"]));
        var supplier=JsText(First((p["contact"] as JsonObject)?["name"],d["supplierName"]));
        var (state,annulled)=VoucherState(JsText(First(d["state"],d["status"])));
        var invoices=(d["invoiceReferences"] as JsonArray??[]).OfType<JsonObject>().ToList();
        var cents=Math.Round(Num(d["cash"])*100,MidpointRounding.AwayFromZero);
        string Dash(string v)=>v.Trim().Length>0?v.Trim():"-";
        var date=VoucherDay(JsText(First(d["date"],d["paymentDate"])));

        // Header band.
        c.Box(0,0,VoucherCanvas.W,100,Navy);c.Box(0,100,VoucherCanvas.W,4,Teal);
        c.Text(VoucherCanvas.Fit(company.Name,19,CW-200,true),M,28,19,true,White);
        if(company.Details.Length>0)c.Text(VoucherCanvas.Fit(company.Details,8,CW-200),M,54,8,false,Light);
        if(company.Address.Length>0)c.Text(VoucherCanvas.Fit(company.Address,8,CW-200),M,66,8,false,Light);
        c.Text("PAGO A PROVEEDOR",Right,26,8.5,true,TealLight,1);
        c.Text("N.º "+number,Right,40,17,true,White,1);
        c.Text("Fecha "+date,Right,66,8.5,false,Light,1);

        // Title and state.
        c.Text("COMPROBANTE DE PAGO A PROVEEDOR",M,128,13,true,Navy);
        var badgeW=VoucherCanvas.Width(state,7.5,true)+22;
        c.Round(Right-badgeW,125,badgeW,17,8.5,annulled?"0.773 0.157 0.157":Teal);
        c.Text(state,Right-badgeW/2,130,7.5,true,White,2);

        // Supplier and payment cards.
        const double cy=158,ch=112,gap=14;var cw=(CW-gap)/2;
        void Card(double x,string title)
        {
            c.Round(x,cy,cw,ch,7,null,Rule,0.8);
            c.Round(x+14,cy+12,4,12,2,Teal);
            c.Text(title,x+24,cy+14,8,true,Navy);
            c.Line(x+14,cy+32,x+cw-14,cy+32,Rule,0.5);
        }
        Card(M,"PROVEEDOR");
        var names=VoucherCanvas.Wrap(Dash(supplier),11,cw-28,true,3);
        for(var i=0;i<names.Count;i++)c.Text(names[i],M+14,cy+42+i*14,11,true,Ink);
        c.Text("CÉDULA",M+14,cy+ch-34,6.8,true,Muted);
        c.Text(Dash(JsText(d["supplier"])),M+14,cy+ch-23,10,false,Ink);
        var px=M+cw+gap;Card(px,"DATOS DEL PAGO");
        var data=new (string Label,string Value)[]{("Fecha de pago",date),("Referencia",JsText(d["document"])),("Moneda",currency=="USD"?"Dólares (USD)":"Colones (CRC)"),("Salida vinculada",JsText(d["cashOutNumber"])),("Registrado por",user)};
        for(var i=0;i<data.Length;i++)
        {
            var ry=cy+41+i*14;
            c.Text(data[i].Label,px+14,ry,8.5,false,Muted);
            c.Text(VoucherCanvas.Fit(Dash(data[i].Value),8.5,cw-120,true),px+cw-14,ry,8.5,true,Ink,1);
        }

        // Invoices paid: Monto original, Abonos anteriores (active payments made before this one), Este abono and Saldo.
        // Copies saved before these amounts were kept show a dash for them.
        var y=cy+ch+26.0;
        const double cNum=26,cMoney=94;var cDoc=CW-cNum-4*cMoney;
        string[] heads=["MONTO ORIGINAL","ABONOS ANTERIORES","ESTE ABONO","SALDO"];
        static string Plain(double cents)=>Money(cents,"CRC").Replace("CRC ","");
        double Col(int k)=>M+cNum+cDoc+(k+1)*cMoney-10;
        void Head()
        {
            c.Round(M,y,CW,24,5,Navy);
            c.Text("#",M+cNum-8,y+8.5,7.5,true,White,1);
            c.Text("FACTURA / DOCUMENTO",M+cNum+6,y+8.5,7.5,true,White);
            for(var k=0;k<heads.Length;k++)c.Text(heads[k],Col(k),y+8.5,k==2?7.5:6.8,true,k==2?TealLight:White,1);
            y+=24;
        }
        void Footer()
        {
            c.Box(0,766,VoucherCanvas.W,26,Navy);
            var stamp=VoucherStamp(JsText(First(d["processedAt"],d["updatedAt"],d["createdAt"])));
            c.Text(VoucherCanvas.Fit("Registrado por "+Dash(user)+(stamp.Length>0?" el "+stamp:"")+"  ·  Documento interno, no es un comprobante electrónico.",7,CW-80),M,775,7,false,Light);
            c.Footer();
        }
        void Continue()
        {
            Footer();c.NewPage();
            c.Box(0,0,VoucherCanvas.W,44,Navy);c.Box(0,44,VoucherCanvas.W,3,Teal);
            c.Text(VoucherCanvas.Fit(company.Name,12,CW-220,true),M,16,12,true,White);
            c.Text("Pago a proveedor N.º "+number+" (continuación)",Right,17,10,true,White,1);
            y=70;
        }
        c.Text("FACTURAS ABONADAS · "+(currency=="USD"?"DÓLARES (USD)":"COLONES (CRC)"),M,y,8,true,Navy);
        c.Text(invoices.Count==1?"1 factura":invoices.Count+" facturas",Right,y,8,false,Muted,1);
        y+=16;Head();
        const double rowH=21;
        double sumOriginal=0,sumPrevious=0,sumPaid=0,sumBalance=0;var complete=true;
        for(var i=0;i<invoices.Count;i++)
        {
            if(y+rowH>Bottom){Continue();Head();}
            var inv=invoices[i];
            var paid=Math.Round(Num(inv["amount"])*100,MidpointRounding.AwayFromZero);
            var hasOriginal=inv["original"] is not null;
            var original=Math.Round(Num(inv["original"])*100,MidpointRounding.AwayFromZero);
            var previous=Math.Round(Num(inv["previous"])*100,MidpointRounding.AwayFromZero);
            var balance=original-previous-paid;
            if(hasOriginal){sumOriginal+=original;sumPrevious+=previous;sumBalance+=balance;}else complete=false;
            sumPaid+=paid;
            if(i%2==1)c.Box(M,y,CW,rowH,Stripe);
            c.Text((i+1).ToString(CultureInfo.InvariantCulture),M+cNum-8,y+6.5,8.5,false,Muted,1);
            c.Text(VoucherCanvas.Fit(Dash(JsText(inv["number"])),8.5,cDoc-10),M+cNum+6,y+6.5,8.5,false,Ink);
            c.Text(hasOriginal?Plain(original):"-",Col(0),y+6.5,8.5,false,Ink,1);
            c.Text(hasOriginal?Plain(previous):"-",Col(1),y+6.5,8.5,false,Ink,1);
            c.Text(Plain(paid),Col(2),y+6.5,8.5,true,Navy,1);
            c.Text(hasOriginal?Plain(balance):"-",Col(3),y+6.5,8.5,true,Ink,1);
            y+=rowH;c.Line(M,y,Right,y,Rule,0.4);
        }
        if(invoices.Count==0){c.Text("Sin facturas registradas.",M+cNum+6,y+6.5,9,false,Muted);y+=rowH;c.Line(M,y,Right,y,Rule,0.4);}
        else
        {
            if(y+rowH>Bottom){Continue();Head();}
            c.Box(M,y,CW,rowH,Soft);
            c.Text("TOTALES",M+cNum+6,y+6.5,8,true,Navy);
            c.Text(complete?Plain(sumOriginal):"-",Col(0),y+6.5,8.5,true,Ink,1);
            c.Text(complete?Plain(sumPrevious):"-",Col(1),y+6.5,8.5,true,Ink,1);
            c.Text(Plain(sumPaid),Col(2),y+6.5,8.5,true,Navy,1);
            c.Text(complete?Plain(sumBalance):"-",Col(3),y+6.5,8.5,true,Ink,1);
            y+=rowH;c.Line(M,y,Right,y,Navy,0.8);
        }

        // Total and amount in words.
        if(y+70>Bottom)Continue();
        y+=16;
        const double tw=236;
        c.Round(Right-tw,y,tw,50,7,Navy);
        c.Round(Right-tw,y,5,50,2.5,Teal);
        c.Text("TOTAL PAGADO",Right-tw+18,y+10,8,true,TealLight);
        var amount=Money(cents,currency);var size=VoucherCanvas.Width(amount,18,true)<=tw-36?18:14;
        c.Text(amount,Right-14,y+24+(18-size)/2,size,true,White,1);
        c.Text("CANTIDAD EN LETRAS",M,y+6,7,true,Muted);
        var words=VoucherCanvas.Wrap(AmountInWords(cents,currency),9,CW-tw-24,true,3);
        for(var i=0;i<words.Count;i++)c.Text(words[i],M,y+18+i*11.5,9,true,Ink);
        y+=50+22;

        // Comment.
        var comment=JsText(d["comment"]).Trim();
        var commentLines=comment.Length>0?VoucherCanvas.Wrap(comment,9,CW-24,false,5):["Sin comentario."];
        var commentH=26+commentLines.Count*12;
        if(y+commentH>Bottom)Continue();
        c.Round(M,y,CW,commentH,6,Soft);
        c.Text("COMENTARIO",M+12,y+9,7,true,Navy);
        for(var i=0;i<commentLines.Count;i++)c.Text(commentLines[i],M+12,y+21+i*12,9,false,comment.Length>0?Ink:Muted);
        y+=commentH;

        // Signatures, at the bottom of the page.
        if(y+40>Bottom-30)Continue();
        var sy=Math.Max(y+46,Bottom-42);const double sw=220;
        c.Line(M,sy,M+sw,sy,Navy,0.7);c.Line(Right-sw,sy,Right,sy,Navy,0.7);
        c.Text("Elaborado por",M+sw/2,sy+7,8.5,true,Ink,2);c.Text(Dash(user),M+sw/2,sy+19,8,false,Muted,2);
        c.Text("Recibido conforme",Right-sw/2,sy+7,8.5,true,Ink,2);c.Text("Proveedor: nombre, cédula y firma",Right-sw/2,sy+19,8,false,Muted,2);
        Footer();
        return c.Build((n,count)=>VoucherCanvas.TextOp("Página "+n+" de "+count,Right,775,7,false,Light,1));
    }
}
