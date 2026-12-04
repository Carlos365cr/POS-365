// Receipts are independent CXC documents. Original invoices are never rewritten.
async function cxcReceiptTables(db){
 await db.batch([
  db.prepare('CREATE TABLE IF NOT EXISTS cxc_receipts(seq INTEGER PRIMARY KEY CHECK(seq BETWEEN 1 AND 9999999),id TEXT NOT NULL UNIQUE,version INTEGER NOT NULL,payload TEXT NOT NULL,last_operation TEXT NOT NULL UNIQUE)'),
  db.prepare('CREATE TABLE IF NOT EXISTS cxc_receipt_history(id TEXT NOT NULL,version INTEGER NOT NULL,payload TEXT NOT NULL,PRIMARY KEY(id,version))'),
  db.prepare('CREATE TABLE IF NOT EXISTS cxc_receipt_operations(id TEXT PRIMARY KEY,author TEXT NOT NULL,request TEXT NOT NULL,response TEXT NOT NULL)'),
  db.prepare('CREATE TABLE IF NOT EXISTS cxc_receipt_gate(id INTEGER PRIMARY KEY,revision INTEGER NOT NULL,operation TEXT)'),
  db.prepare('INSERT OR IGNORE INTO cxc_receipt_gate(id,revision) VALUES(1,0)')
 ]);
}
const cxcCurrency=value=>['USD','Dólar'].includes(value)?'USD':'CRC';
const cxcField=(c,name)=>c.fields?.find(f=>f[0]===name)?.[1]||'';
const cxcReceiptRow=row=>({...JSON.parse(row.payload),id:row.id,number:row.id,version:row.version});
async function cxcReceiptRecords(db){await cxcReceiptTables(db);return (await db.prepare('SELECT * FROM cxc_receipts ORDER BY seq DESC').all()).results.map(cxcReceiptRow);}
async function cxcReceiptLedger(db){return (await cxcReceiptRecords(db)).map(r=>({note:r.id,account:'CXC',party:r.clientId,partyName:r.clientName,currency:r.currency,reference:r.reference||r.id,amount:r.state==='Anulado'?0:-r.amount,originalAmount:-r.amount,state:r.state,source:'Recibo CXC',date:r.date,user:r.user}));}
async function cxcReceiptContext(db,exclude=''){
 await cxcReceiptTables(db);await commercialNoteTables(db);
 const gate=await db.prepare('SELECT revision FROM cxc_receipt_gate WHERE id=1').first();
 const {snapshot,revision}=await readBoxSnapshot(db),receipts=await cxcReceiptRecords(db);
 const contacts=(snapshot.contactsState?.records||[]).filter(c=>commercialNoteContact(c,'cliente'));
 const clients=contacts.map(c=>({id:String(c.id),code:c.code||'',name:c.name||c.code||'',cedula:c.cedula||'',phone:cxcField(c,'telefono'),email:cxcField(c,'correo'),collector:cxcField(c,'cobrador')}));
 const invoices=[],internal=await internalDocumentRecords(db);
 for(const bill of internal){
  if(bill.inventoryPostingVersion!==1||bill.header?.credito!=='Crédito'||bill.documentKind==='return'||bill.status==='annulled')continue;
  const amount=bill.gross-bill.discount;if(!Number.isSafeInteger(amount)||amount<=0)continue;
  const date=(bill.header.fecha||bill.recordedAt||'').slice(0,10),term=parseInt(bill.header.plazo||bill.header.diasCredito||'0',10)||0;
  invoices.push({id:'internal:'+bill.number,number:bill.number,clientId:String(bill.header.clientId),currency:cxcCurrency(bill.header.moneda),date,due:cxcReceiptDate(date)?new Date(Date.parse(date)+term*86400000).toISOString().slice(0,10):'',warehouse:bill.header.bodega,original:amount,opening:amount,source:'Facturación interna'});
 }
 // Explicit imported balances are kept separate from newly posted internal invoices.
 for(const contact of contacts){const seen=new Set();for(const b of contact.pendingInvoices||[]){
  const key=String(b.id||b.account||'');if(!key||seen.has(key)||!Number.isSafeInteger(b.original)||!Number.isSafeInteger(b.balance)||b.balance<0)continue;seen.add(key);
  if(invoices.some(i=>i.clientId===String(contact.id)&&i.number===String(b.account)))continue;
  invoices.push({id:'legacy:'+contact.id+':'+key,number:String(b.account||key),clientId:String(contact.id),currency:cxcCurrency(b.currency),date:b.date||'',due:b.due||'',warehouse:b.warehouse||'',original:b.original,opening:b.balance,source:'Saldo registrado'});
 }}
 for(const bill of invoices){bill.paid=receipts.filter(r=>r.id!==exclude&&r.state==='Activa').reduce((sum,r)=>sum+(r.allocations||[]).filter(a=>a.invoice===bill.id).reduce((s,a)=>s+a.amount,0),0);bill.balance=bill.opening-bill.paid;}
 const notes=(await db.prepare("SELECT party,currency,SUM(amount) amount FROM commercial_note_ledger WHERE account='CXC' GROUP BY party,currency").all()).results;
 const balances=[];
 for(const contact of contacts)for(const currency of ['CRC','USD']){
  const legacy=invoices.filter(i=>i.clientId===String(contact.id)&&i.currency===currency&&i.source==='Saldo registrado');
  const raw=currency==='CRC'?cxcField(contact,'saldoCliente'):cxcField(contact,'saldoClienteUSD');
  const explicit=raw!==''&&Number.isFinite(Number(raw))?Math.round(Number(raw)*100):null;
  const opening=explicit??legacy.reduce((s,i)=>s+i.opening,0);
  const documents=internal.filter(b=>b.inventoryPostingVersion===1&&b.status!=='annulled'&&b.header?.credito==='Crédito'&&String(b.header.clientId)===String(contact.id)&&cxcCurrency(b.header.moneda)===currency).reduce((s,b)=>s+b.gross-b.discount,0);
  const adjustment=notes.find(n=>n.party===String(contact.id)&&n.currency===currency)?.amount||0;
  const paid=receipts.filter(r=>r.state==='Activa'&&r.clientId===String(contact.id)&&r.currency===currency).reduce((s,r)=>s+r.amount,0);
  balances.push({clientId:String(contact.id),currency,openingKnown:explicit!==null||legacy.length>0,opening,documents,notes:adjustment,paid,balance:opening+documents+adjustment-paid});
 }
 return {snapshot,revision,gate:gate.revision,clients,invoices,receipts,balances};
}
function cxcReceiptDate(value){return typeof value==='string'&&/^\d{4}-\d{2}-\d{2}$/.test(value)&&Number.isFinite(Date.parse(value))&&new Date(value).toISOString().slice(0,10)===value;}
function cxcReceiptValidate(d){
 const str=(v,max)=>typeof v==='string'&&v.length<=max;
 if(!d||!str(d.clientId,200)||!d.clientId||!str(d.warehouse,200)||!d.warehouse||!cxcReceiptDate(d.date)||!['CRC','USD'].includes(d.currency)||!Number.isFinite(d.rate)||d.rate<=0||!['Abono','Adelanto'].includes(d.kind)||!['Efectivo','Cheque','Depósito','Transferencia','SINPE','Tarjeta'].includes(d.method)||!Number.isSafeInteger(d.amount)||d.amount<=0||d.amount>1000000000000||!str(d.reference,300)||!str(d.comment,4000)||!str(d.email,254)||!str(d.collector,200)||!Array.isArray(d.allocations)||d.allocations.length>200||d.allocations.some(a=>!str(a.invoice,450)||!Number.isSafeInteger(a.amount)||a.amount<=0)||new Set(d.allocations.map(a=>a.invoice)).size!==d.allocations.length)return 'Revise el cliente, la fecha, la moneda, el monto y las facturas.';
 if(d.kind==='Abono'&&d.allocations.reduce((s,a)=>s+a.amount,0)!==d.amount)return 'El monto del abono debe coincidir con el total aplicado a las facturas.';
 if(d.kind==='Adelanto'&&d.allocations.length)return 'Un adelanto se registra a favor del cliente, sin aplicar a facturas.';
 if(d.email&&!/^[^\s@<>]+@[^\s@<>]+\.[^\s@<>]+$/.test(d.email))return 'Revise el correo del cliente.';
 return '';
}
async function manageCxcReceipts(request,env,email,claims){
 const db=env.DB,url=new URL(request.url);await cxcReceiptTables(db);
 if(request.method==='GET'){
  if(url.searchParams.has('history'))return json({history:(await db.prepare('SELECT version,payload FROM cxc_receipt_history WHERE id=? ORDER BY version').bind(url.searchParams.get('history')).all()).results.map(r=>({...JSON.parse(r.payload),version:r.version}))});
  const c=await cxcReceiptContext(db,url.searchParams.get('exclude')||'');
  return json({clients:c.clients,invoices:c.invoices,balances:c.balances,records:c.receipts,user:claims.name||email,nextNumber:'R-'+String(c.receipts.reduce((n,r)=>Math.max(n,Number(r.id.slice(2))),0)+1).padStart(7,'0')});
 }
 if(request.method!=='POST'||request.headers.get('Origin')!==url.origin||request.headers.get('Content-Type')!=='application/json')return json({error:'Solicitud no permitida.'},403);
 const body=await request.json().catch(()=>null);
 if(!body||! /^[a-f0-9-]{36}$/i.test(body.operation||'')||!['inclusion','modificacion','exclusion'].includes(body.action))return json({error:'Operación de recibo inválida.'},400);
 const encoded=JSON.stringify(body),seen=await db.prepare('SELECT * FROM cxc_receipt_operations WHERE id=?').bind(body.operation).first();
 if(seen)return seen.author===email&&seen.request===encoded?json(JSON.parse(seen.response)):json({error:'Este intento ya corresponde a otro recibo. Consulte antes de repetir.'},409);
 const old=body.action==='inclusion'?null:await db.prepare('SELECT * FROM cxc_receipts WHERE id=?').bind(body.id||'').first(),previous=old?cxcReceiptRow(old):null;
 if(body.action!=='inclusion'&&(!previous||previous.version!==body.version||previous.state!=='Activa'))return json({error:'El recibo cambió o ya está anulado. Vuelva a consultarlo.'},409);
 const source=body.action==='exclusion'?previous:body.receipt,error=cxcReceiptValidate(source);if(error)return json({error},400);
 if(previous&&['clientId','currency'].some(k=>previous[k]!==source[k]))return json({error:'Para cambiar cliente o moneda, anule el recibo y registre uno nuevo.'},400);
 const context=await cxcReceiptContext(db,previous?.id),client=context.clients.find(c=>c.id===source.clientId);
 if(body.action!=='exclusion'&&!client)return json({error:'El cliente no existe o está inactivo.'},409);
 const allocations=[];
 if(body.action!=='exclusion')for(const item of source.allocations){
  const bill=context.invoices.find(b=>b.id===item.invoice&&b.clientId===source.clientId&&b.currency===source.currency);
  if(!bill||item.amount>bill.balance)return json({error:'Una factura cambió de saldo o no corresponde al cliente y moneda. Vuelva a revisar Facturas.'},409);
  allocations.push({invoice:bill.id,number:bill.number,amount:item.amount,original:bill.original,balanceBefore:bill.balance,balanceAfter:bill.balance-item.amount});
 }
 const d=Object.fromEntries(['clientId','currency','warehouse','date','rate','kind','method','amount','reference','comment','email','collector'].map(k=>[k,source[k]])),now=new Date().toISOString();
 Object.assign(d,{allocations:body.action==='exclusion'?previous.allocations:allocations,clientName:client?.name||previous.clientName,identification:client?.cedula||previous?.identification||'',state:body.action==='exclusion'?'Anulado':'Activa',createdAt:previous?.createdAt||now,createdBy:previous?.createdBy||email,updatedAt:now,user:claims.name||email,userId:email,action:body.action});
 const payload=JSON.stringify(d),op=body.operation;
 const writes=[db.prepare('UPDATE cxc_receipt_gate SET revision=revision+1,operation=? WHERE id=1 AND revision=? AND (SELECT revision FROM cedi_head WHERE id=1) IS ? AND NOT EXISTS(SELECT 1 FROM cxc_receipt_operations WHERE id=?)').bind(op,context.gate,context.revision,op)];
 if(!old)writes.push(db.prepare("INSERT INTO cxc_receipts(seq,id,version,payload,last_operation) SELECT COALESCE(MAX(seq),0)+1,'R-'||printf('%07d',COALESCE(MAX(seq),0)+1),1,?,? FROM cxc_receipts HAVING COALESCE(MAX(seq),0)<9999999 AND EXISTS(SELECT 1 FROM cxc_receipt_gate WHERE id=1 AND operation=?)").bind(payload,op,op));
 else writes.push(db.prepare('UPDATE cxc_receipts SET version=version+1,payload=?,last_operation=? WHERE id=? AND version=? AND EXISTS(SELECT 1 FROM cxc_receipt_gate WHERE id=1 AND operation=?)').bind(payload,op,old.id,old.version,op));
 writes.push(db.prepare('INSERT INTO cxc_receipt_history(id,version,payload) SELECT id,version,payload FROM cxc_receipts WHERE last_operation=? ON CONFLICT(id,version) DO NOTHING').bind(op));
 writes.push(db.prepare("INSERT INTO cxc_receipt_operations(id,author,request,response) SELECT ?,?,?,json_object('ok',json('true'),'record',json_set(payload,'$.id',id,'$.number',id,'$.version',version)) FROM cxc_receipts WHERE last_operation=? ON CONFLICT(id) DO NOTHING").bind(op,email,encoded,op));
 writes.push(...await whatsappSqlDocumentWrites(db,'cxc-receipt','cxc_receipts',op,d,context.snapshot,email));
 await db.batch(writes);
 const result=await db.prepare('SELECT response FROM cxc_receipt_operations WHERE id=?').bind(op).first();
 return result?json(JSON.parse(result.response)):json({error:'Otro usuario cambió los saldos mientras procesaba. El recibo no se aplicó; revise y reintente.'},409);
}
