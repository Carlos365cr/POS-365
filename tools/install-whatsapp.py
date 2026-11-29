from pathlib import Path
import re,json
root=Path(__file__).resolve().parents[1]
def once(s,a,b):
    if b in s:return s
    assert s.count(a)==1,a[:120]
    return s.replace(a,b,1)
def block(s,start,end,body,before):
    value=start+'\n'+body+'\n'+end
    if start in s:return re.sub(re.escape(start)+r'[\s\S]*?'+re.escape(end),lambda _:value,s,count=1)
    return once(s,before,value+'\n'+before)
worker=root/'cloudflare/_worker.js';s=worker.read_text()
# Keep notification projection independent from F8. Skip XML archives and raw attachments.
parser=s[s.index('async function projectBoxArticle('):s.index('function boxSnapshotStream(')]
parser=parser.replace('projectBoxArticle(stream,key)','projectWhatsappSnapshot(stream)')
a=parser.index(' const fieldNames=');b=parser.index(' function finish(',a)
parser=parser[:a]+''' function slot(){
  const parent=stack.at(-1);if(!parent){if(done)fail();return {keep:true,role:'snapshot'};}
  if(parent.type==='object'&&parent.state!=='value'||parent.type==='array'&&!['first','value'].includes(parent.state))fail();
  let retain=parent.keep;
  if(parent.role==='snapshot')retain=retain&&['contactsState','companyHeader','purchases','cashOutEntries','cxpState'].includes(parent.key);
  if(parent.type==='object'&&['xmlDocument','originalXml','xml','history','photo'].includes(parent.key))retain=false;
  return {keep:retain,role:'field'};
 }
'''+parser[b:]
parser=parser.replace("if(parent.role==='articles'){if(!value||typeof value!=='object'||Array.isArray(value))fail();if(boxArticleKey(value)===key)parent.value.splice(0,parent.value.length,value);}else parent.value.push(value);",'parent.value.push(value);')
(root/'work/whatsapp/projection.js').write_text(parser)
# Source server hooks, built by the existing installers.
p=root/'work/receipts-mail/cxc-server.js';c=p.read_text();c=once(c,' await db.batch(writes);'," writes.push(...await whatsappSqlDocumentWrites(db,'cxc-receipt','cxc_receipts',op,d,context.snapshot,email));\n await db.batch(writes);");p.write_text(c)
p=root/'work/commercial-notes/server.js';c=p.read_text();c=once(c,' return {parties,invoices,revision};',' return {parties,invoices,revision,snapshot};')
c=once(c,"if(url.searchParams.get('catalog')==='1')return json({...await commercialNoteCatalog(db),user:claims.name||email});", "if(url.searchParams.get('catalog')==='1'){const {snapshot,...catalog}=await commercialNoteCatalog(db);return json({...catalog,user:claims.name||email});}")
c=once(c,' await db.batch(writes);'," writes.push(...await whatsappSqlDocumentWrites(db,whatsappNoteKind(d),'commercial_notes',body.operation,d,catalog.snapshot,email));\n await db.batch(writes);");p.write_text(c)
# The module block precedes both generated server blocks so reinstalls cannot erase it.
server='\n'.join((root/'work/whatsapp'/name).read_text() for name in ['shared.js','projection.js','server.js'])
s=block(s,'// whatsapp-server-start','// whatsapp-server-end',server,'// receipts-mail-server-start')
s=once(s,"  if(url.pathname==='/api/reloj-xml')return autoTick(request,env);", "  if(url.pathname==='/api/whatsapp-device'){try{return await whatsappDeviceRequest(request,env);}catch{return json({error:'No se confirmó la operación del servicio de envío.'},503);}}\n  if(url.pathname==='/api/reloj-xml')return autoTick(request,env);")
s=once(s,"  if(url.pathname==='/api/document-mail')", "  if(url.pathname==='/api/whatsapp'){try{return await manageWhatsapp(request,env,email);}catch{return json({error:'No se completó la consulta de WhatsApp. Los documentos guardados se conservan.'},503);}}\n  if(url.pathname==='/api/document-mail')")
s=once(s,'authUsers,voucherOp,boxSizeOp,internalBillOp}=await request.json();','authUsers,voucherOp,boxSizeOp,internalBillOp,whatsappOps}=await request.json();')
s=once(s,"    if(internalBillOp!==undefined&&", "    if(whatsappOps!==undefined&&(legacy||block||finish!==true||!Array.isArray(whatsappOps)||whatsappOps.length>8))return json({error:'Referencia de envío inválida.'},400);\n    if(internalBillOp!==undefined&&")
s=once(s,"const accessWrites=[];let voucherGuard='',voucherBindings=[];", "const accessWrites=[];let whatsappInternal=null;let voucherGuard='',voucherBindings=[];")
s=once(s,'const {table,numbers,number,draft,payload,products}=operation;', 'const {table,numbers,number,draft,payload,products}=operation;whatsappInternal=JSON.parse(payload);')
s=once(s,'      // Both copies and the head switch run under the same D1 transaction.', "      if(whatsappOps?.length||whatsappInternal)accessWrites.push(...await whatsappSnapshotWrites(db,base,key,count,whatsappOps||[],rev,whatsappInternal));\n      // Both copies and the head switch run under the same D1 transaction.")
worker.write_text(s)
# The existing source installers also preserve unrelated generated changes.
import subprocess
subprocess.run(['python3',str(root/'tools/install-commercial-notes.py')],check=True)
subprocess.run(['python3',str(root/'tools/install-receipts-mail.py')],check=True)
markup=json.dumps((root/'work/whatsapp/view.html').read_text(),ensure_ascii=True).replace('<','\\u003c')
client=(root/'work/whatsapp/shared.js').read_text()+'\n'+(root/'work/whatsapp/client.js').read_text().replace('WHATSAPP_MARKUP',markup)
for name in ['cedi-current-inner.html','cedi-legacy-purchases.html']:
    p=root/'work'/name;s=p.read_text()
    s=block(s,'// whatsapp-client-start','// whatsapp-client-end',client,'function installReceipts(){')
    s=once(s,"installEmptyModule('Avisos','notices-view');", "installEmptyModule('Avisos','notices-view');\ninstallWhatsapp();\ninstallContactMobiles();")
    s=s.replace("['Usuarios y permisos','Contactos','Avisos']", "['Usuarios y permisos','Contactos','Avisos','Envío por WhatsApp']")
    s=once(s,"'Avisos':'bell'", "'Envío por WhatsApp':'message-circle','Avisos':'bell'")
    s=s.replace('<label><input type="checkbox" checked> Aplicar envío WhatsApp</label>', '<p>Envío WhatsApp según Administración → Envío por WhatsApp.</p>')
    if name=='cedi-current-inner.html':
        s=once(s,'function persistTrialSnapshot(requireConfirmation=false,blockEmail,voucherOp,boxSizeOp,internalBillOp){','function persistTrialSnapshot(requireConfirmation=false,blockEmail,voucherOp,boxSizeOp,internalBillOp,whatsappOps){')
        s=once(s,'persistHostTrialSnapshot(submitted,requireConfirmation,blockEmail,voucherOp,boxSizeOp,internalBillOp).catch','persistHostTrialSnapshot(submitted,requireConfirmation,blockEmail,voucherOp,boxSizeOp,internalBillOp,whatsappOps).catch')
        s=once(s,'async function persistHostTrialSnapshot(snapshot,requireConfirmation,blockEmail,voucherOp,boxSizeOp,internalBillOp){','async function persistHostTrialSnapshot(snapshot,requireConfirmation,blockEmail,voucherOp,boxSizeOp,internalBillOp,whatsappOps){')
        s=once(s,'content:privateContent,blockEmail,voucherOp,boxSizeOp,internalBillOp,authUsers:','content:privateContent,blockEmail,voucherOp,boxSizeOp,internalBillOp,whatsappOps,authUsers:')
        s=once(s,'function persistPurchaseConfirmed(blockEmail,voucherOp,boxSizeOp,internalBillOp){','function persistPurchaseConfirmed(blockEmail,voucherOp,boxSizeOp,internalBillOp,whatsappOps){')
        s=once(s,'stamp=persistTrialSnapshot(true,blockEmail,voucherOp,boxSizeOp,internalBillOp);','stamp=persistTrialSnapshot(true,blockEmail,voucherOp,boxSizeOp,internalBillOp,whatsappOps);')
        s=once(s,"const entry=applyCashOutRecord(cashOutContacts,cashOutEntries,draft,operation,entryId);await persistPurchaseConfirmed();", "const entry=applyCashOutRecord(cashOutContacts,cashOutEntries,draft,operation,entryId);await persistPurchaseConfirmed(undefined,undefined,undefined,undefined,[{kind:'cash-out',id:entry.id}]);")
        s=once(s,"cash:'0,00'};await persistPurchaseConfirmed();", "cash:'0,00'};await persistPurchaseConfirmed(undefined,undefined,undefined,undefined,[{kind:'cxp-payment',id:record.id}]);")
        s=once(s,"status.textContent='Guardando compra…';await persistPurchaseConfirmed();", "status.textContent='Guardando compra…';await persistPurchaseConfirmed(undefined,undefined,undefined,undefined,[{kind:'purchase',id:record.id}]);")
        s=once(s,'applyPurchaseReplacementUpdates(updates);trialHasEdits=true;\n  await persistPurchaseConfirmed();',"applyPurchaseReplacementUpdates(updates);trialHasEdits=true;\n  await persistPurchaseConfirmed(undefined,undefined,undefined,undefined,[{kind:'purchase',id:record.id}]);")
    p.write_text(s)
