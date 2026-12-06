// Cargas XML · Artículos del XML: the same table on screen, in Excel and in the PDF. Every amount with 2 decimals;
// codes, CABYS and the line number as text. IVA % shows only the IVA of the line (codes 01 IVA, 07 IVA cálculo
// especial, 08 IVA bienes usados); other taxes (selectivo, bebidas, etc.) stay in Impuesto neto.
const XML_IVA_CODES=['01','07','08'];
function xmlLineIva(l){const t=(l.taxes||[]).find(t=>XML_IVA_CODES.includes(String(t.code||'').padStart(2,'0')));const n=t?Number(t.rate):0;return Number.isFinite(n)?n:0;}
function xmlLinesTable(lines){
 const max=Math.max(1,...lines.map(l=>(l.codes||[]).length));
 const num=v=>{const n=Number(v);return Number.isFinite(n)?n:0;};
 const header=['Línea',...Array.from({length:max},(_,i)=>'Código '+(i+1)),'Nombre del producto','Cantidad','Unidad','Costo unitario','CABYS','IVA %','Subtotal bruto','Descuento','Descuento efectivo (%)','Subtotal neto','Impuesto neto','Total línea'];
 const rows=lines.map(l=>{const discount=(l.discount||[]).reduce((a,v)=>a+num(v),0),gross=num(l.gross);
  return [String(l.number??''),...Array.from({length:max},(_,i)=>l.codes?.[i]?String(l.codes[i].code??''):''),String(l.name??''),num(l.quantity),String(l.unit??''),num(l.cost),String(l.cabys??''),xmlLineIva(l),gross,discount,gross>0?discount/gross*100:0,num(l.net),num(l.netTax),num(l.total)];});
 // Columns with text: line, codes, name, unit, CABYS. The rest are numbers.
 const text=new Set([0,...Array.from({length:max},(_,i)=>i+1),max+1,max+3,max+5]);
 return {header,rows,max,text};
}
const xmlFixed=v=>typeof v==='number'?v.toFixed(2):v;
const XML_TYPES={FacturaElectronica:'Factura electrónica',NotaCreditoElectronica:'Nota de crédito electrónica',NotaDebitoElectronica:'Nota de débito electrónica',TiqueteElectronico:'Tiquete electrónico',FacturaElectronicaCompra:'Factura electrónica de compra',FacturaElectronicaExportacion:'Factura electrónica de exportación'};
const XML_CONDITIONS={'01':'Contado','02':'Crédito','03':'Consignación','04':'Apartado','05':'Arrendamiento con opción de compra','06':'Arrendamiento en función financiera','07':'Cobro a favor de un tercero','08':'Servicios prestados al Estado','09':'Pago de servicios prestados al Estado','10':'Venta a crédito en IVA hasta 90 días','11':'Pago de venta a crédito en IVA hasta 90 días','99':'Otros'};
const XML_PAYMENTS={'01':'Efectivo','02':'Tarjeta','03':'Cheque','04':'Transferencia o depósito bancario','05':'Recaudado por terceros','06':'SINPE Móvil','07':'Plataforma digital','99':'Otros'};
function xmlDay(v){const m=/^(\d{4})-(\d{2})-(\d{2})/.exec(String(v||''));return m?m[3]+'/'+m[2]+'/'+m[1]:String(v||'');}
function xmlDownload(bytes,filename,type){const url=URL.createObjectURL(new Blob([bytes],{type}));const a=window.document.createElement('a');a.href=url;a.download=filename;window.document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),30000);}
async function xmlLinesExcel(d,lines){
 const t=xmlLinesTable(lines);
 const money=t.header.map((_,c)=>c).filter(c=>!t.text.has(c));
 const widths=t.header.map((_,c)=>c===0?8:c<=t.max?18:c===t.max+1?45:c===t.max+3?10:c===t.max+5?16:15);
 const bytes=await buildCediWorkbook([{name:'Artículos del XML',data:[t.header,...t.rows],money,textColumns:[...t.text],widths}]);
 xmlDownload(bytes,'POS365-articulos-XML-'+d.key+'.xlsx','application/vnd.openxmlformats-officedocument.spreadsheetml.sheet');
}
// Letter landscape PDF with Helvetica (WinAnsi): issuer, receiver, terms, the table and the totals of the XML.
function xmlLinesPdf(h,lines){
 const W=792,H=612,M=28,t=xmlLinesTable(lines);
 const clean=v=>String(v??'').replace(/[\r\n\t]/g,' ').replace(/[‐-―]/g,'-').replace(/[^\x20-\xff]/g,'?');
 const esc=v=>v.replace(/[\\()]/g,'\\$&');
 const cw=c=>" ilI.,:;!|'".includes(c)?.28:'mwMW@%'.includes(c)?.83:'0123456789'.includes(c)?.556:'ABCDEFGHKNOPQRSTUVXYZ'.includes(c)?.67:.52;
 const width=(v,size,bold)=>[...clean(v)].reduce((n,c)=>n+cw(c),0)*size*(bold?1.06:1);
 const wrap=(v,size,max,bold)=>{const out=[];let line='';for(const word of clean(v).split(/\s+/).filter(Boolean)){const next=line?line+' '+word:word;if(width(next,size,bold)<=max){line=next;continue;}if(line)out.push(line);line='';for(const ch of word){if(width(line+ch,size,bold)>max){out.push(line);line='';}line+=ch;}}if(line||!out.length)out.push(line);return out;};
 const pages=[];let ops=[],y=0,page=0;
 const text=(v,x,top,size=8,bold=false,right=false)=>{const s=clean(v);ops.push('BT /'+(bold?'F2':'F1')+' '+size+' Tf 0.12 0.23 0.18 rg 1 0 0 1 '+(right?x-width(s,size,bold):x).toFixed(2)+' '+(H-top-size).toFixed(2)+' Tm ('+esc(s)+') Tj ET');};
 const rule=(top,x1=M,x2=W-M)=>ops.push('0.8 0.86 0.81 RG 0.5 w '+x1+' '+(H-top).toFixed(2)+' m '+x2+' '+(H-top).toFixed(2)+' l S');
 const fill=(x,top,w,hgt)=>ops.push('0.93 0.96 0.93 rg '+x+' '+(H-top-hgt).toFixed(2)+' '+w+' '+hgt+' re f');
 const kind=XML_TYPES[h.type]||h.type;
 // PDF columns (736 pt wide): all the codes of a line together in one column.
 const cols=[['Línea',24,1,r=>r[0]],['Código',62,0,r=>r.slice(1,t.max+1).filter(Boolean).join(' / ')],['Nombre del producto',140,0,r=>r[t.max+1]],['Cantidad',40,1,r=>xmlFixed(r[t.max+2])],['Unidad',28,0,r=>r[t.max+3]],['Costo unit.',52,1,r=>xmlFixed(r[t.max+4])],['CABYS',62,0,r=>r[t.max+5]],['IVA %',30,1,r=>xmlFixed(r[t.max+6])],['Subt. bruto',56,1,r=>xmlFixed(r[t.max+7])],['Descuento',46,1,r=>xmlFixed(r[t.max+8])],['Desc. %',36,1,r=>xmlFixed(r[t.max+9])],['Subt. neto',56,1,r=>xmlFixed(r[t.max+10])],['Imp. neto',48,1,r=>xmlFixed(r[t.max+11])],['Total línea',56,1,r=>xmlFixed(r[t.max+12])]];
 const tableHead=()=>{fill(M,y,W-2*M,16);let x=M;for(const [title,w,right] of cols){text(title,right?x+w-3:x+3,y+4,7,true,right);x+=w;}y+=18;};
 const begin=()=>{page++;y=M;
  if(page>1){text('POS 365 | ARTÍCULOS DEL XML | '+kind+' '+h.consecutive+' (continuación)',M,y,9,true);y+=18;tableHead();return;}
  text('POS 365 | ARTÍCULOS DEL XML',M,y,15,true);y+=22;
  text(kind+' '+(h.consecutive||'')+'   |   Fecha: '+xmlDay(h.date)+'   |   Estado SQL: '+h.status+'   |   Hacienda: '+h.hacienda,M,y,9,true);y+=13;
  text('Clave: '+h.key,M,y,8);y+=16;
  // Emisor and Receptor side by side.
  const boxW=(W-2*M-12)/2,top=y;let bottom=y;
  for(const [title,p,x] of [['EMISOR',h.issuer,M],['RECEPTOR',h.receiver,M+boxW+12]]){
   let yy=top;fill(x,yy,boxW,14);text(title,x+4,yy+3,8,true);yy+=18;
   for(const [label,value] of [['Nombre',p.name],['Nombre comercial',p.commercialName],['Cédula',p.id],['Teléfono',p.phone],['Correo',p.email],['Dirección',p.address]]){
    if(!value)continue;const ls=wrap(label+': '+value,8,boxW-8);for(const l of ls){text(l,x+4,yy,8);yy+=11;}
   }
   bottom=Math.max(bottom,yy);
  }
  y=bottom+4;
  const pay=(h.payments||[]).map(c=>XML_PAYMENTS[c]||c).join(', ');
  const terms=['Condición de venta: '+(XML_CONDITIONS[h.condition]||h.condition||'No indicada'),h.term?'Plazo: '+h.term+' días':'','Medio de pago: '+(pay||'No indicado'),'Moneda: '+(h.currency||'CRC'),h.exchangeRate?'Tipo de cambio: '+h.exchangeRate:'',h.activity?'Actividad: '+h.activity:''].filter(Boolean).join('   |   ');
  for(const l of wrap(terms,8,W-2*M)){text(l,M,y,8);y+=11;}
  y+=6;tableHead();
 };
 const finish=()=>{rule(578);text('POS 365 | Cargas XML | Valores originales del XML; la firma y la aceptación de Hacienda no se han verificado.',M,584,7);text('Página '+page+' de {PAGES}',W-M,584,7,false,true);pages.push(ops.join('\n'));ops=[];};
 begin();
 for(const r of t.rows){
  const cells=cols.map(([,w,right,get])=>right?[clean(get(r))]:wrap(get(r),7,w-6));
  const hgt=Math.max(...cells.map(c=>c.length))*9+4;
  if(y+hgt>570){finish();begin();}
  let x=M;cells.forEach((c,i)=>{const [,w,right]=cols[i];c.forEach((l,k)=>text(l,right?x+w-3:x+3,y+2+k*9,7,false,right));x+=w;});
  y+=hgt;rule(y);
 }
 // Totals of the XML (ResumenFactura).
 const tt=h.totals||{},f=v=>v===''||v==null?'0.00':Number(v).toFixed(2);
 const totals=[['Subtotal bruto',tt.gross],['Descuentos',tt.discount],['Subtotal neto',tt.net],['Impuestos',tt.tax],['Otros cargos',tt.other],['Total '+(h.currency||'CRC'),tt.total]];
 if(y+totals.length*13+12>570){finish();begin();}
 y+=10;totals.forEach(([label,value],i)=>{const last=i===totals.length-1;text(label,W-M-200,y,last?9:8,last);text(f(value),W-M,y,last?9:8,last,true);y+=13;});
 finish();
 // Assemble: catalog, pages, two fonts, then one page object and one content stream per page.
 const objects=[];const add=s=>{objects.push(s);return objects.length;};
 add('<< /Type /Catalog /Pages 2 0 R >>');add('');
 add('<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>');add('<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>');
 const kids=[];
 for(const content of pages){const body=content.replaceAll('{PAGES}',String(pages.length));const stream=add('<< /Length '+body.length+' >>\nstream\n'+body+'\nendstream');kids.push(add('<< /Type /Page /Parent 2 0 R /MediaBox [0 0 '+W+' '+H+'] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents '+stream+' 0 R >>'));}
 objects[1]='<< /Type /Pages /Kids ['+kids.map(k=>k+' 0 R').join(' ')+'] /Count '+kids.length+' >>';
 let out='%PDF-1.4\n%\xe2\xe3\xcf\xd3\n';const offsets=[];
 objects.forEach((o,i)=>{offsets.push(out.length);out+=(i+1)+' 0 obj\n'+o+'\nendobj\n';});
 const xref=out.length;
 out+='xref\n0 '+(objects.length+1)+'\n0000000000 65535 f \n'+offsets.map(o=>String(o).padStart(10,'0')+' 00000 n \n').join('')+'trailer\n<< /Size '+(objects.length+1)+' /Root 1 0 R >>\nstartxref\n'+xref+'\n%%EOF';
 return Uint8Array.from(out,ch=>ch.charCodeAt(0)&255);
}
// In-page question (Firefox and Safari can silence window.confirm for a site, which made Desactivar do nothing).
// Resolves true with Sí; false with No, Esc or closing. Without a cancel text it is a notice with one button.
function xmlAsk(title,text,ok='Sí',cancel='No'){
 return new Promise(resolve=>{
  const dialog=window.document.createElement('dialog');dialog.className='cabys-dialog';dialog.setAttribute('aria-labelledby','xml-ask-title');dialog.style.maxWidth='520px';
  dialog.innerHTML='<h3 id="xml-ask-title" style="margin-top:0"></h3><p style="white-space:pre-line;overflow-wrap:anywhere"></p><div style="display:flex;gap:8px;justify-content:flex-end"></div>';
  dialog.querySelector('h3').textContent=title;dialog.querySelector('p').textContent=text;
  const row=dialog.querySelector('div');let answer=false;
  const add=(label,value)=>{const b=window.document.createElement('button');b.type='button';b.textContent=label;b.onclick=()=>{answer=value;dialog.close();};row.append(b);return b;};
  if(cancel)add(cancel,false);const yes=add(ok,true);
  dialog.addEventListener('close',()=>{dialog.remove();resolve(answer);});
  (window.document.querySelector('dialog[open]')||window.document.body).append(dialog);dialog.showModal();yes.focus();
 });
}
async function xmlLinesPdfDownload(d,lines){
 const r=await fetch('/api/purchases/inbox/'+encodeURIComponent(d.key)+'/header',{cache:'no-store'});const h=await r.json().catch(()=>({}));if(!r.ok)throw Error(h.error||'HTTP '+r.status);
 xmlDownload(xmlLinesPdf(h,lines),'POS365-articulos-XML-'+d.key+'.pdf','application/pdf');
}
