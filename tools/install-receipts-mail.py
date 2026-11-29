from pathlib import Path
import re

root=Path(__file__).resolve().parents[1]
def replace_once(source,old,new):
    if new in source:return source
    assert source.count(old)==1,old[:100]
    return source.replace(old,new,1)
def block(source,start,end,body,before):
    text=start+'\n'+body+'\n'+end
    if start in source:return re.sub(re.escape(start)+r'[\s\S]*?'+re.escape(end),lambda _:text,source,count=1)
    return replace_once(source,before,text+'\n'+before)

server='\n'.join((root/'work/receipts-mail'/name).read_text() for name in ['cxc-server.js','smtp.js','mail-server.js'])
p=root/'cloudflare/_worker.js';s=p.read_text()
s=block(s,'// receipts-mail-server-start','// receipts-mail-server-end',server,'// Internal commercial notes.')
routes="""  if(url.pathname==='/api/cxc-receipts'){try{return await manageCxcReceipts(request,env,email,claims);}catch{return json({error:'No se confirmó el recibo. Reintente con los mismos datos; no cree otro recibo.'},503);}}
  if(url.pathname==='/api/document-mail'){try{return await manageDocumentMail(request,env,email,claims);}catch{return json({error:'No se completó la solicitud de correo. El documento guardado se conserva.'},503);}}
"""
if "if(url.pathname==='/api/cxc-receipts')" not in s:s=s.replace("  if(url.pathname==='/api/gmail-xml')",routes+"  if(url.pathname==='/api/gmail-xml')",1)
p.write_text(s)
client='\n'.join((root/'work/receipts-mail'/name).read_text() for name in ['mail-client.js','cxc-client.js'])
for name in ['cedi-current-inner.html','cedi-legacy-purchases.html']:
    p=root/'work'/name;s=p.read_text()
    s=block(s,'// receipts-mail-client-start','// receipts-mail-client-end',client,'function installReceipts(){')
    s=replace_once(s,"await refreshCommercialLedger();renderReceipts(view,captureContactsState()?.records||[],depot);appendCommercialLedger(view,'CXC');","await refreshCommercialLedger();await renderCxcReceipts(view,depot);")
    # Settings live below Cargas XML accounts, outside its account-row collector.
    if 'installDocumentMailSettings(main,accounts);' not in s:
        lines=s.splitlines();at=next(i for i,l in enumerate(lines) if l.startswith("const accounts=main.querySelector('[data-inbox-accounts]')"));lines.insert(at+1,'installDocumentMailSettings(main,accounts);');s='\n'.join(lines)+'\n'
    s=replace_once(s,"function renderAccounts(){\n", "function renderAccounts(){\n main.dispatchEvent(new Event('gmail-accounts-updated'));\n")
    if name=='cedi-current-inner.html':
        s=replace_once(s,"typeDialog.close();await acknowledgeBill(result.number);", "typeDialog.close();documentMailPanel(billSuccess,{kind:data.documentKind==='return'?'internal-return':'internal-invoice',id:data.number},data.header.correo||'',true);await acknowledgeBill(result.number);")
        s=replace_once(s,"function billNotice(success,detail){\n", "function billNotice(success,detail){\n  if(!success)billSuccess.querySelector('.document-mail-panel')?.remove();\n")
        # Retain PDF/XML/EML downloads, replace the disabled mail controls with the common sender.
        s=s.replace('<p>Correo sin enviar. Descargá el PDF o un borrador de correo con el PDF adjunto. El envío automático todavía no está conectado.</p>','')
        s=s.replace('<button type="button" data-report-send disabled aria-describedby="purchase-email-pending">Enviar por correo</button><button type="button" data-report-resend disabled aria-describedby="purchase-email-pending">Reenviar al correo</button>','')
        s=s.replace('<p id="purchase-email-pending">Envío y reenvío pendientes de integración. Reenviar se habilitará después de un envío confirmado.</p>','')
        old="function showRecord(record){shown=record;"
        new="function showRecord(record){documentMailPanel(dialog.querySelector('[data-purchase-report]'),{kind:'purchase',id:record.id,version:record.modifiedAt||record.date},record.supplier.email||'');shown=record;"
        s=replace_once(s,old,new)
        old="record.sequence+': documento guardado con su detalle y totales. No se emite una factura electrónica.',record);"
        new=old+"\ndocumentMailPanel(dialog.querySelector('[data-purchase-report]'),{kind:'purchase',id:record.id,version:record.modifiedAt||record.date},record.supplier.email||'',true);"
        s=replace_once(s,old,new)
    p.write_text(s)

p=root/'plantilla/index.html';s=p.read_text()
message=""" if(frame&&event.source===frame.contentWindow&&['pos365-cxc-receipts','pos365-document-mail'].includes(event.data?.type)&&port){
  try{const endpoint=event.data.type==='pos365-cxc-receipts'?'/api/cxc-receipts':'/api/document-mail';const query=new URLSearchParams();for(const [key,value]of Object.entries(event.data.query||{}))if(['history','exclude'].includes(key)&&typeof value==='string'&&value.length<=200)query.set(key,value);const body=event.data.body;const response=await fetch(endpoint+'?'+query.toString(),{method:body?'POST':'GET',headers:{'Content-Type':'application/json'},...(body?{body:JSON.stringify(body)}:{})});port.postMessage({...await response.json(),httpStatus:response.status});}
  catch{port.postMessage({error:'No se recibió confirmación del servidor. Consulte antes de repetir.'});}finally{port.close();}return;
 }
"""
if "['pos365-cxc-receipts','pos365-document-mail']" not in s:s=s.replace(" if(!frame||event.source!==frame.contentWindow||event.data?.type!=='pos365-gmail'",message+" if(!frame||event.source!==frame.contentWindow||event.data?.type!=='pos365-gmail'",1)
s=replace_once(s,"&&filename!=='POS365-plantilla-articulos.xlsx'", "&&!/^POS365-(?:purchase|internal-invoice|internal-return|cxc-receipt)-[A-Za-z0-9_-]+\\.pdf$/.test(filename)&&filename!=='POS365-plantilla-articulos.xlsx'")
p.write_text(s)
