async function documentMailTables(db){
 await db.batch([
  db.prepare('CREATE TABLE IF NOT EXISTS document_mail_settings(id INTEGER PRIMARY KEY,account TEXT,enabled INTEGER NOT NULL,updated_by TEXT NOT NULL)'),
  db.prepare('CREATE TABLE IF NOT EXISTS document_mail_outbox(id TEXT PRIMARY KEY,kind TEXT NOT NULL,document TEXT NOT NULL,version TEXT NOT NULL,recipients TEXT NOT NULL,account TEXT NOT NULL,state TEXT NOT NULL,attempt TEXT,attempts INTEGER NOT NULL DEFAULT 0,created_at TEXT NOT NULL,updated_at TEXT NOT NULL,error TEXT,author TEXT NOT NULL)')
 ]);
}
function documentMailAddresses(value){
 const list=Array.isArray(value)?value:String(value||'').split(/[,;]/);
 const result=[...new Set(list.map(v=>String(v).trim().toLowerCase()).filter(Boolean))].sort();
 if(!result.length||result.length>10||result.some(v=>v.length>254||! /^[a-z0-9.!#$%&'*+/=?^_`{|}~-]+@[a-z0-9](?:[a-z0-9.-]*[a-z0-9])?\.[a-z]{2,}$/i.test(v)))throw Error('Ingrese de uno a diez correos válidos, separados por coma.');
 return result;
}
async function documentMailConfiguration(db){
 await documentMailTables(db);
 const exists=await db.prepare("SELECT name FROM sqlite_master WHERE type='table' AND name='pos_gmail_accounts'").first();
 const accounts=exists?(await db.prepare('SELECT id,email FROM pos_gmail_accounts ORDER BY email').all()).results:[];
 const saved=await db.prepare('SELECT account,enabled FROM document_mail_settings WHERE id=1').first();
 const account=saved?accounts.find(a=>a.id===saved.account):accounts.length===1?accounts[0]:null;
 return {accounts,account:account?.id||'',email:account?.email||'',enabled:saved?Boolean(saved.enabled):accounts.length===1};
}
async function documentMailSource(db,kind,id){
 const {snapshot}=await readBoxSnapshot(db);let document,version;
 if(kind==='purchase'){
  document=(snapshot.purchases||[]).find(p=>p.id===id);version=document?.modifiedAt||document?.date;
 }else if(kind==='internal-invoice'||kind==='internal-return'){
  document=(await internalDocumentRecords(db)).find(b=>b.number===id&&b.documentKind===(kind==='internal-return'?'return':'invoice'));version=document?.requestDigest||document?.recordedAt;
 }else if(kind==='cxc-receipt'){
  await cxcReceiptTables(db);const row=await db.prepare('SELECT * FROM cxc_receipts WHERE id=?').bind(id).first();document=row?cxcReceiptRow(row):null;version=document?.version;
 }
 if(!document)throw Error('El documento aún no está confirmado en el servidor. No se envió el correo.');
 return {document,version:String(version||'1'),snapshot};
}
function documentMailPresentation(kind,d,snapshot){
 const company=snapshot.companyHeader||{},currency=cxcCurrency(d.currency||d.header?.moneda),money=cents=>new Intl.NumberFormat('es-CR',{style:'currency',currency}).format(cents/100).replace(/₡/g,'CRC ');
 const title=kind==='purchase'?(d.documentKind==='return'?'Devolución de compra':'Compra'):kind==='cxc-receipt'?'Recibo de Cuentas por cobrar':kind==='internal-return'?'Devolución interna':'Factura interna';
 const number=d.number||d.sequence||d.id,lines=[];
 const put=(label,value)=>{if(value!==undefined&&value!==null&&value!=='')lines.push(label+': '+String(value));};
 lines.push(company.tradeName||company.legalName||'POS 365');
 for(const [label,key]of [['Razón social','legalName'],['Cédula','legalId'],['Teléfono','phone'],['Correo','email'],['Dirección','address']])put(label,company[key]);
 lines.push('',title+' '+number);put('Estado',d.state||d.status||'Procesado');
 if(kind==='purchase'){
  put('Proveedor',d.supplier?.name);put('Cédula',d.supplier?.cedula);put('Factura',d.invoice);put('Fecha de factura',d.invoiceDate);put('Fecha de registro',d.systemDate||d.date);put('Bodega',d.warehouse);put('Moneda',currency);put('Condición',d.credit);put('Comentario',d.comment);lines.push('','Detalle de productos');
  for(const [i,l]of (d.lines||[]).entries()){lines.push((i+1)+'. '+(l.code||l.barcode||'')+' · '+(l.name||''));for(const [label,key]of [['Cantidad','quantity'],['Cajas','boxes'],['Cant. por caja','unitsPerBox'],['Lote','lot'],['Costo sin IVA','cost'],['Desc. 1 (%)','discount1'],['Desc. 2 (%)','discount2'],['Tarifa IVA (fracción)','vatRate']])put(label,l[key]);put('Descuento de la línea',money(l.discountCents||0));put('Otros cargos de la línea',money(l.otherChargesCents||0));put('Subtotal neto',money(l.netSubtotalCents??l.subtotalCents??0));put('Impuesto de la línea',money(l.vatCents||0));put('Total de la línea',money(l.totalCents||0));}
  put('Subtotal',money(d.subtotalCents||0));put('Descuento',money(d.discountCents||0));put('Impuesto',money(d.vatCents||0));put('Otros cargos',money(d.otherChargesCents||d.chargesCents||0));put('Total',money(d.totalCents));
 }else if(kind==='cxc-receipt'){
  put('Cliente',d.clientName);put('Cédula',d.identification);put('Fecha',d.date);put('Bodega',d.warehouse);put('Moneda',currency);put('Tipo de cambio',d.rate);put('Referencia',d.reference);put('Tipo de recibo',d.kind);put('Método de pago',d.method);put('Cobrador',d.collector);put('Comentario',d.comment);lines.push('','Aplicación a documentos');
  for(const a of d.allocations||[])lines.push(a.number+' | Original: '+money(a.original)+' | Abono: '+money(a.amount)+' | Saldo después: '+money(a.balanceAfter));
  put('Monto del recibo',money(d.amount));
 }else{
  const h=d.header||{};put('Cliente',h.clienteNombre);put('Cédula',h.cedula);put('Fecha',h.fecha);put('Despacho',h.despacho);put('Bodega',h.bodega);put('Moneda',currency);put('Condición',h.credito);put('Plazo',h.plazo||h.diasCredito);put('Lista de precios',h.listaPrecios||h.lista);put('Marchamo',h.marchamo||h.fob);put('Tipo de cambio',h.cambio);put('Teléfono',h.telefono);put('Correo',h.correo);put('Vendedor',h.vendedor);put('Zona',h.zona);put('Transporte',h.transporte);put('Dirección',h.direccion);put('Comentario',h.comentario);lines.push('','Detalle de productos');
  for(const [i,l]of(d.lines||[]).entries())lines.push((i+1)+'. '+l.code+' · '+l.name+' | Unidades: '+l.units+' | Cajas: '+l.boxes+' | Precio: '+money(Math.round(l.price*100))+' | IVA: '+(l.rate*100)+'%'+(l.includesVAT?' incluido':' adicional')+(l.lot?' | Lote: '+l.lot:''));
  put('Subtotal con impuestos',money(d.gross));put('Descuento adicional',money(d.discount));put('Total',money(d.gross-d.discount));
  for(const t of d.tenders||[])put(t.method,money(t.cents));
 }
 put('Usuario',d.user||d.userName);put('Actualizado',d.updatedAt||d.modifiedAt||d.recordedAt||d.date);
 return {title,number,lines,subject:title+' '+number,filename:'POS365-'+kind+'-'+String(number).replace(/[^A-Za-z0-9_-]/g,'_')+'.pdf'};
}
// Multi-page letter PDF, Spanish WinAnsi text. No browser/CDN is needed for email attachments.
function documentMailPdf(lines){
 const width=value=>[...value].reduce((n,c)=>n+(" ilI.,:;!|'".includes(c)?2.8:'WM@%'.includes(c)?9.6:'ABCDEFGHKNOPQRSTUVXYZ0123456789'.includes(c)?7:5.8),0);
 const flattened=lines.flatMap(value=>String(value).replace(/\r/g,'').split('\n').flatMap(line=>{const out=[];while(width(line)>520){let at=1;while(at<line.length&&width(line.slice(0,at+1))<=520)at++;const space=line.lastIndexOf(' ',at);if(space>0)at=space;out.push(line.slice(0,at));line=line.slice(at).trimStart();}out.push(line);return out;}));
 const hex=value=>Array.from(String(value),c=>(c.charCodeAt(0)<=255?c.charCodeAt(0):c==='–'||c==='—'?45:c==='’'?39:63).toString(16).padStart(2,'0')).join('');
 const pages=[];for(let i=0;i<flattened.length;i+=47)pages.push(flattened.slice(i,i+47));if(!pages.length)pages.push([]);
 const objects=['','<< /Type /Catalog /Pages 2 0 R >>','','<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>'];
 const pageRefs=[];
 for(const [index,page]of pages.entries()){
  const id=objects.length,content=id+1;pageRefs.push(id+' 0 R');
  const stream='0.13 0.27 0.21 rg\nBT /F1 10 Tf 14 TL 40 750 Td\n'+page.map((line,i)=>(i?'T* ':'')+'<'+hex(line)+'> Tj').join('\n')+'\nET\nBT /F1 9 Tf 40 30 Td <'+hex('POS 365 · Página '+(index+1)+' de '+pages.length)+'> Tj ET';
  objects.push('<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> >> /Contents '+content+' 0 R >>','<< /Length '+stream.length+' >>\nstream\n'+stream+'\nendstream');
 }
 objects[2]='<< /Type /Pages /Count '+pages.length+' /Kids ['+pageRefs.join(' ')+'] >>';
 let pdf='%PDF-1.4\n',offsets=[0];for(let i=1;i<objects.length;i++){offsets.push(pdf.length);pdf+=i+' 0 obj\n'+objects[i]+'\nendobj\n';}
 const start=pdf.length;pdf+='xref\n0 '+objects.length+'\n0000000000 65535 f \n'+offsets.slice(1).map(n=>String(n).padStart(10,'0')+' 00000 n \n').join('')+'trailer\n<< /Size '+objects.length+' /Root 1 0 R >>\nstartxref\n'+start+'\n%%EOF';return new TextEncoder().encode(pdf);
}
async function manageDocumentMail(request,env,email,claims){
 const db=env.DB,url=new URL(request.url);await documentMailTables(db);
 if(request.method==='GET'){
  if(url.searchParams.has('history'))return json({history:(await db.prepare('SELECT id,kind,document,version,recipients,state,attempts,updated_at,error FROM document_mail_outbox ORDER BY updated_at DESC LIMIT 200').all()).results});
  return json(await documentMailConfiguration(db));
 }
 if(request.method!=='POST'||request.headers.get('Origin')!==url.origin||request.headers.get('Content-Type')!=='application/json')return json({error:'Solicitud no permitida.'},403);
 const body=await request.json().catch(()=>null);if(!body)return json({error:'Solicitud inválida.'},400);
 const config=await documentMailConfiguration(db);
 if(body.action==='settings'){
  if(typeof body.enabled!=='boolean'||body.enabled&&!config.accounts.some(a=>a.id===body.account))return json({error:'Seleccione una cuenta Gmail guardada en Cargas XML.'},400);
  await db.prepare('INSERT INTO document_mail_settings(id,account,enabled,updated_by) VALUES(1,?,?,?) ON CONFLICT(id) DO UPDATE SET account=excluded.account,enabled=excluded.enabled,updated_by=excluded.updated_by').bind(body.account||null,Number(body.enabled),email).run();return json(await documentMailConfiguration(db));
 }
 if(!['send','pdf'].includes(body.action)||!['purchase','internal-invoice','internal-return','cxc-receipt'].includes(body.kind)||typeof body.id!=='string'||body.id.length>200)return json({error:'Documento inválido.'},400);
 const source=await documentMailSource(db,body.kind,body.id);
 if(body.version!=null&&String(body.version)!==source.version)return json({error:'El documento se modificó. Vuelva a consultarlo antes de enviarlo.'},409);
 const doc=documentMailPresentation(body.kind,source.document,source.snapshot),pdf=documentMailPdf(doc.lines);
 if(body.action==='pdf')return json({filename:doc.filename,pdf:documentMailBase64(pdf)});
 if(!config.enabled||!config.account)return json({state:'not-configured',message:'Documento guardado. Seleccione la cuenta de envío en Cargas XML → Cuentas.'});
 const to=documentMailAddresses(body.to),base=await authDigest(JSON.stringify([body.kind,body.id,source.version,to]));
 if(body.resend&&!/^[a-f0-9-]{36}$/i.test(body.resend))return json({error:'Reenvío inválido.'},400);
 const key=body.resend?await authDigest(base+body.resend):base,now=new Date().toISOString();
 await db.prepare("INSERT OR IGNORE INTO document_mail_outbox(id,kind,document,version,recipients,account,state,created_at,updated_at,author) VALUES(?,?,?,?,?,?,'pending',?,?,?)").bind(key,body.kind,body.id,source.version,JSON.stringify(to),config.account,now,now,email).run();
 let row=await db.prepare('SELECT * FROM document_mail_outbox WHERE id=?').bind(key).first();
 if(row.state==='sent')return json({state:'sent',message:'Gmail ya aceptó este documento para esos destinatarios.'});
 if(row.state==='sending'&&Date.now()-Date.parse(row.updated_at)>180000){await db.prepare("UPDATE document_mail_outbox SET state='uncertain',error=? WHERE id=? AND state='sending' AND updated_at=?").bind('No se pudo confirmar la entrega. Revise Enviados en Gmail antes de reenviar.',key,row.updated_at).run();row=await db.prepare('SELECT * FROM document_mail_outbox WHERE id=?').bind(key).first();}
 if(row.state==='sending'||row.state==='uncertain')return json({state:row.state,message:row.state==='sending'?'El envío sigue en curso. Consulte el estado sin volver a procesar el documento.':'No se pudo confirmar la entrega. Revise Enviados en Gmail antes de reenviar.'});
 const attempt=crypto.randomUUID();await db.prepare("UPDATE document_mail_outbox SET state='sending',attempt=?,attempts=attempts+1,account=?,updated_at=?,error=NULL WHERE id=? AND state IN ('pending','failed')").bind(attempt,config.account,now,key).run();
 row=await db.prepare('SELECT * FROM document_mail_outbox WHERE id=?').bind(key).first();if(row.attempt!==attempt)return json({state:row.state,message:'Otro envío del mismo documento está en curso.'});
 let accepted=false;
 try{
  const login=await savedLogin(config.account,env);
  await sendGmailDocument(login,{key,to,subject:doc.subject,text:'Adjuntamos '+doc.title.toLowerCase()+' '+doc.number+'.\n\n'+doc.lines.filter(Boolean).slice(0,12).join('\n'),filename:doc.filename,pdf});accepted=true;
  await db.prepare("UPDATE document_mail_outbox SET state='sent',updated_at=?,error=NULL WHERE id=? AND attempt=?").bind(new Date().toISOString(),key,attempt).run();
  return json({state:'sent',message:'Documento guardado. Gmail aceptó el correo para su entrega.'});
 }catch(error){
  const unknown=error.uncertain||accepted;const state=unknown?'uncertain':'failed',message=unknown?'No se pudo confirmar la entrega. Revise Enviados en Gmail antes de reenviar.':error.message||'No se pudo enviar el correo.';
  await db.prepare('UPDATE document_mail_outbox SET state=?,updated_at=?,error=? WHERE id=? AND attempt=?').bind(state,new Date().toISOString(),message,key,attempt).run();
  return json({state,message:'Documento guardado. '+message});
 }
}