p=root/'cloudflare/bridge.js';s=p.read_text();s=once(s,'authUsers,voucherOp,boxSizeOp,internalBillOp}=event.data;', 'authUsers,voucherOp,boxSizeOp,internalBillOp,whatsappOps}=event.data;');s=once(s,'authUsers:directory,voucherOp,boxSizeOp,internalBillOp});', 'authUsers:directory,voucherOp,boxSizeOp,internalBillOp,whatsappOps});');p.write_text(s)
p=root/'plantilla/index.html';s=p.read_text()
message=""" if(frame&&event.source===frame.contentWindow&&event.data?.type==='pos365-whatsapp'&&port){
  try{const query=new URLSearchParams();for(const [key,value]of Object.entries(event.data.query||{}))if(['view','id','state','q','cursor'].includes(key)&&typeof value==='string'&&value.length<=250)query.set(key,value);const body=event.data.body;const response=await fetch('/api/whatsapp?'+query.toString(),{method:body?'POST':'GET',cache:'no-store',headers:{'Content-Type':'application/json'},...(body?{body:JSON.stringify(body)}:{})});port.postMessage({...await response.json(),httpStatus:response.status});}catch{port.postMessage({error:'Sin conexión con el servicio de documentos. La cola confirmada se conserva.'});}finally{port.close();}return;
 }
"""
if "event.data?.type==='pos365-whatsapp'" not in s:s=once(s," if(frame&&event.source===frame.contentWindow&&['pos365-cxc-receipts'",message+" if(frame&&event.source===frame.contentWindow&&['pos365-cxc-receipts'")
s=s.replace('(?:purchase|internal-invoice|internal-return|cxc-receipt)-','(?:purchase|purchase-return|internal-invoice|internal-return|cxc-receipt|cxp-payment|cash-out|note-client-credit|note-client-debit|note-supplier-credit|note-supplier-debit)-')
p.write_text(s)
print('WhatsApp: servidor, documentos, Contactos y ambas interfaces actualizados.')
