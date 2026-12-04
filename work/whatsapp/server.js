// This outbox only reads confirmed documents. It never posts financial or inventory movements.
async function whatsappTables(db){
 await db.batch([
  db.prepare("CREATE TABLE IF NOT EXISTS whatsapp_settings(id INTEGER PRIMARY KEY,enabled INTEGER NOT NULL DEFAULT 0,paused INTEGER NOT NULL DEFAULT 0,types TEXT NOT NULL DEFAULT '{}',version INTEGER NOT NULL DEFAULT 0,connection TEXT NOT NULL DEFAULT 'unconfigured',last_check INTEGER NOT NULL DEFAULT 0,error TEXT NOT NULL DEFAULT '',updated_by TEXT NOT NULL DEFAULT '')"),
  db.prepare("CREATE TABLE IF NOT EXISTS whatsapp_events(id TEXT PRIMARY KEY,kind TEXT NOT NULL,document TEXT NOT NULL,version TEXT NOT NULL,payload TEXT NOT NULL,state TEXT NOT NULL DEFAULT 'ready',author TEXT NOT NULL,created_at INTEGER NOT NULL,UNIQUE(kind,document,version))"),
  db.prepare("CREATE TABLE IF NOT EXISTS whatsapp_jobs(id TEXT PRIMARY KEY,event TEXT NOT NULL,to_phone TEXT NOT NULL,state TEXT NOT NULL,attempt TEXT,attempts INTEGER NOT NULL DEFAULT 0,due INTEGER NOT NULL DEFAULT 0,provider_id TEXT,device TEXT,lease_until INTEGER NOT NULL DEFAULT 0,updated_at INTEGER NOT NULL,created_at INTEGER NOT NULL,error TEXT NOT NULL DEFAULT '',UNIQUE(event,to_phone))"),
  db.prepare("CREATE TABLE IF NOT EXISTS whatsapp_device(id INTEGER PRIMARY KEY,token_hash TEXT NOT NULL,name TEXT NOT NULL,installation TEXT,last_seen INTEGER NOT NULL DEFAULT 0,state TEXT NOT NULL DEFAULT 'disconnected',qr TEXT,qr_expires INTEGER NOT NULL DEFAULT 0)"),
  db.prepare('CREATE INDEX IF NOT EXISTS whatsapp_jobs_pending ON whatsapp_jobs(state,due)'),
  db.prepare('CREATE TABLE IF NOT EXISTS whatsapp_audit(seq INTEGER PRIMARY KEY AUTOINCREMENT,job TEXT NOT NULL,action TEXT NOT NULL,author TEXT NOT NULL,created_at INTEGER NOT NULL)'),
  db.prepare('INSERT OR IGNORE INTO whatsapp_settings(id) VALUES(1)')
 ]);
}
async function whatsappConfiguration(db){
 if(!await db.prepare("SELECT 1 FROM sqlite_master WHERE type='table' AND name='whatsapp_settings'").first())return null;
 return db.prepare('SELECT * FROM whatsapp_settings WHERE id=1').first();
}
const whatsappTypeEnabled=(c,k)=>Boolean(c?.enabled&&JSON.parse(c.types||'{}')[k]);
function whatsappContact(snapshot,kind,d){
 const records=snapshot.contactsState?.records||[];
 const id=kind.startsWith('internal-')?d.header?.clientId:kind==='cxc-receipt'?d.clientId:kind==='cxp-payment'?d.supplier:kind.startsWith('note-')?d.party:kind==='cash-out'?d.supplierId||d.contactId:d.supplier?.id;
 let contact=records.find(c=>String(c.id)===String(id));
 if(!contact&&kind==='cash-out'&&d.identification){const clean=v=>String(v||'').replace(/[\s-]/g,'');const matches=records.filter(c=>clean(c.cedula)===clean(d.identification));if(matches.length===1)contact=matches[0];}
 return contact?{id:String(contact.id),name:contact.name||'',mobile:(contact.fields||[]).find(f=>f[0]==='telefono')?.[1]||'',active:contact.active!==false&&!contact.deleted}: {id:String(id||''),name:d.clientName||d.contactName||d.supplier?.name||d.partyName||'',mobile:'',active:false};
}
const whatsappAnnulled=d=>d?.state==='Anulado'||d?.status==='annulled';
function whatsappNoteKind(d){return 'note-'+(d.type==='cliente'?'client':'supplier')+'-'+(d.noteType==='credito'?'credit':'debit');}
function whatsappPayload(kind,d,snapshot){
 const document=structuredClone(d);delete document.history;delete document.xmlDocument;delete document.originalXml;
 if(kind==='cxp-payment')document.cashOutNumber=snapshot.cashOutEntries?.find(e=>e.id===d.sourceCashOutId)?.sequence||'';
 if(kind==='cxp-payment')document.invoiceReferences=Object.entries(d.allocations||{}).map(([id,amount])=>({number:(snapshot.purchases||[]).find(p=>p.id===id)?.invoice||id,amount}));
 return {document,contact:whatsappContact(snapshot,kind,d),companyHeader:snapshot.companyHeader||{}};
}
function whatsappCancelWrites(db,kind,id,version,guard,bindings){
 // A modified/annulled document supersedes only messages not submitted to WhatsApp.
 return [db.prepare("UPDATE whatsapp_jobs SET state='cancelled',error='Documento modificado o anulado antes del envío.',updated_at=? WHERE state IN ('pending','paused','failed','blocked','leased') AND event IN (SELECT id FROM whatsapp_events WHERE kind=? AND document=? AND version<>?) AND ("+guard+')').bind(Date.now(),kind,id,version,...bindings),db.prepare("UPDATE whatsapp_events SET state='cancelled' WHERE kind=? AND document=? AND version<>? AND state='ready' AND ("+guard+')').bind(kind,id,version,...bindings)];
}
async function whatsappSnapshotWrites(db,base,stage,count,ops,revision,internal){
 const config=await whatsappConfiguration(db);if(!config)return [];
 if(!Array.isArray(ops)||ops.length>8||ops.some(o=>!o||!['purchase','cash-out','cxp-payment'].includes(o.kind)||typeof o.id!=='string'||o.id.length>200))throw Error('Referencia de documento para WhatsApp inválida.');
 if(!ops.length&&!internal)return [];
 if(!config.enabled&&!await db.prepare("SELECT 1 FROM whatsapp_events WHERE state IN ('ready','expanded') LIMIT 1").first())return [];
 const snapshot=await projectWhatsappSnapshot(boxSnapshotStream(db,base,count,stage));
 const entries=ops.map(o=>({kind:o.kind,document:(o.kind==='purchase'?snapshot.purchases:o.kind==='cash-out'?snapshot.cashOutEntries:snapshot.cxpState?.payments)?.find(d=>d.id===o.id)}));
 if(internal)entries.push({kind:internal.documentKind==='return'?'internal-return':'internal-invoice',document:internal});
 // Include the linked cash-out copy only when its own document switch is enabled.
 for(const {kind,document:d}of [...entries])if(d&&['purchase','cxp-payment'].includes(kind)){const cash=snapshot.cashOutEntries?.find(e=>kind==='purchase'?e.sourcePurchaseId===d.id:e.cxpPaymentId===d.id);if(cash&&!entries.some(e=>e.kind==='cash-out'&&e.document?.id===cash.id))entries.push({kind:'cash-out',document:cash});}
 const writes=[],guard='EXISTS(SELECT 1 FROM cedi_head WHERE id=1 AND revision=?)';
 for(let {kind,document:d}of entries){
  if(!d)throw Error('El documento de WhatsApp no corresponde al guardado.');
  if(kind==='purchase'&&d.documentKind==='return')kind='purchase-return';
  const id=String(d.id||d.number),payload=whatsappPayload(kind,d,snapshot),version=await authDigest(JSON.stringify(d)),event=await authDigest(kind+'\n'+id+'\n'+version);
  writes.push(...whatsappCancelWrites(db,kind,id,version,guard,[revision]));
  if(whatsappAnnulled(d)||!whatsappTypeEnabled(config,kind))continue;
  writes.push(db.prepare('INSERT OR IGNORE INTO whatsapp_events(id,kind,document,version,payload,author,created_at) SELECT ?,?,?,?,?,?,? WHERE '+guard).bind(event,kind,id,version,JSON.stringify(payload),d.user||'Documento confirmado',Date.now(),revision));
 }
 return writes;
}
async function whatsappSqlDocumentWrites(db,kind,table,operation,d,snapshot,email){
 const config=await whatsappConfiguration(db);if(!config)return [];
 if(!['commercial_notes','cxc_receipts'].includes(table))throw Error('Origen inválido.');
 const where='last_operation=?',guard='EXISTS(SELECT 1 FROM '+table+' WHERE '+where+')',id=d.id||'';
 const writes=[db.prepare("UPDATE whatsapp_jobs SET state='cancelled',error='Documento modificado o anulado antes del envío.',updated_at=? WHERE state IN ('pending','paused','failed','blocked','leased') AND event IN (SELECT e.id FROM whatsapp_events e JOIN "+table+" d ON e.document=d.id WHERE e.kind=? AND e.version<>CAST(d.version AS TEXT) AND d.last_operation=?)").bind(Date.now(),kind,operation),db.prepare("UPDATE whatsapp_events SET state='cancelled' WHERE state='ready' AND kind=? AND document IN (SELECT id FROM "+table+' WHERE last_operation=?) AND version<>(SELECT CAST(version AS TEXT) FROM '+table+' WHERE last_operation=?)').bind(kind,operation,operation)];
 if(!whatsappAnnulled(d)&&whatsappTypeEnabled(config,kind))writes.push(db.prepare("INSERT OR IGNORE INTO whatsapp_events(id,kind,document,version,payload,author,created_at) SELECT ?||':'||id||':'||version,?,id,CAST(version AS TEXT),json_object('document',json_set(payload,'$.id',id,'$.number',id,'$.version',version),'contact',json(?),'companyHeader',json(?)),?,? FROM "+table+' WHERE '+where).bind(kind,kind,JSON.stringify(whatsappContact(snapshot,kind,d)),JSON.stringify(snapshot.companyHeader||{}),email,Date.now(),operation));
 return writes;
}
function whatsappPresentation(kind,p){
 const d=p.document,snapshot={companyHeader:p.companyHeader},number=String(d.number||d.sequence||d.id);
 if(['internal-invoice','internal-return','cxc-receipt','purchase','purchase-return'].includes(kind))return documentMailPresentation(kind==='purchase-return'?'purchase':kind,d,snapshot);
 const company=p.companyHeader||{},currency=cxcCurrency(d.currency),money=n=>new Intl.NumberFormat('es-CR',{style:'currency',currency}).format(n/100).replace(/₡/g,'CRC '),title=kind==='cxp-payment'?'Pago CXP':kind==='cash-out'?'Control de salidas':(d.noteType==='credito'?'Nota de crédito interna':'Nota de débito interna');
 const lines=[company.tradeName||company.legalName||'POS 365',company.legalName||'', 'Cédula: '+(company.legalId||''),company.address||'',company.phone||'',company.email||'','',title+' '+number];
 const put=(label,value)=>{if(value!==undefined&&value!==null&&value!=='')lines.push(label+': '+value);};
 put('Contacto',p.contact.name);put('Fecha',d.date||d.paymentDate);put('Estado',d.state||d.status);put('Bodega',d.warehouse);put('Moneda',currency);put('Referencia',d.reference||d.document);put('Comentario',d.comment);
 if(kind.startsWith('note-')){put('Tipo',d.noteType==='credito'?'N. CRÉDITO':'N. DÉBITO');put('Destinatario',d.type==='cliente'?'Cliente':'Proveedor');put('Factura vinculada',d.invoiceNumber);put('Motivo',d.reason);put('Plazo',d.term+' días');put('Vencimiento',new Date(Date.parse(d.date)+d.term*86400000).toISOString().slice(0,10));put('Tipo de cambio',d.rate);put('Subtotal',money(d.subtotal));put('Impuesto',money(d.tax));put('Otros cargos',money(d.other));put('Total',money(d.subtotal+d.tax+d.other));}
 else if(kind==='cxp-payment'){lines.push('','Facturas abonadas');for(const a of d.invoiceReferences||[])lines.push(a.number+' · Abono: '+money(Math.round(a.amount*100)));put('Total',money(Math.round(d.cash*100)));put('Salida vinculada',d.cashOutNumber);}
 else {put('Cédula',d.identification);put('Tipo de salida',d.exitType);put('Rubro',d.rubro);put('Monto',money(d.amountCents));put('Compra vinculada',d.purchaseSequence);put('Abono CXP',d.cxpPaymentId);}
 put('Usuario',d.user||d.userName);put('Procesado',d.processedAt||d.updatedAt||d.createdAt);
 return {title,number,lines,filename:'POS365-'+kind+'-'+number.replace(/[^A-Za-z0-9_-]/g,'_')+'.pdf'};
}
async function whatsappExpand(db){
 const events=(await db.prepare("SELECT * FROM whatsapp_events WHERE state='ready' ORDER BY created_at LIMIT 12").all()).results;
 for(const e of events){const p=JSON.parse(e.payload),list=whatsappMobiles(p.contact?.mobile);const error=!p.contact?.active?'El contacto no existe o está inactivo.':!list.phones.length?'El contacto no tiene Celular.':list.invalid.length?'Revise los celulares de Contactos. Hay un número incompleto o inválido.':'';
  const phones=error?['']:list.phones,now=Date.now(),writes=[];
  for(const phone of phones){const id=await authDigest(e.id+'\n'+phone);writes.push(db.prepare("INSERT OR IGNORE INTO whatsapp_jobs(id,event,to_phone,state,created_at,updated_at,error) SELECT ?,?,?,?,?,?,? WHERE EXISTS(SELECT 1 FROM whatsapp_events WHERE id=? AND state='ready')").bind(id,e.id,phone,error?'blocked':'pending',now,now,error,e.id));}
  writes.push(db.prepare("UPDATE whatsapp_events SET state='expanded' WHERE id=? AND state='ready'").bind(e.id));await db.batch(writes);
 }
}
async function whatsappSnapshot(db){
 const head=await db.prepare('SELECT revision,parts FROM cedi_head WHERE id=1').first();if(!head?.parts)return {};
 const snapshot=await projectWhatsappSnapshot(boxSnapshotStream(db,head.revision,head.parts));
 if((await db.prepare('SELECT revision FROM cedi_head WHERE id=1').first())?.revision!==head.revision)throw Error('Los contactos cambiaron. Actualice la consulta.');return snapshot;
}
async function whatsappAudit(db,id,action,author){await db.prepare('INSERT INTO whatsapp_audit(job,action,author,created_at) VALUES(?,?,?,?)').bind(id,action,author,Date.now()).run();}
async function whatsappHousekeeping(db){
 await whatsappExpand(db);
 await db.batch([
  db.prepare("UPDATE whatsapp_jobs SET state='pending',attempt=NULL,device=NULL,lease_until=0 WHERE state='leased' AND lease_until<?").bind(Date.now()),
  db.prepare("UPDATE whatsapp_jobs SET state='uncertain',error='El servicio no confirmó el envío. Se conserva para revisar, sin repetirlo.',updated_at=? WHERE state='sending' AND updated_at<?").bind(Date.now(),Date.now()-180000)
 ]);
}
async function manageWhatsapp(request,env,email){
 const db=env.DB,url=new URL(request.url);await whatsappTables(db);const config=await whatsappConfiguration(db),master=email===masterEmail,device=await db.prepare('SELECT name,last_seen,state,qr,qr_expires FROM whatsapp_device WHERE id=1').first();
 const publicConfig=()=>({configured:!!device,deviceName:device?.name||'',enabled:!!config.enabled,paused:!!config.paused,types:JSON.parse(config.types),version:config.version,connection:!device?'unconfigured':device.last_seen<Date.now()-60000?'offline':device.state,lastCheck:device?.last_seen||0,mayConfigure:master});
 if(request.method==='GET'){
  if(url.searchParams.get('view')==='contacts'){const snapshot=await whatsappSnapshot(db);return json({contacts:(snapshot.contactsState?.records||[]).filter(c=>commercialNoteContact(c,'cliente')).map(c=>({id:String(c.id),name:c.name,code:c.code,phones:whatsappMobiles((c.fields||[]).find(f=>f[0]==='telefono')?.[1]||'')}))});}
  if(url.searchParams.get('view')==='audit')return json({history:(await db.prepare('SELECT action,author,created_at FROM whatsapp_audit WHERE job=? ORDER BY seq DESC LIMIT 100').bind(url.searchParams.get('id')||'').all()).results});
  await whatsappHousekeeping(db);
  const state=url.searchParams.get('state')||'',q=String(url.searchParams.get('q')||'').slice(0,200);
  const rows=(await db.prepare("SELECT j.rowid cursor,j.id,j.state,j.to_phone,j.attempts,j.updated_at,j.created_at,j.error,e.kind,e.document,e.version,json_extract(e.payload,'$.contact.name') contact,json_extract(e.payload,'$.document.number') number,json_extract(e.payload,'$.document.sequence') sequence FROM whatsapp_jobs j JOIN whatsapp_events e ON e.id=j.event WHERE (?='' OR j.state=?) AND (?='' OR instr(lower(e.document||' '||e.payload),lower(?))>0) AND j.rowid<? ORDER BY j.rowid DESC LIMIT 101").bind(state,state,q,q,Number(url.searchParams.get('cursor'))||Number.MAX_SAFE_INTEGER).all()).results;
  const counts=(await db.prepare('SELECT state,COUNT(*) count FROM whatsapp_jobs GROUP BY state').all()).results;
  return json({config:publicConfig(),jobs:rows.slice(0,100),counts,next:rows.length>100?rows[99].cursor:null});
 }
 if(request.method!=='POST'||request.headers.get('Origin')!==url.origin||request.headers.get('Content-Type')!=='application/json')return json({error:'Solicitud no permitida.'},403);
 const body=await request.json().catch(()=>null);if(!body)return json({error:'Solicitud inválida.'},400);
 if(body.action==='settings'){
  if(!master)return json({error:'Solo la cuenta máster puede configurar WhatsApp.'},403);
  if(typeof body.enabled!=='boolean'||typeof body.paused!=='boolean'||!body.types||Object.keys(body.types).some(k=>!whatsappKinds[k]||typeof body.types[k]!=='boolean')||!Number.isSafeInteger(body.version))return json({error:'Revise los tipos de documento y la configuración.'},400);
  const result=await db.prepare('UPDATE whatsapp_settings SET enabled=?,paused=?,types=?,version=version+1,updated_by=? WHERE id=1 AND version=?').bind(Number(body.enabled),Number(body.paused),JSON.stringify(body.types),email,body.version).run();if(!result.meta.changes)return json({error:'Otro usuario cambió la configuración. Actualice antes de guardar.'},409);
  await whatsappAudit(db,'settings','Configuración actualizada',email);return json({ok:true});
 }
 if(body.action==='pair'){
  if(!master||body.confirm!==true)return json({error:'Se requiere la cuenta máster para configurar el servicio alojado.'},403);
  const name=String(body.name||'WhatsApp de POS 365').trim().slice(0,80);if(!name)return json({error:'Ingrese el nombre del servicio.'},400);
  if(await db.prepare("SELECT 1 FROM whatsapp_jobs WHERE state IN ('leased','sending','uncertain','accepted') LIMIT 1").first())return json({error:'Revise los envíos en curso o sin confirmación antes de reemplazar el servicio.'},409);
  const token=Array.from(crypto.getRandomValues(new Uint8Array(32)),b=>b.toString(16).padStart(2,'0')).join('');
  await db.prepare("INSERT INTO whatsapp_device(id,token_hash,name) VALUES(1,?,?) ON CONFLICT(id) DO UPDATE SET token_hash=excluded.token_hash,name=excluded.name,installation=NULL,last_seen=0,state='disconnected',qr=NULL,qr_expires=0").bind(await authDigest(token),name).run();
  await whatsappAudit(db,'device','Nueva clave de conexión del servidor',email);return json({token,server:url.origin,name});
 }
 if(body.action==='connection')return json(publicConfig());
 if(body.action==='qr'){if(!master)return json({error:'Solo la cuenta máster puede vincular WhatsApp.'},403);if(!device||device.qr_expires<=Date.now()||!device.qr)return json({error:'El servicio alojado todavía no tiene un QR disponible. Consulte la conexión y vuelva a intentarlo.'},409);return json({qr:device.qr,expires:device.qr_expires});}
 if(['process','check'].includes(body.action)){await whatsappHousekeeping(db);return json({ok:true,connection:publicConfig().connection});}
 if(body.action==='test'){
  if(!master)return json({error:'Solo la cuenta máster puede enviar pruebas.'},403);
  if(!config.enabled||config.paused)return json({error:'Active WhatsApp y reanude la cola antes de enviar la prueba.'},409);
  if(!/^[a-f0-9-]{36}$/i.test(body.operation||''))return json({error:'Prueba inválida.'},400);
  const snapshot=await whatsappSnapshot(db),contact=(snapshot.contactsState?.records||[]).find(c=>String(c.id)===body.contactId&&commercialNoteContact(c,'cliente'));if(!contact)return json({error:'Seleccione un cliente activo de Contactos.'},400);
  const p={document:{id:'Prueba',number:'Prueba'},contact:whatsappContact(snapshot,'cxc-receipt',{clientId:contact.id}),companyHeader:snapshot.companyHeader};const mobiles=whatsappMobiles(p.contact.mobile);if(!mobiles.phones.length||mobiles.invalid.length)return json({error:'Revise Celular en Contactos antes de enviar la prueba.'},400);
  const id='test:'+email+':'+body.operation;await db.prepare("INSERT OR IGNORE INTO whatsapp_events(id,kind,document,version,payload,author,created_at) VALUES(?,'test','Prueba',?,?,?,?)").bind(id,body.operation,JSON.stringify(p),email,Date.now()).run();await whatsappExpand(db);await whatsappAudit(db,id,'Prueba solicitada',email);return json({ok:true});
 }
 if(!['pause','resume','retry','cancel','clear','pdf'].includes(body.action))return json({error:'Acción inválida.'},400);
 if(body.action==='clear'){
  if(!master||body.confirm!==true)return json({error:'Confirme la limpieza con la cuenta máster.'},403);
  await db.batch([db.prepare("INSERT INTO whatsapp_audit(job,action,author,created_at) SELECT id,'Pendiente cancelado al limpiar cola',?,? FROM whatsapp_jobs WHERE state IN ('pending','paused','failed','blocked','leased')").bind(email,Date.now()),db.prepare("UPDATE whatsapp_jobs SET state='cancelled',error='Cancelado al limpiar cola',updated_at=? WHERE state IN ('pending','paused','failed','blocked','leased')").bind(Date.now()),db.prepare("UPDATE whatsapp_events SET state='cancelled' WHERE state='ready'")]);return json({ok:true});
 }
 const j=await db.prepare('SELECT j.*,e.kind,e.payload FROM whatsapp_jobs j JOIN whatsapp_events e ON e.id=j.event WHERE j.id=?').bind(body.id||'').first();if(!j)return json({error:'No se encontró el envío.'},404);
 if(body.action==='pdf'){if(j.kind==='test')return json({error:'La prueba es un mensaje de texto.'},400);const doc=whatsappPresentation(j.kind,JSON.parse(j.payload));return json({filename:doc.filename,pdf:documentMailBase64(documentMailPdf(doc.lines))});}
 if(!master)return json({error:'Solo la cuenta máster puede administrar la cola.'},403);
 const actions={pause:{from:['pending','leased'],to:'paused'},resume:{from:['paused'],to:'pending'},retry:{from:['failed','blocked'],to:'pending'},cancel:{from:['pending','paused','failed','blocked','leased'],to:'cancelled'}},action=actions[body.action];
 if(!action.from.includes(j.state))return json({error:'Este envío ya está en curso o sin confirmación. Revise su estado; no se repetirá automáticamente.'},409);
 if(body.action==='retry'&&j.state==='blocked'){
  const snapshot=await whatsappSnapshot(db),p=JSON.parse(j.payload),contact=(snapshot.contactsState?.records||[]).find(c=>String(c.id)===p.contact.id);if(!contact)return json({error:'Corrija el contacto antes de reintentar.'},400);p.contact={...p.contact,name:contact.name,mobile:(contact.fields||[]).find(f=>f[0]==='telefono')?.[1]||'',active:contact.active!==false&&!contact.deleted};const mobiles=whatsappMobiles(p.contact.mobile);if(!p.contact.active||!mobiles.phones.length||mobiles.invalid.length)return json({error:'Revise Celular y el estado de Contactos.'},400);
  await db.batch([db.prepare("UPDATE whatsapp_events SET payload=?,state='ready' WHERE id=? AND EXISTS(SELECT 1 FROM whatsapp_jobs WHERE id=? AND state='blocked')").bind(JSON.stringify(p),j.event,j.id),db.prepare("UPDATE whatsapp_jobs SET state='cancelled',error='Celular corregido; se generó el envío válido.',updated_at=? WHERE id=? AND state='blocked'").bind(Date.now(),j.id)]);await whatsappExpand(db);
 }else await db.prepare('UPDATE whatsapp_jobs SET state=?,due=0,updated_at=?,error=? WHERE id=? AND state=?').bind(action.to,Date.now(),body.action==='cancel'?'Cancelado por el usuario.':'',j.id,j.state).run();
 await whatsappAudit(db,j.id,body.action,email);return json({ok:true});
}
// The hosted sender has a restricted credential: it can only claim queued documents and report delivery.
// It cannot create, change, delete or pay any business document.
async function whatsappDeviceRequest(request,env){
 if(request.method!=='POST'||request.headers.get('Content-Type')!=='application/json')return json({},403);
 const token=(request.headers.get('Authorization')||'').replace(/^Bearer /,'');if(!/^[a-f0-9]{64}$/.test(token))return json({},403);
 const db=env.DB;if(!await whatsappConfiguration(db))return json({},403);
 const device=await db.prepare('SELECT * FROM whatsapp_device WHERE id=1 AND token_hash=?').bind(await authDigest(token)).first();if(!device)return json({},403);
 const body=await request.json().catch(()=>null);if(!body||! /^[a-f0-9-]{36}$/i.test(body.installation||''))return json({},400);
 await db.prepare('UPDATE whatsapp_device SET installation=? WHERE id=1 AND installation IS NULL AND token_hash=?').bind(body.installation,device.token_hash).run();
 if((await db.prepare('SELECT installation FROM whatsapp_device WHERE id=1').first())?.installation!==body.installation)return json({error:'Esta clave ya está vinculada a otra instalación.'},409);
 const config=await whatsappConfiguration(db);
 if(body.action==='heartbeat'){
  if(!['ready','qr','connecting','disconnected','auth-failed'].includes(body.state)||body.qr&&(!/^data:image\/png;base64,[A-Za-z0-9+/]+=*$/.test(body.qr)||body.qr.length>300000))return json({},400);
  await db.prepare('UPDATE whatsapp_device SET state=?,last_seen=?,qr=?,qr_expires=? WHERE id=1 AND token_hash=? AND installation=?').bind(body.state,Date.now(),body.state==='qr'?body.qr||null:null,body.state==='qr'&&body.qr?Date.now()+Math.min(Math.max(Number(body.qrTtl)||0,0),40000):0,device.token_hash,body.installation).run();return json({ok:true,enabled:!!config.enabled,paused:!!config.paused});
 }
 if(body.action==='recover'){
  // Restore delivery tracking after a diskless sender restarts; never returns documents or phones.
  const after=typeof body.after==='string'&&body.after.length<=200?body.after:'';
  const rows=(await db.prepare("SELECT id,attempt,state,provider_id FROM whatsapp_jobs WHERE device=? AND id>? AND state IN ('accepted','sent','uncertain') AND provider_id IS NOT NULL ORDER BY id LIMIT 100").bind(body.installation,after).all()).results;
  return json({jobs:rows.map(j=>({id:j.id,attempt:j.attempt,state:j.state,messageId:j.provider_id})),next:rows.length===100?rows.at(-1).id:null});
 }
 if(body.action==='claim'){
  await whatsappHousekeeping(db);if(!config.enabled||config.paused||device.state!=='ready'||device.last_seen<Date.now()-60000)return json({job:null});
  const rows=(await db.prepare("SELECT j.*,e.kind,e.payload FROM whatsapp_jobs j JOIN whatsapp_events e ON e.id=j.event WHERE j.state='pending' AND j.due<=? AND e.state='expanded' ORDER BY j.created_at LIMIT 30").bind(Date.now()).all()).results;
  for(const j of rows){if(j.kind!=='test'&&!whatsappTypeEnabled(config,j.kind))continue;
   const p=JSON.parse(j.payload),doc=j.kind==='test'?null:whatsappPresentation(j.kind,p),pdf=doc?documentMailBase64(documentMailPdf(doc.lines)):null;
   if(pdf&&pdf.length>10000000){await db.prepare("UPDATE whatsapp_jobs SET state='failed',error='El PDF excede el tamaño permitido.',updated_at=? WHERE id=? AND state='pending'").bind(Date.now(),j.id).run();continue;}
   const attempt=crypto.randomUUID(),claimed=await db.prepare("UPDATE whatsapp_jobs SET state='leased',attempt=?,device=?,lease_until=?,updated_at=? WHERE id=? AND state='pending' AND EXISTS(SELECT 1 FROM whatsapp_settings WHERE id=1 AND enabled=1 AND paused=0 AND version=?)").bind(attempt,body.installation,Date.now()+60000,Date.now(),j.id,config.version).run();if(!claimed.meta.changes)continue;
   return json({job:{id:j.id,attempt,to:j.to_phone,kind:j.kind,filename:doc?.filename,pdf,text:doc?doc.title+' '+doc.number+' · POS 365':'Prueba de envío WhatsApp — POS 365.'}});
  }return json({job:null});
 }
 const job=await db.prepare('SELECT j.*,e.kind FROM whatsapp_jobs j JOIN whatsapp_events e ON e.id=j.event WHERE j.id=? AND j.attempt=? AND j.device=?').bind(body.id||'',body.attempt||'',body.installation).first();if(!job)return json({error:'El envío ya no está asignado a esta instalación.'},409);
 if(body.action==='begin'){
  if(job.state==='sending')return json({ok:true});
  if(!config.enabled||config.paused||(job.kind!=='test'&&!whatsappTypeEnabled(config,job.kind)))return json({error:'El envío está pausado.'},409);
  const result=await db.prepare("UPDATE whatsapp_jobs SET state='sending',attempts=attempts+1,updated_at=? WHERE id=? AND attempt=? AND device=? AND state='leased' AND lease_until>=?").bind(Date.now(),job.id,job.attempt,body.installation,Date.now()).run();return result.meta.changes?json({ok:true}):json({error:'El envío fue cancelado, pausado o reasignado.'},409);
 }
 if(body.action==='status')return json({state:job.state});
 if(body.action==='report'){
  const rank={sending:0,uncertain:1,failed:1,accepted:2,sent:3,delivered:4};
  if(!['accepted','sent','delivered','uncertain','failed'].includes(body.state)||!['sending','uncertain','failed','accepted','sent','delivered'].includes(job.state))return json({},409);
  if(body.state==='failed'&&job.state!=='sending'&&job.state!=='failed')return json({},409);
  if((rank[job.state]||0)>(rank[body.state]||0))return json({ok:true});
  const providerId=typeof body.messageId==='string'&&body.messageId.length<=250?body.messageId:job.provider_id;
  const error=body.state==='uncertain'?'El envío no tiene confirmación. No se repetirá automáticamente.':body.state==='failed'?'El servicio confirmó que el documento no se envió. Revise el celular o la conexión.':'';
  await db.prepare('UPDATE whatsapp_jobs SET state=?,provider_id=?,error=?,updated_at=? WHERE id=? AND attempt=? AND device=? AND state=?').bind(body.state,providerId,error,Date.now(),job.id,job.attempt,body.installation,job.state).run();return json({ok:true});
 }
 return json({},400);
}
