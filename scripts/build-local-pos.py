"""Adapt the original POS only for local, read-only SQL catalog tests."""
from pathlib import Path
import re
root=Path(__file__).resolve().parent.parent
import argparse
import subprocess
parser=argparse.ArgumentParser()
parser.add_argument('--verify-main',action='store_true',help='Validate SQL integration against current origin/main without replacing the deployed UI')
args=parser.parse_args()
if args.verify_main:
 s=subprocess.check_output(['git','show','origin/main:work/cedi-current-inner.html'],cwd=root).decode('utf-8-sig')
else:
 s=(root/'work/cedi-current-inner.html').read_text(encoding='utf-8')
# UUID compatibility for non-secret UI identifiers on HTTP test origins.
compat = """<script>
if(typeof crypto.randomUUID!=='function'){
 crypto.randomUUID=function(){
 const b=crypto.getRandomValues(new Uint8Array(16));
 b[6]=(b[6]&15)|64;b[8]=(b[8]&63)|128;
 const h=Array.from(b,x=>x.toString(16).padStart(2,'0')).join('');
 return h.slice(0,8)+'-'+h.slice(8,12)+'-'+h.slice(12,16)+'-'+h.slice(16,20)+'-'+h.slice(20);
 };
}
// In-page confirmation instead of window.confirm(): embedded browsers (such as the desktop app's
// side pane) cancel native dialogs silently, which made Procesar and other saves do nothing.
window.pos365Confirm=function(message,options){
 options=options||{};
 return new Promise(function(resolve){
  const d=document.createElement('dialog');d.className='cabys-dialog pos365-confirm';d.style.maxWidth='min(480px,92vw)';
  d.setAttribute('aria-labelledby','pos365-confirm-title');
  d.innerHTML='<header><h3 id="pos365-confirm-title"></h3></header><p style="white-space:pre-line;margin:12px 0"></p>'+
   '<footer style="display:flex;gap:8px;justify-content:flex-end"><button type="button" data-no></button><button type="button" data-yes></button></footer>';
  d.querySelector('h3').textContent=options.title||'Confirmar';
  d.querySelector('p').textContent=message;
  const yes=d.querySelector('[data-yes]'),no=d.querySelector('[data-no]');
  yes.textContent=options.ok||'Aceptar';no.textContent=options.cancel||'Cancelar';
  yes.onclick=function(){d.close('yes');};no.onclick=function(){d.close('no');};
  d.addEventListener('close',function(){d.remove();resolve(d.returnValue==='yes');});
  (document.getElementById('articulos-cedi')||document.body).append(d);
  d.showModal();yes.focus();
 });
};
</script>"""
# Compact Handheld picker rows: name and price on top, barcode and supplier reference below, small button.
# The extra "dialog" element selector outranks the original rules regardless of stylesheet order.
handheld_compact_css = """<style>
#articulos-cedi dialog.handheld-lookup [data-price-matches] tr{grid-template-columns:minmax(0,1fr) auto auto;gap:1px 10px;padding:6px 0;align-items:center}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td{display:block;padding:0;line-height:1.3}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td[hidden]{display:none}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td[data-label]::before{content:none}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td:nth-child(4){grid-area:1/1;font-weight:600}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td:nth-child(6){grid-area:1/2;font-weight:600;text-align:right;white-space:nowrap}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td:nth-child(2){grid-area:2/1;font-size:12px;color:#55606b}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td:nth-child(3){grid-area:2/2;font-size:12px;color:#55606b;text-align:right;white-space:nowrap}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td:nth-child(2)::before{content:'Barras '}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td:nth-child(3)::before{content:'Ref. '}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td:last-child{grid-area:1/3/3/4;justify-self:end;align-self:center}
#articulos-cedi dialog.handheld-lookup [data-price-matches] td:last-child button{min-height:34px;padding:4px 12px;font-size:14px}
</style>"""
if '<head>' not in s: raise RuntimeError('No se encontro head')
# The page is large and its markup is the old screen (title "Vista de prueba", the old Menú); the new menu is built
# near the end. Until then only "Cargando POS 365…" shows, so the old menu never flashes after signing in. The
# page shows once every script of the page has run (DOMContentLoaded), or at the latest after 20 seconds.
boot_css="""<style id="pos365-boot">html:not(.pos365-ready) body>*{visibility:hidden!important}html:not(.pos365-ready) body::before{content:'Cargando POS 365…';position:fixed;inset:0;z-index:2147483647;display:grid;place-items:center;font:600 18px system-ui,sans-serif;color:#23633f;background:#f6f8f5;visibility:visible}</style><script>(()=>{const ready=()=>document.documentElement.classList.add('pos365-ready');
// A closed session (for example after an update is published) made every screen show "HTTP 401". Any /api answer
// 401 now shows one notice with a button to sign in again; the screens keep their own messages.
const nativeFetch=window.fetch.bind(window);let notice=null;
window.fetch=async(...args)=>{const response=await nativeFetch(...args);try{const url=new URL(typeof args[0]==='string'?args[0]:args[0]?.url||'',location.href);
 if(response.status===401&&url.origin===location.origin&&url.pathname.startsWith('/api/')&&!url.pathname.startsWith('/api/auth/')&&!notice&&document.body){
  notice=document.createElement('div');notice.setAttribute('role','alert');notice.style.cssText='position:fixed;top:12px;left:50%;transform:translateX(-50%);z-index:2147483646;display:flex;gap:12px;align-items:center;padding:10px 14px;border-radius:8px;background:#7a1f1f;color:#fff;font:600 15px system-ui,sans-serif;box-shadow:0 6px 18px #0004';
  const text=document.createElement('span');text.textContent='Su sesión se cerró. Entre de nuevo para seguir trabajando; lo guardado no se pierde.';
  const go=document.createElement('button');go.type='button';go.textContent='Entrar de nuevo';go.style.cssText='background:#fff;color:#7a1f1f;border:0;border-radius:6px;padding:6px 12px;font-weight:700;cursor:pointer';go.onclick=()=>{location.href='/login.html';};
  notice.append(text,go);document.body.append(notice);}}catch{}return response;};addEventListener('DOMContentLoaded',()=>setTimeout(ready),{once:true});addEventListener('load',ready,{once:true});setTimeout(ready,20000);})();</script>"""
s=s.replace('<head>','<head>'+boot_css+compat+handheld_compact_css,1)
s=s.replace('__CODEX_VISUALIZATION_WIDGET_STATE__','{}')
def replace(old,new):
 global s
 if s.count(old)!=1: raise RuntimeError('Original POS changed; review integration anchor: '+old[:90])
 s=s.replace(old,new)
replace('connect-src blob: data:;',"connect-src 'self' blob: data:;")
# Imprimir · Vista previa shows the document's PDF (a blob: made by the page itself) in a frame; nothing else may be framed.
replace("frame-src 'none';","frame-src blob:;")
replace('globalThis.cediEntryModule = initialGlobals.entryModule;',"globalThis.cediEntryModule = null;")
replace('function initializePos(){', '''function initializePos(){
let sqlBusy=false, sqlSearchSequence=0;
async function sqlProduct(code){
 const response=await fetch('/api/pos/product?'+new URLSearchParams({code,list:0}),{cache:'no-store'});
 const p=await response.json();if(!response.ok)throw Error(p.error||'No se pudo consultar SQL.');
 // Precio 1 fields and switches from SQL, so Venta escáner / Venta escala apply at the till exactly as
 // configured in Artículos › Precios or Dinámicas (getSalePromotion reads them).
 return {...p,codes:[p.code,p.barcode].filter(Boolean),details:{general:[],costs:[],prices:p.prices||[],promotions:p.promotions||{scannerEnabled:false,scaleEnabled:false}}};
}
''')
replace('entry.onsubmit=event=>{\nevent.preventDefault();', '''entry.onsubmit=async event=>{
event.preventDefault();
if(sqlBusy)return;
''')
start=s.index('const matches=forcedPosProduct?',s.index('entry.onsubmit=async'))
end=s.index("if(product.currency!=='Colón')",start)
s=s[:start]+'''let product;sqlBusy=true;entry.inert=true;
try{product=await sqlProduct(code);}
catch(error){feedback.textContent=error.message;return;}
finally{sqlBusy=false;entry.inert=false;}
forcedPosProduct=null;
'''+s[end:]
start=s.index('function searchPosProducts(){');end=s.index('\nfunction openPosProducts()',start)
s=s[:start]+'''async function searchPosProducts(){
 const sequence=++sqlSearchSequence;
 posProductMatches=[];posProductIndex=0;renderPosProducts();
 posProductDialog.querySelector('[data-count]').textContent='Consultando SQL Server…';
 try{
  const response=await fetch('/api/catalog/products?'+new URLSearchParams({q:posProductQuery.value,page:1}),{cache:'no-store'});
  const data=await response.json();if(!response.ok)throw Error(data.error||'Error SQL.');
  if(sequence!==sqlSearchSequence)return;
  posProductMatches=data.items.map(p=>({...p,details:{promotions:{scannerEnabled:false,scaleEnabled:false}}}));renderPosProducts();
  if(data.hasMore)posProductDialog.querySelector('[data-count]').textContent+=' Refine la búsqueda: se muestran las primeras 50 coincidencias.';
 }catch(error){if(sequence===sqlSearchSequence)posProductDialog.querySelector('[data-count]').textContent=error.message;}
}
'''+s[end:]
# Facturación POS sales in SQL Server (schema 27): the original payment flow builds the receipt as before and
# sends it to /api/pos/sales, which checks the amounts, links each line to a SQL product and gives the box's
# next invoice number. The sales list is read from SQL so numbering, reports and the returns lookup see them.
# A lost answer is retried with the same receipt id, so it cannot create a second invoice. Returns (schema 28)
# go to /api/pos/returns, which recalculates the amounts from the original sale; a refund by commercial credit
# note issues the voucher there, and a sale paying with one redeems it in the same transaction.
replace("trialCompletedSales.push(receipt);\ntry{\n await persistPurchaseConfirmed(undefined,activePosVoucher?{kind:'redeem',code:activePosVoucher.code,recordId:receipt.id,cents:activePosVoucher.cents}:undefined);\n}catch(error){",
 "try{\n Object.assign(receipt,await sqlPosSaleSave(receipt));trialCompletedSales.push(receipt);\n}catch(error){")
replace("function nextPosInvoiceNumber(sales,box='01'){",r"""let sqlPosPending=null;
async function sqlPosSalesLoad(){
 const r=await fetch('/api/pos/sales',{cache:'no-store'});const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se pudieron consultar las ventas en SQL Server (HTTP '+r.status+').');
 trialCompletedSales=data.sales;trialPosReturns=data.returns||[];try{refreshPosInvoiceNumber();}catch{}
 return trialCompletedSales;
}
async function sqlPosSaleSave(receipt){
 // crypto.randomUUID needs a secure page; plain HTTP by IP gets a random id built from getRandomValues.
 if(!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(receipt.id)){const b=crypto.getRandomValues(new Uint8Array(16));b[6]=b[6]&15|64;b[8]=b[8]&63|128;const h=[...b].map(x=>x.toString(16).padStart(2,'0')).join('');receipt.id=h.slice(0,8)+'-'+h.slice(8,12)+'-'+h.slice(12,16)+'-'+h.slice(16,20)+'-'+h.slice(20);}
 const key=JSON.stringify([receipt.box,receipt.invoiceDate,receipt.method,receipt.totalCents,receipt.receivedCents,receipt.lines]);
 if(sqlPosPending?.key===key)receipt.id=sqlPosPending.id;else sqlPosPending={key,id:receipt.id};
 let r;
 try{r=await fetch('/api/pos/sales',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(receipt)});}
 catch(e){throw Error('No hubo respuesta de SQL Server. Vuelva a elegir el pago: no se duplicará la factura.');}
 const data=await r.json().catch(()=>({}));
 if(!r.ok){if(r.status<500)sqlPosPending=null;throw Error(data.error||'SQL Server no respondió (HTTP '+r.status+').');}
 sqlPosPending=null;
 return data.sale;
}
function nextPosInvoiceNumber(sales,box='01'){""")
replace("paymentDoneDialog.innerHTML='<header><h3 id=\"pos-payment-done-title\">Venta de prueba completada</h3></header><p data-receipt></p><p>Registro local de prueba. Sin cobro bancario ni emisión electrónica.</p>",
 "paymentDoneDialog.innerHTML='<header><h3 id=\"pos-payment-done-title\">Venta guardada en SQL Server</h3></header><p data-receipt></p><p>Documento interno. Sin cobro bancario ni emisión electrónica.</p>")
replace("trialPosReturns.push(record);const voucher=await persistPurchaseConfirmed(undefined,method==='voucher'?{kind:'issue',code:draftCode,recordId:draftId,cents:record.refundCents}:undefined);",
 "const saved=await sqlPosReturnSave(record);Object.assign(record,saved.record);trialPosReturns.push(record);const voucher=saved.voucher;")
replace("function posVoucherLookup(code){\n","function posVoucherLookup(code){return sqlPosVoucherLookup(code);\n")
replace("function parsePosRefundAmount(value){",r"""async function sqlPosReturnSave(record){
 let r;
 try{r=await fetch('/api/pos/returns',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(record)});}
 catch(e){throw Error('No hubo respuesta de SQL Server. Vuelva a confirmar: no se duplicará la devolución.');}
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'SQL Server no respondió (HTTP '+r.status+').');
 return data;
}
async function sqlPosVoucherLookup(code){
 let r;
 try{r=await fetch('/api/pos/vouchers?'+new URLSearchParams({code}),{cache:'no-store'});}
 catch(e){throw Error('No se recibió respuesta del servidor.');}
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se pudo consultar la nota.');
 return data;
}
function parsePosRefundAmount(value){""")
# 1.97 added more optional parameters (boxSizeOp, internalBillOp, whatsappOps); any list is accepted.
snapshot_anchor=re.search(r'function persistTrialSnapshot\(requireConfirmation=false,blockEmail,voucherOp[^)]*\)\{',s)
if not snapshot_anchor: raise RuntimeError('No se encontro persistTrialSnapshot')
snapshot_signature=snapshot_anchor.group(0)
replace(snapshot_signature,snapshot_signature+"if(requireConfirmation)throw Error('Operación no migrada a SQL Server.');window.sqlContactsSync?.();window.sqlConfigSync?.();return;\n")
replace("const entryModule=[...menu.querySelectorAll('button.menu-item')]", "for(const b of menu.querySelectorAll('button')){if(b.closest('.ds-properties,dialog,form'))continue;const name=b.textContent.trim();const group=b.getAttribute('aria-controls')==='article-menu-options';if(!group&&!['Inicio','Handheld','Facturación POS','Artículos','Propiedad artículo','Propiedad de artículo','Cargas XML','Compras','Código proveedor','Dinámicas','Diseños','Control de salidas','Contactos','Categorías','Bodegas','Lotes','Productos restringidos','Encuestas','Preguntas','Configuración','CXC','CXP','FMG','Dashboard POS','Riesgo de hurto','Análisis perecederos','Avisos','Notas Comercial Internos','Cierre de cajas','Envío por WhatsApp','Envío por correo','Cerrar sesión','Usuarios y permisos','Facturación interna'].includes(name)){b.disabled=true;b.title='Pendiente de migración a SQL Server';}}\nconst entryModule=[...menu.querySelectorAll('button.menu-item')]")
replace('const saleDate=posMain.querySelector', '''const sqlNotice=document.createElement('p');sqlNotice.style.cssText='padding:12px;background:#fff1d0;color:#493400';sqlNotice.textContent='DESARROLLO SQL · Pantalla original · Lista 0 · Detalle temporal. Las ventas, devoluciones y notas de crédito comercial se guardan en SQL Server; las ventas restan y las devoluciones suman existencia en la bodega de facturación. Dinámicas (Precio 1) aplicadas desde SQL; costos aún no migrados.';posMain.prepend(sqlNotice);
const saleDate=posMain.querySelector''')
replace('async function restoreTrialState(){', 'async function restoreTrialState(){return;\n')
# Disable clear while a lookup is in flight, so delayed responses cannot refill a cleared cart.
s=s.replace("posMain.querySelector('[data-pos-clear]').onclick=()=>{", "posMain.querySelector('[data-pos-clear]').onclick=()=>{if(sqlBusy)return;")


# The original module already captures General, Costs and Prices through
# captureTrialForm(). Replace its historical Process handler with a SQL transaction.
native_process=(root/'scripts/native-article-process.js').read_text(encoding='utf-8')
handler_anchor="for(const target of [form,costsForm,priceForm]){\ntarget.noValidate=true;\ntarget.onsubmit=saveTrialArticle;"
if s.count(handler_anchor)!=1:
 raise RuntimeError('Cambio en el guardado original; revisar el anclaje SQL.')
s=s.replace(handler_anchor,native_process+"\nfor(const target of [form,costsForm,priceForm]){\ntarget.noValidate=true;\ntarget.onsubmit=saveSqlArticle;")
replace('processButton.onclick=saveTrialArticle;', 'processButton.onclick=saveSqlArticle;')
original_search_start=s.index('function searchArticleForOperation(){')
original_search_end=s.index('const trialSearchStyle=',original_search_start)
s=s[:original_search_start]+'''function searchArticleForOperation(){
 return searchSqlArticle();
}
'''+s[original_search_end:]
# Compras -> XML…: an issuer may round TotalComprobante a few céntimos away from the sum of its own lines (a real
# invoice is ₡0.03 off). Up to ₡1.00 is accepted as rounding for the document total; the other totals stay exact.
replace("for(const key of Object.keys(totals)){if(xmlSum(rows.map(r=>r[key]))+(key==='total'?xmlFixed(documentCharges):0n)!==xmlFixed(totals[key])){throw new Error('La suma de '+key+' no coincide con el resumen XML.');}}",
 "for(const key of Object.keys(totals)){const difference=xmlSum(rows.map(r=>r[key]))+(key==='total'?xmlFixed(documentCharges):0n)-xmlFixed(totals[key]);if(key==='total'?(difference>1000000n||difference<-1000000n):difference!==0n){throw new Error('La suma de '+key+' no coincide con el resumen XML.');}}")
# Compras → Proveedor: a text box over the supplier list. Typing part of the name (accents and case ignored) lists the
# suppliers that match; choosing one sets the original select and fires its change, so the rest of Compras is untouched.
# The box follows the select when code sets it (Proveedor · Código, XML, Modificación) and when its options are rebuilt.
replace('installXmlPurchaseImport();',r"""installXmlPurchaseImport();sqlSupplierSearch();
function sqlSupplierSearch(){
 const select=purchasesMain.querySelector('[name=compraProveedor]');if(!select||select.dataset.search)return;select.dataset.search='1';
 const style=document.createElement('style');style.textContent='#articulos-cedi .supplier-search{position:relative}#articulos-cedi .supplier-search input{width:100%}#articulos-cedi .supplier-search-list{position:absolute;left:0;right:0;top:100%;z-index:30;max-height:280px;overflow:auto;background:light-dark(#fff,#1f2a24);border:1px solid light-dark(#c9d6cc,#4d6655);border-radius:6px;box-shadow:0 6px 18px rgba(0,0,0,.14);padding:4px}#articulos-cedi .supplier-search-list[hidden]{display:none}#articulos-cedi .supplier-search-list [role=option]{padding:6px 8px;border-radius:4px;cursor:pointer}#articulos-cedi .supplier-search-list [role=option][aria-selected=true],#articulos-cedi .supplier-search-list [role=option]:hover{background:light-dark(#e3efe6,#2f4637)}#articulos-cedi .supplier-search-list p{margin:4px 8px;font-size:12px;opacity:.75}';purchasesMain.append(style);
 const wrap=document.createElement('div');wrap.className='supplier-search';
 const input=document.createElement('input');input.type='text';input.autocomplete='off';input.placeholder='Escriba el nombre del proveedor';input.setAttribute('aria-label','Buscar proveedor por nombre');input.setAttribute('role','combobox');input.setAttribute('aria-autocomplete','list');input.setAttribute('aria-expanded','false');input.setAttribute('aria-controls','supplier-search-list');
 const list=document.createElement('div');list.id='supplier-search-list';list.className='supplier-search-list';list.setAttribute('role','listbox');list.setAttribute('aria-label','Proveedores');list.hidden=true;
 wrap.append(input,list);select.before(wrap);select.style.display='none';
 let matches=[],active=-1;
 const norm=v=>normalizeCabysText(String(v||''));
 const current=()=>select.selectedOptions[0];
 function sync(){const o=current();input.value=o&&o.value?o.textContent:'';input.disabled=select.disabled;}
 const proto=Object.getOwnPropertyDescriptor(HTMLSelectElement.prototype,'value');
 Object.defineProperty(select,'value',{configurable:true,get(){return proto.get.call(this);},set(v){proto.set.call(this,v);sync();}});
 select.addEventListener('change',sync);
 new MutationObserver(sync).observe(select,{childList:true,attributes:true,attributeFilter:['disabled']});
 function close(){list.hidden=true;input.setAttribute('aria-expanded','false');input.removeAttribute('aria-activedescendant');active=-1;}
 function paint(){
  list.replaceChildren();
  matches.slice(0,60).forEach((o,i)=>{const item=document.createElement('div');item.id='supplier-search-'+i;item.setAttribute('role','option');item.setAttribute('aria-selected',String(i===active));item.textContent=o.textContent;item.onmousedown=e=>e.preventDefault();item.onclick=()=>choose(o);list.append(item);});
  const note=document.createElement('p');note.textContent=!matches.length?'Sin coincidencias.':matches.length>60?'Se muestran 60 de '+matches.length+'. Siga escribiendo el nombre.':matches.length+' proveedores';list.append(note);
  if(active>=0){input.setAttribute('aria-activedescendant','supplier-search-'+active);list.querySelector('#supplier-search-'+active)?.scrollIntoView({block:'nearest'});}else input.removeAttribute('aria-activedescendant');
  list.hidden=false;input.setAttribute('aria-expanded','true');
 }
 function search(text){const words=norm(text).split(/\s+/).filter(Boolean);matches=Array.from(select.options).filter(o=>o.value&&words.every(w=>norm(o.textContent).includes(w)));active=matches.length?0:-1;paint();}
 function choose(o){close();if(o&&select.value!==o.value){select.value=o.value;select.dispatchEvent(new Event('change',{bubbles:true}));}sync();}
 input.addEventListener('focus',()=>{input.select();search('');});
 input.addEventListener('input',()=>search(input.value));
 input.addEventListener('keydown',e=>{
  if(e.key==='ArrowDown'||e.key==='ArrowUp'){e.preventDefault();if(list.hidden){search(input.value);return;}if(!matches.length)return;active=(active+(e.key==='ArrowDown'?1:-1)+Math.min(matches.length,60))%Math.min(matches.length,60);paint();}
  else if(e.key==='Enter'){if(!list.hidden&&active>=0){e.preventDefault();choose(matches[active]);}}
  else if(e.key==='Escape'){if(!list.hidden){e.preventDefault();close();sync();}}
 });
 input.addEventListener('blur',()=>{close();if(!input.value.trim()&&select.value){select.value='';select.dispatchEvent(new Event('change',{bubbles:true}));}sync();});
 sync();
}""")
# Contactos → Proveedor: Tipo de proveedor offers Gastos and Internos besides Compra (saved with the other contact fields).
replace('name=\\"tipoProveedor\\"><option>Compra</option></select>','name=\\"tipoProveedor\\"><option>Compra</option><option>Gastos</option><option>Internos</option></select>')
# F6 · Historial de movimientos keeps the 1.97 rule (movementRows) but reads the article's purchases, purchase
# returns, POS sales and POS returns from SQL (/api/catalog/products/{id}/movements) instead of the trial
# arrays. It also works for the article found with F2 and for the article loaded from SQL.
replace("function movementRows(product){\n const result=[];\n for(const [type,records] of [['Compra',trialPurchases],['Venta',trialCompletedSales],['Devolución',trialPosReturns]]){",
r"""let sqlMovementSource={purchases:[],sales:[],returns:[],general:null,id:null};
async function sqlLoadMovementSource(product){
 sqlMovementSource={purchases:[],sales:[],returns:[],general:null,id:null};
 const id=product?String(articleRecordKey(product)):'';
 if(!/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(id))return;
 const r=await fetch('/api/catalog/products/'+id+'/movements',{cache:'no-store'});const d=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(d.error||'No se pudo consultar el historial de movimientos en SQL.');
 sqlMovementSource={purchases:d.purchases||[],sales:d.sales||[],returns:d.returns||[],general:Array.isArray(d.general)?d.general:null,id};
}
function sqlMovementProduct(product){
 if(!product||sqlMovementSource.id!==String(articleRecordKey(product))||product.details?.general||!sqlMovementSource.general)return product;
 return {...product,details:{...product.details,general:sqlMovementSource.general}};
}
function movementRows(product){
 const result=[];
 for(const [type,records] of [['Compra',sqlMovementSource.purchases],['Venta',sqlMovementSource.sales],['Devolución',sqlMovementSource.returns]]){""")
replace("function historyProduct(){\n if(trialSearchDialog.open)","function historyProduct(){\n if(window.sqlArticleF2Dialog?.open){return window.sqlArticleF2Product?.();}\n if(trialSearchDialog.open)")
replace("if(!articleMain.hidden && getArticleOperation()!=='inclusion'){return savedTrialProducts.get(selectedTrialBarcode);}",
 "if(!articleMain.hidden && getArticleOperation()!=='inclusion'){return savedTrialProducts.get(selectedTrialBarcode)||window.sqlArticleLoadedProduct?.();}")
replace("async function showMovements(){\n try{await refreshInternalMovementRecords();}",
 "window.sqlShowMovements=()=>showMovements();\nasync function showMovements(){\n try{await refreshInternalMovementRecords();await sqlLoadMovementSource(historyProduct());}")
replace(" const product=historyProduct(),body=movements.querySelector('tbody');"," const product=sqlMovementProduct(historyProduct()),body=movements.querySelector('tbody');")
replace("Array.from(root.querySelectorAll('dialog[open]')).some(d=>d!==trialSearchDialog&&d!==purchaseProductDialog)",
 "Array.from(root.querySelectorAll('dialog[open]')).some(d=>d!==trialSearchDialog&&d!==purchaseProductDialog&&d!==window.sqlArticleF2Dialog)")
# Consulta -> Buscar artículo (the 1.97 window) searches SQL (/api/catalog/products/lookup): its 8 columns as in
# 1.97, 20 articles per page with Anterior/Siguiente, the Fabricante filter, a click marks the line (for F6) and
# Seleccionar loads it from SQL keeping the operation.
replace("function chooseTrialSearchProduct(product){if(!product||!trialSearchDialog.open){return;}if(getArticleOperation()==='inclusion'){setArticleOperation('modificacion');}loadTrialProduct(product);trialSearchDialog.close();}",
 "function chooseTrialSearchProduct(product){if(!product||!trialSearchDialog.open){return;}const mode=getArticleOperation();trialSearchDialog.close();window.sqlArticleLoadKeepingMode?.(product,mode);}")
trial_start=s.index('function renderTrialSearch(){')
trial_end=s.index("trialSearchDialog.querySelector('input').oninput=searchTrialProducts;",trial_start)
s=s[:trial_start]+r"""let sqlTrialTotal=0,sqlTrialPage=1,sqlTrialSeq=0,sqlTrialTimer=null,sqlTrialLoading=false;
function sqlTrialProduct(item){return {id:item.id,code:item.code,barcode:item.barcode,name:item.name,cabys:item.cabys,price:item.price,currency:item.currency,details:{general:[['referencia',item.supplierCode||'',null],['proveedor',item.supplier||'',null],['fabricante',item.manufacturer||'',null]]}};}
function renderTrialSearch(){
const body=trialSearchDialog.querySelector('tbody');
body.replaceChildren();
const pages=Math.max(1,Math.ceil(sqlTrialTotal/20));
trialSearchMatches.forEach((product,index)=>{
const row=document.createElement('tr');row.dataset.selected=String(index===trialSearchIndex);row.className='cursor-interaction';row.tabIndex=-1;
row.onclick=()=>{trialSearchIndex=index;renderTrialSearch();};
row.ondblclick=()=>{trialSearchIndex=index;chooseTrialSearchProduct(product);};
const providerCode=String(product.details.general.find(field=>field[0]==='referencia')?.[1]||'');
for(const value of [providerCode,purchaseSupplierLabel(product),articleManufacturerLabel(product),product.code,product.barcode,product.name,product.price==null||product.price===0?'Sin precio':Number(product.price).toFixed(2)]){
const cell=document.createElement('td');cell.textContent=value;row.append(cell);
}
const action=document.createElement('td'),select=document.createElement('button');
select.type='button';select.textContent='Seleccionar';select.setAttribute('aria-label','Seleccionar '+product.name);
select.onclick=event=>{event.stopPropagation();trialSearchIndex=index;chooseTrialSearchProduct(product);};
action.append(select);row.append(action);body.append(row);
});
if(!trialSearchMatches.length){const cell=body.insertRow().insertCell();cell.colSpan=8;cell.textContent=sqlTrialLoading?'Buscando…':'No hay artículos con ese nombre o código.';}
trialSearchDialog.querySelector('[data-count]').textContent=sqlTrialLoading?'Consultando artículos en SQL Server…':sqlTrialTotal+' artículos encontrados.';
trialSearchDialog.querySelector('[data-page]').textContent=sqlTrialTotal?'Página '+sqlTrialPage+' de '+pages:'';
trialSearchDialog.querySelector('[data-prev]').disabled=sqlTrialLoading||sqlTrialPage<=1;
trialSearchDialog.querySelector('[data-next]').disabled=sqlTrialLoading||sqlTrialPage>=pages;
body.querySelector('tr[data-selected="true"]')?.scrollIntoView({block:'nearest'});
}
async function sqlTrialSearch(page){
const sequence=++sqlTrialSeq;sqlTrialLoading=true;trialSearchMatches=[];trialSearchIndex=0;renderTrialSearch();
let failure=null;
try{
 const r=await fetch('/api/catalog/products/lookup?'+new URLSearchParams({q:trialSearchDialog.querySelector('input').value.trim(),page:String(page),maker:manufacturerSearch.value}),{cache:'no-store'});
 const d=await r.json().catch(()=>({}));if(!r.ok)throw Error(d.error||'HTTP '+r.status);
 if(sequence!==sqlTrialSeq)return;
 trialSearchMatches=(d.items||[]).map(sqlTrialProduct);sqlTrialTotal=d.total||0;sqlTrialPage=page;trialSearchIndex=0;
}catch(error){if(sequence!==sqlTrialSeq)return;trialSearchMatches=[];sqlTrialTotal=0;failure=error;}
sqlTrialLoading=false;renderTrialSearch();
if(failure)trialSearchDialog.querySelector('[data-count]').textContent='Error SQL: '+failure.message;
}
function searchTrialProducts(){clearTimeout(sqlTrialTimer);sqlTrialTimer=setTimeout(()=>sqlTrialSearch(1),200);}
function openTrialSearch(){
if(window.sqlArticleF2Open){window.sqlArticleF2Open();return;}
const manufacturerFilter=manufacturerSearch.value;manufacturerSearch.replaceChildren(new Option('Todos los fabricantes',''),new Option('Sin asignar','__none__'));for(const c of captureContactsState()?.records||[])if(c.manufacturer)manufacturerSearch.add(new Option(c.code+' · '+c.name,c.id));manufacturerSearch.value=[...manufacturerSearch.options].some(o=>o.value===manufacturerFilter)?manufacturerFilter:'';
trialSearchDialog.querySelector('input').value=root.querySelector('#art-buscar').value;
if(!trialSearchDialog.open){trialSearchDialog.showModal();}
trialSearchDialog.querySelector('input').focus();
clearTimeout(sqlTrialTimer);sqlTrialSearch(1);
}
"""+s[trial_end:]
replace("trialSearchPage=Math.floor(trialSearchIndex/6);renderTrialSearch();return;}","renderTrialSearch();return;}")
replace("trialSearchDialog.querySelector('[data-prev]').onclick=()=>{if(trialSearchPage>0){trialSearchPage--;trialSearchIndex=trialSearchPage*6;renderTrialSearch();}};",
 "trialSearchDialog.querySelector('[data-prev]').onclick=()=>{if(!sqlTrialLoading&&sqlTrialPage>1)sqlTrialSearch(sqlTrialPage-1);};")
replace("trialSearchDialog.querySelector('[data-next]').onclick=()=>{\nif((trialSearchPage+1)*6<trialSearchMatches.length){trialSearchPage++;trialSearchIndex=trialSearchPage*6;renderTrialSearch();}\n};",
 "trialSearchDialog.querySelector('[data-next]').onclick=()=>{if(!sqlTrialLoading&&sqlTrialPage<Math.ceil(sqlTrialTotal/20))sqlTrialSearch(sqlTrialPage+1);};")


# Original print designer: isolated SQL persistence, never the blocked trial snapshot.
design_start=s.index('function installPrintDesigns(){')
design_end=s.index('\nfunction installPriceLookup(){',design_start)
design=s[design_start:design_end]
def design_replace(old,new):
 global design
 if design.count(old)!=1: raise RuntimeError('Anclaje Diseños cambiado: '+old[:100])
 design=design.replace(old,new)
a=design.index(' let designDraftTimer;')
z=design.index(' const item=document.createElement',a)
design=design[:a]+(root/'scripts/native-designs.js').read_text(encoding='utf-8')+'\n'+design[z:]
design_replace("item.onclick=()=>{showConfiguration(false);","item.onclick=async()=>{showConfiguration(false);")
design_replace("item.setAttribute('aria-current','page');};","item.setAttribute('aria-current','page');await sqlLoadDesigns();};")
design_replace("closingPrinting=event.target.value;persistTrialSnapshot();","closingPrinting=event.target.value;scheduleDesignDraftSave();")
design_replace("setPreview:value=>{previewEnabled=value===true;persistTrialSnapshot();}","setPreview:value=>{previewEnabled=value===true;sqlSavePreview(previewEnabled);},loadPreview:value=>{previewEnabled=value===true;},loadOrientations:value=>loadPrintOrientations(value)")
# Label printers (Xprinter XP-80T, 80 mm roll, 72 mm printable): each gondola/handheld design keeps a print
# orientation in the saved state. Horizontal prints the label turned 90 degrees, so a wide label fits the roll.
design_replace("previewEnabled,documents:['consulta-precios-f12'","previewEnabled,orientations:{...printOrientations},documents:['consulta-precios-f12'")
design_replace("previewEnabled=state?.previewEnabled!==false;closingPrinting=","previewEnabled=state?.previewEnabled!==false;loadPrintOrientations(state?.orientations);closingPrinting=")
design_replace(" function renderBatch(products,printing,models=printActiveDesigns){",r''' var printOrientations;const xprinterRollMm=72;
 function loadPrintOrientations(value){
  printOrientations={};
  if(value&&typeof value==='object'&&!Array.isArray(value))for(const [key,mode] of Object.entries(value))if(/^(gondola|handheld)-(regular|scanner|scale)$/.test(key)&&mode==='horizontal')printOrientations[key]='horizontal';
  main.querySelectorAll('[data-cedi-orientation]').forEach(box=>box.dispatchEvent(new Event('cedi-orientation-sync')));
 }
 {const style=document.createElement('style');style.textContent='.toolbar.cedi-orientation{align-items:center}.cedi-orientation [data-orientation-note]{font-size:13px;color:#244235}.cedi-orientation [data-orientation-note].over{color:#b42318;font-weight:600}';main.append(style);}
 for(const editor of main.querySelectorAll('[id^=cedi-design-]')){
  const match=/^cedi-design-(normal|studio|scale)(-handheld)?$/.exec(editor.id);if(!match)continue;
  const key=(match[2]?'handheld-':'gondola-')+({normal:'regular',studio:'scanner',scale:'scale'})[match[1]];
  const format=editor.querySelector('#ds-format'),width=editor.querySelector('#ds-width'),height=editor.querySelector('#ds-height');if(!format||!width||!height)continue;
  const toolbar=width.closest('.toolbar');if(!toolbar)continue;const box=document.createElement('div');box.className='toolbar cedi-orientation';box.dataset.cediOrientation=key;
  box.innerHTML='<label>Orientación al imprimir<select data-orientation-mode><option value="vertical">Vertical (como se ve)</option><option value="horizontal">Horizontal (girada)</option></select></label><button type="button" data-orientation-fit title="Pone 72 mm, lo que imprime la Xprinter en el rollo de 80 mm">Ajustar a Xprinter 80 mm</button><span data-orientation-note></span>';
  toolbar.after(box);
  const mode=box.querySelector('[data-orientation-mode]'),fit=box.querySelector('[data-orientation-fit]'),note=box.querySelector('[data-orientation-note]');
  const sync=()=>{
   const letter=format.value==='letter',horizontal=printOrientations?.[key]==='horizontal';mode.value=horizontal?'horizontal':'vertical';mode.disabled=letter;fit.disabled=letter;
   if(letter){note.textContent='Tamaño carta: se imprime en impresora normal.';note.classList.remove('over');return;}
   const w=Number(width.value)||0,h=Number(height.value)||0,across=horizontal?h:w,along=horizontal?w:h,over=across>xprinterRollMm;
   note.textContent='En el rollo: '+across+' mm de ancho × '+along+' mm de largo'+(over?' · más ancho que los 72 mm que imprime la Xprinter':' · cabe en la Xprinter');note.classList.toggle('over',over);
  };
  mode.onchange=()=>{if(!printOrientations)printOrientations={};if(mode.value==='horizontal')printOrientations[key]='horizontal';else delete printOrientations[key];sync();scheduleDesignDraftSave();};
  fit.onclick=()=>{const target=printOrientations?.[key]==='horizontal'?height:width;target.value=String(xprinterRollMm);target.dispatchEvent(new Event('change'));sync();const status=editor.querySelector('#ds-status');if(status)status.textContent='Medida ajustada a 72 mm para la Xprinter. Revise que todo quepa y presione Guardar.';};
  for(const input of [format,width,height])input.addEventListener('change',()=>setTimeout(sync));
  width.addEventListener('input',sync);height.addEventListener('input',sync);
  box.addEventListener('cedi-orientation-sync',sync);main.addEventListener('cedi:design-state',()=>setTimeout(sync));editor.addEventListener('click',()=>setTimeout(sync));
  sync();
 }
 function renderBatch(products,printing,models=printActiveDesigns){''')
design_replace("for(const name of holder.querySelectorAll('[data-cedi-auto-fit]'))cediFitPrintedName(name);",r'''for(const name of holder.querySelectorAll('[data-cedi-auto-fit]'))cediFitPrintedName(name);
   for(const sheet of [...holder.children]){
    const key=sheet.dataset.design;if(printOrientations?.[key]!=='horizontal'||key.startsWith('carta-'))continue;
    const w=sheet.style.width,h=sheet.style.height,page=document.createElement('section');
    page.className='cedi-label-sheet';page.dataset.design=key;page.dataset.orientation='horizontal';
    page.style.cssText='position:relative;box-sizing:border-box;background:#ffffff;color:#000000;overflow:hidden;break-after:page;width:'+h+';height:'+w+';page:cedi-'+key+'-h';
    sheet.before(page);page.append(sheet);sheet.className='cedi-label-rotated';sheet.style.removeProperty('page');sheet.style.breakAfter='auto';
    sheet.style.position='absolute';sheet.style.left='0';sheet.style.top='0';sheet.style.transformOrigin='top left';sheet.style.transform='translateX('+h+') rotate(90deg)';
    rules.push('@page cedi-'+key+'-h{size:'+h+' '+w+';margin:0}');
   }''')
s=s[:design_start]+design+s[design_end:]

# SQL-backed original Handheld and F12 lookup; preserve original layout and keyboard handlers.
lookup_start=s.index('function installPriceLookup(){')
lookup_end=s.index('\nfunction renderReceipts(',lookup_start)
lookup=s[lookup_start:lookup_end]
def lookup_replace(old,new):
 global lookup
 if lookup.count(old)!=1: raise RuntimeError('Anclaje Handheld cambiado: '+old[:80])
 lookup=lookup.replace(old,new)
def lookup_span(start,end,new):
 global lookup
 a=lookup.index(start);b=lookup.index(end,a)
 lookup=lookup[:a]+new+'\n '+lookup[b:]
lookup_span('function priceMatches(value){','photo.addEventListener',r'''let lookupSequence=0;const sqlPrintProducts=new Map();
 async function handheldApi(url){
  const r=await fetch(url,{cache:'no-store'});const d=await r.json().catch(()=>({}));
  if(!r.ok)throw Error(d.error||'HTTP '+r.status);return d;
 }
 // One SQL round trip of up to 200 rows: an empty F2 search or a common word must still list products.
 const lookupLimit=200;
 async function priceMatches(value){
  const d=await handheldApi('/api/handheld/search?'+new URLSearchParams({q:value,page:1,size:lookupLimit}));
  return {rows:d.items.map(x=>({...x,currency:x.currency||'Colón',details:{general:x.general||[]}})),truncated:Boolean(d.hasMore)};
 }
 async function lookupSearch(value,direct=false){
  const seq=++lookupSequence;status.textContent='Consultando SQL…';matches=[];
  try{
   const {rows,truncated}=await priceMatches(value);if(seq!==lookupSequence||!dialog.open)return;
   matches=rows;page=0;
   if(direct&&rows.length===1){await showProduct(rows[0]);return;}
   matchesPanel.hidden=false;renderMatches();
   status.textContent=!rows.length?'No se encontraron artículos.':truncated?'Se muestran los primeros '+lookupLimit+' artículos; escriba más para refinar la búsqueda.':'Seleccione un artículo.';
  }catch(e){if(seq===lookupSequence){matchesPanel.hidden=false;renderMatches();status.textContent=e.message;}}
 }
 function openPricePicker(){
  pickerQuery.value=dialog.classList.contains('handheld-lookup')?query.value.trim():'';
  matchesPanel.hidden=false;pickerQuery.focus();lookupSearch(pickerQuery.value);
 }
''')
lookup_span('function showProduct(selected){','function renderMatches(){',r'''async function sqlPrintProduct(id){
   const d=await handheldApi('/api/catalog/native/'+encodeURIComponent(id));
   const tax=await handheldApi('/api/catalog/products/'+encodeURIComponent(id)+'/tax');
   const p=d.product,primary=p.prices.find(x=>x.listNumber===0);
   return {...p,price:primary?.amount??null,currency:primary?.currency||'Colón',sqlTaxRate:tax.rate,
     details:{general:d.general||[],costs:d.costs||[],prices:d.prices||[],promotions:d.other?.promotions||{}},photo:d.other?.photo,photoSuspended:d.other?.photoSuspended};
 }
 async function showProduct(selected){
  const seq=++lookupSequence;
  try{
   const [product,stockData]=await Promise.all([sqlPrintProduct(selected.id),handheldApi('/api/catalog/stock/'+encodeURIComponent(selected.id)).catch(()=>null)]),p=product,tax={rate:product.sqlTaxRate};
   if(seq!==lookupSequence||!dialog.open)return;
   sqlPrintProducts.set(articleRecordKey(product),product);printList.add(articleRecordKey(product));renderPrintList();
   resultPanel.classList.remove('awaiting-product');matchesPanel.hidden=true;resultPanel.hidden=false;status.textContent='';
   query.value=p.barcode||p.code;
   dialog.querySelector('[data-price-code]').textContent='Código '+p.code+' · Barras '+p.barcode;
   dialog.querySelector('[data-price-name]').textContent=p.name;
   dialog.querySelector('[data-price-value]').textContent=product.price==null?'Sin precio':money(product.price,product.currency);
   dialog.querySelector('[data-price-tax]').textContent=(tax.rate==null?'IVA sin configurar':'IVA '+tax.rate+' %')+' · '+(p.includesVAT?'Con IVA':'Sin IVA');
   photo.removeAttribute('src');photo.hidden=true;placeholder.hidden=false;placeholder.textContent=product.photoSuspended?'Imagen suspendida':'Sin imagen';
   if(product.photo&&!product.photoSuspended){try{validateArticlePhoto(product.photo);photo.src=product.photo.dataUrl;photo.hidden=false;placeholder.hidden=true;}catch{}}
   const facts=dialog.querySelector('[data-price-facts]');facts.replaceChildren();
   const cost=getProductCurrentCost(product,costBasis.value);
   for(const [label,value] of [['Cantidad por paquete',general(product,'paquete')],['Cantidad por caja',general(product,'caja')],['Ubicación',general(product,'ubicacion')],['Proveedor',purchaseSupplierLabel(product)],['Costo CRC',cost==null?'Sin registro':money(cost,'Colón')]]){
    if(dialog.classList.contains('handheld-lookup')&&label==='Cantidad por paquete')continue;
    const dt=document.createElement('dt'),dd=document.createElement('dd');dt.textContent=label;dd.textContent=value||'Sin registro';facts.append(dt,dd);
   }
   const stockBody=dialog.querySelector('[data-price-stock]');stockBody.replaceChildren();
   const stockText=n=>Number(n).toLocaleString('es-CR',{maximumFractionDigits:3});
   if(!stockData){const row=stockBody.insertRow(),cell=row.insertCell();cell.colSpan=2;cell.textContent='No se pudo consultar la existencia.';dialog.querySelector('[data-price-total-stock]').textContent='';}
   else{
    const stock=stockData.stock||{};
    const billing=sqlPosWarehouseKey(),billingWarehouse=warehouseDirectory.find(w=>w.key===billing);
    for(const w of warehouseDirectory.filter(w=>w.active)){const row=stockBody.insertRow();row.insertCell().textContent=(w.code?w.code+' · ':'')+w.name+(w.key===billing?' (facturación)':'');row.insertCell().textContent=stockText(stock[w.key]??0);if(w.key===billing)row.style.fontWeight='700';}
    dialog.querySelector('[data-price-total-stock]').textContent='Bodega de facturación: '+(billingWarehouse?(billingWarehouse.code?billingWarehouse.code+' · ':'')+billingWarehouse.name:'sin bodega activa')+' · Existencia: '+stockText(stock[billing]??0)+'. Total de todas las bodegas: '+stockText(Object.values(stock).reduce((a,b)=>a+Number(b),0))+'.';
    // Handheld hides the warehouse table, so the billing warehouse and its stock also go in Datos del artículo.
    const facts=dialog.querySelector('[data-price-facts]');
    for(const [label,value] of [['Bodega',billingWarehouse?(billingWarehouse.code?billingWarehouse.code+' · ':'')+billingWarehouse.name:'Sin bodega activa'],['Existencia',stockText(stock[billing]??0)]].reverse()){const dt=document.createElement('dt'),dd=document.createElement('dd');dt.textContent=label;dd.textContent=value;facts.prepend(dt,dd);}
   }
   dialog.querySelector('[data-price-promotion]').textContent='Impresión disponible con diseños SQL. Consulte las condiciones de promoción en Dinámicas.';
   focusPriceQuery();
  }catch(e){if(seq===lookupSequence)status.textContent=e.message;}
 }
''')
lookup_span('function search(){',"dialog.querySelector('[data-price-clear-list]').onclick",r'''function search(){
  const value=query.value.trim();clearResult();if(!value){openPricePicker();return;}
  pickerQuery.value=value;lookupSearch(value,true);
 }
 let pickerTimer;
 pickerQuery.oninput=()=>{clearTimeout(pickerTimer);lookupSequence++;pickerTimer=setTimeout(()=>lookupSearch(pickerQuery.value.trim()),180);};
 pickerQuery.addEventListener('keydown',event=>{if(event.key==='Enter'){event.preventDefault();event.stopPropagation();clearTimeout(pickerTimer);lookupSearch(pickerQuery.value.trim());}});
''')
lookup_span('function listTypedMatches(){',"query.addEventListener('keydown'",r'''function listTypedMatches(){pickerQuery.value=query.value.trim();lookupSearch(pickerQuery.value);}
 function finishScan(){cancelScan();search();}
''')
# Clear and close have distinct handlers in the current original UI.
lookup_replace("cancelScan();clearResult();matchesPanel.hidden=true;status.textContent='';return;","lookupSequence++;cancelScan();clearResult();matchesPanel.hidden=true;status.textContent='';return;")
lookup_replace("cancelScan();clearResult();matchesPanel.hidden=true;\n  if(dialog.classList.contains('handheld-lookup'))homeMenu.click();","lookupSequence++;cancelScan();clearResult();matchesPanel.hidden=true;\n  if(dialog.classList.contains('handheld-lookup'))homeMenu.click();")
# The scanner debounce must use SQL rather than the original in-memory catalog.
lookup_span(" query.oninput=()=>{"," query.addEventListener('blur',cancelScan);",r''' query.oninput=()=>{
  lookupSequence++;cancelScan();
  if(!dialog.classList.contains('handheld-lookup')){listTypedMatches();return;}
  if(!query.value.trim()){clearResult();matchesPanel.hidden=true;status.textContent='';return;}
  scanEdited=true;
  scanTimer=setTimeout(()=>{
   scanTimer=null;
   if(!dialog.open||document.activeElement!==query)return;
   search();
  },220);
 };
''')
# Vista previa: the saved choice is read when the dialog opens (a change made meanwhile wins) and saved when it changes.
lookup_replace("previewCheck.onchange=()=>{printDesignService.setPreview(previewCheck.checked);};","let sqlPreviewSeq=0;previewCheck.onchange=()=>{sqlPreviewSeq++;printDesignService.setPreview(previewCheck.checked);};")
lookup_replace("previewCheck.checked=printDesignService.getPreview();","previewCheck.checked=printDesignService.getPreview();{const opened=++sqlPreviewSeq;fetch('/api/designs/preview',{cache:'no-store'}).then(r=>r.ok?r.json():null).then(d=>{if(d&&typeof d.enabled==='boolean'&&opened===sqlPreviewSeq){printDesignService.loadPreview(d.enabled);previewCheck.checked=d.enabled;}}).catch(()=>{});}")
lookup_replace("printList.clear();renderPrintList();query.value='';clearResult();","lookupSequence++;cancelScan();printList.clear();renderPrintList();query.value='';clearResult();")
lookup_span('function latestPrintModels(){',' let preparingPrint=false;',r'''async function latestPrintModels(){
  const result=await handheldApi('/api/designs');
  if(result.state)cediValidatePrintDesigns(result.state);
  printDesignService.loadOrientations?.(result.state?.orientations);
  return result.state?.printModels;
 }
''')
lookup_span('function buildPrintBatch(models){',' function printReturned(',r'''async function buildPrintBatch(models){
  const ids=[...printList];
  const products=[];
  for(const id of ids){const product=await sqlPrintProduct(id);sqlPrintProducts.set(id,product);products.push(product);}
  return printDesignService.renderBatch(products,formatSelect.value,models);
 }
''')
lookup_replace('const batch=buildPrintBatch(models);','const batch=await buildPrintBatch(models);')
lookup_replace('const product=findArticleByKey(barcode);const row=body.insertRow();','const product=sqlPrintProducts.get(barcode);const row=body.insertRow();')
lookup_replace('lookupSequence++;cancelScan();printList.clear();renderPrintList();','lookupSequence++;cancelScan();printList.clear();sqlPrintProducts.clear();renderPrintList();')
# Compact Handheld result rows (see handheld_compact_css) fit six products per page instead of three cards.
lookup_replace("const perPage=dialog.classList.contains('handheld-lookup')?3:5;","const perPage=dialog.classList.contains('handheld-lookup')?6:5;")
lookup_replace("renderPrintList();dialog.showModal();focusPriceQuery();","renderPrintList();dialog.querySelector('#price-print-pending').textContent='Impresión con diseños SQL; confirme medidas y selección de impresora.';dialog.showModal();focusPriceQuery();")
s=s[:lookup_start]+lookup+s[lookup_end:]
# Apply the label-tax change only after splicing the lookup block; it is located
# before lookup_start in the original HTML, so changing it earlier invalidates the offsets.
replace("if(key==='IVA %'){const rate=cabysCatalog?.get(product.cabys)?.[2];","if(key==='IVA %'){if(Object.hasOwn(product,'sqlTaxRate'))return product.sqlTaxRate==null?'IVA sin registro':'IVA '+number(product.sqlTaxRate,2)+' %';const rate=cabysCatalog?.get(product.cabys)?.[2];")

# Keep the original article properties markup and styles; replace only storage handlers.
a=s.index('function installArticleProperties(){')
b=s.index('root.append(style,main);',a)+len('root.append(style,main);')
c=s.index('refreshArticleProperties=()=>',b)
d=s.index('item.onclick=',c)
e=s.index('\n}',d)+2
properties=(root/'scripts/native-article-properties.js').read_text(encoding='utf-8')
s=s[:b]+'\n'+properties+'\n}'+s[e:]

# Preserve the original XML module layout while replacing its cloud behavior.
a=s.index('function installXmlInboxModule(){')
b=s.index('root.append(style,main);',a)+len('root.append(style,main);')
c=s.index('\nfunction emptyCompanyHeader()',b)
s=s[:b]+r'''
const status=main.querySelector('[data-inbox-status]'),from=main.querySelector('[data-inbox-from]'),to=main.querySelector('[data-inbox-to]'),mail=main.querySelector('[data-inbox-mail]');
for(const x of main.querySelectorAll('fieldset button,fieldset input,fieldset select,[data-inbox-files]'))x.disabled=true;
const accountBox=main.querySelector('[data-inbox-accounts]');
const addAccount=main.querySelector('[data-inbox-add]'),saveAccount=main.querySelector('[data-inbox-save]');
const secure=location.protocol==='https:' || location.protocol==='http:';
let savedAccounts=[];
const picker=window.document.createElement('select');picker.setAttribute('aria-label','Correo para cargar XML');
// The mail to load by hand sits with the dates and "Cargar XML desde correos"; Cuentas de correo only lists the accounts.
{const label=window.document.createElement('label');label.className='xml-mail-picker';label.append('Correo',picker);picker.style.cssText='width:auto;min-width:320px;max-width:100%';const dates=from.closest('label');if(dates)dates.before(label);else accountBox.before(picker);}
const note=window.document.createElement('p');note.textContent='Agregue o quite cuentas aquí; el correo para cargar a mano se elige abajo, junto a las fechas. La sincronización automática corre en el servidor aunque esta pantalla esté cerrada.';if(location.protocol==='http:'){note.textContent+=' HTTP de pruebas: use datos y credenciales desechables.';}
accountBox.after(note);
addAccount.disabled=!secure;saveAccount.disabled=true;
// Sincronizar cada N minutos (schema 33): the server reads the saved Gmail accounts on its own timer, as the
// 1.97 cloud cron did; this screen only turns it on or off and shows the last round of each account.
const interval=main.querySelector('[data-sync-minutes]'),toggle=main.querySelector('[data-sync-toggle]'),syncStatus=main.querySelector('[data-sync-status]');
let enabledMinutes=0,lastManualTo=null,lastSyncSeen='';
const syncDate=new Intl.DateTimeFormat('es-CR',{weekday:'long',day:'numeric',month:'long',year:'numeric',hour:'2-digit',minute:'2-digit',second:'2-digit',hourCycle:'h23',timeZone:'America/Costa_Rica'});
function showPlan(plan){
 const stamps=plan.completed||[];
 main.querySelector('[data-sync-completed]').textContent=stamps.length?'Última sincronización: '+stamps.map(account=>(stamps.length>1?account.email+' · ':'')+(account.completed_at?syncDate.format(account.completed_at)+' · Cantidad de XML: '+(account.xml_count??'Sin registro'):'Pendiente')).join(' | '):'';
 enabledMinutes=plan.minutes;
 if(enabledMinutes)interval.value=String(enabledMinutes);
 interval.disabled=Boolean(enabledMinutes);
 toggle.setAttribute('aria-checked',String(Boolean(enabledMinutes)));
 toggle.title=enabledMinutes?'Desactivar sincronización':'Activar sincronización';
 syncStatus.textContent=plan.notice||'';
 // New XML saved by the server appear in the table without reloading the screen.
 const seen=JSON.stringify(stamps);if(lastSyncSeen&&seen!==lastSyncSeen&&!busy)refreshSql();lastSyncSeen=seen;
}
async function loadPlan(){try{showPlan(await api('/api/purchases/inbox/sync'));}catch(e){syncStatus.textContent=e.message;}}
toggle.onclick=async()=>{
 toggle.disabled=true;
 try{showPlan(await api('/api/purchases/inbox/sync',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({minutes:enabledMinutes?0:Number(interval.value),since:lastManualTo})}));}
 catch(e){syncStatus.textContent=e.message;}
 finally{toggle.disabled=false;}
};
interval.disabled=false;toggle.disabled=false;
window.setInterval(()=>{if(!main.hidden&&!window.document.hidden)loadPlan();},60000);
installDocumentMailSettings(main,accountBox);
for(const x of main.querySelectorAll('.document-mail-settings button,.document-mail-settings input,.document-mail-settings select'))x.disabled=false;
function accountButton(label,fn){const b=window.document.createElement('button');b.type='button';b.textContent=label;b.onclick=fn;return b;}
function accountInput(row,label,type,value=''){const l=window.document.createElement('label');l.textContent=label;const i=window.document.createElement('input');i.type=type;i.value=value;i.autocomplete=type==='password'?'new-password':'off';l.append(i);row.append(l);return i;}
async function loadAccounts(){
 const selected=picker.value;
 savedAccounts=await api('/api/purchases/inbox/accounts');
 picker.replaceChildren();const empty=window.document.createElement('option');empty.value='';empty.textContent='Seleccione un correo';picker.append(empty);
 // Schema 45: several accounts, Gmail and Hotmail mixed; "Todas las cuentas" loads the XML of every one.
 if(savedAccounts.length>1)picker.append(new Option('Todos los correos ('+savedAccounts.length+')','*'));
 accountBox.replaceChildren();saveAccount.disabled=true;
 for(const a of savedAccounts){
 const kindName=a.provider==='outlook'?'Hotmail':'Gmail';
 const o=window.document.createElement('option');o.value=a.id;o.textContent=a.email+' ('+kindName+')';picker.append(o);
 const row=window.document.createElement('div');row.className='xml-account-row';
 const title=window.document.createElement('span');title.textContent=a.email+' | '+kindName+' | Receptor: '+(a.receiverId||'todos los XML');row.append(title);
 const remove=accountButton('Quitar',async()=>{if(!secure||!await pos365Confirm('¿Quitar esta cuenta de correo?',{ok:'Quitar'}))return;try{await api('/api/purchases/inbox/accounts/'+encodeURIComponent(a.id),{method:'DELETE'});await loadAccounts();}catch(e){status.textContent=e.message;}});remove.disabled=!secure;row.append(remove);accountBox.append(row);
 }
 if(selected==='*'&&savedAccounts.length>1)picker.value='*';else if(savedAccounts.some(a=>a.id===selected))picker.value=selected;else if(savedAccounts.length===1)picker.value=savedAccounts[0].id;else if(savedAccounts.length>1)picker.value='*';
 mail.disabled=busy||!picker.value;
 main.dispatchEvent(new Event('gmail-accounts-updated'));
}
picker.onchange=()=>{mail.disabled=busy||!picker.value;};
addAccount.onclick=()=>{
 if(!secure||accountBox.querySelector('[data-new-mail-account]'))return;
 const row=window.document.createElement('div');row.dataset.newMailAccount='1';row.className='xml-account-row';
 // Gmail: app password, as before. Hotmail / Outlook: Microsoft no longer takes passwords from other programs, so
 // the server asks Microsoft for a code, the user types it at microsoft.com/link, and this screen waits until
 // Microsoft says yes; the server then opens the inbox once and saves the account.
 const kindLabel=window.document.createElement('label');kindLabel.textContent='Tipo de correo';
 const kind=window.document.createElement('select');kind.append(new Option('Gmail','gmail'),new Option('Hotmail / Outlook','outlook'));kindLabel.append(kind);row.append(kindLabel);
 const email=accountInput(row,'Correo','email'),password=accountInput(row,'Contraseña de aplicación','password'),receiver=accountInput(row,'Cédula receptora (déjela vacía para traer todos los XML)','text'),clientId=accountInput(row,'ID de aplicación Microsoft (lo da el técnico)','text');
 const passwordLabel=password.parentElement,clientLabel=clientId.parentElement;
 const help=window.document.createElement('div');help.className='xml-account-row';help.dataset.microsoftHelp='1';help.hidden=true;help.setAttribute('role','status');
 let polling=0;
 const payload=()=>({email:email.value.trim(),password:password.value,receiverId:receiver.value.trim()});
 function helpLine(...parts){const line=window.document.createElement('p');line.style.margin='4px 0';line.append(...parts);help.append(line);return line;}
 async function connectMicrosoft(){
  if(!secure)return;const token=++polling;row.inert=true;help.hidden=false;help.replaceChildren();helpLine('Pidiendo el código a Microsoft…');
  try{
   const d=await api('/api/purchases/inbox/accounts/microsoft/start',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({email:email.value.trim(),receiverId:receiver.value.trim(),clientId:clientId.value.trim()})});
   help.replaceChildren();
   const link=window.document.createElement('a');link.href=d.url;link.target='_blank';link.rel='noopener';link.textContent=d.url.replace('https://','');
   helpLine('1. Abra esta página de Microsoft: ',link);
   const code=window.document.createElement('strong');code.textContent=d.userCode;code.style.fontSize='1.3em';code.style.letterSpacing='2px';
   const copy=accountButton('Copiar código',async()=>{try{await navigator.clipboard.writeText(d.userCode);copy.textContent='Copiado';}catch{copy.textContent='Cópielo a mano';}});
   helpLine('2. Escriba este código: ',code,' ',copy);
   helpLine('3. Entre con '+email.value.trim()+' y acepte el permiso. Esta pantalla se actualiza sola cuando Microsoft confirme.');
   const waiting=helpLine('Esperando a Microsoft…');
   helpLine(accountButton('Cancelar',()=>{polling++;help.remove();row.remove();saveAccount.disabled=true;}));
   const ends=Date.now()+d.expiresIn*1000;
   while(token===polling&&Date.now()<ends){
    await new Promise(r=>window.setTimeout(r,Math.max(2,d.interval)*1000));
    if(token!==polling)return;
    const r=await api('/api/purchases/inbox/accounts/microsoft/poll',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({id:d.id})});
    if(r.ok){polling++;status.textContent='Cuenta Hotmail '+r.email+' conectada y guardada. Ya puede cargar XML y enviar PDF con ella.';row.remove();help.remove();await loadAccounts();return;}
    waiting.textContent='Esperando a Microsoft… ('+new Date().toLocaleTimeString('es-CR')+')';
   }
   if(token===polling)throw Error('El código venció. Pulse otra vez Conectar con Microsoft.');
  }catch(e){if(token!==polling)return;help.replaceChildren();helpLine(e.message);row.inert=false;}
 }
 const test=accountButton('Probar conexión',()=>sendAccount(true)),connect=accountButton('Conectar con Microsoft',connectMicrosoft);
 function showKind(){const ms=kind.value==='outlook';passwordLabel.hidden=ms;clientLabel.hidden=!ms;test.hidden=ms;connect.hidden=!ms;saveAccount.disabled=ms;email.placeholder=ms?'nombre@hotmail.com':'nombre@gmail.com';help.hidden=true;}
 kind.onchange=showKind;
 api('/api/purchases/inbox/accounts/microsoft').then(d=>{if(!clientId.value)clientId.value=d.clientId||'';}).catch(()=>{});
 async function sendAccount(test){
 if(!secure)return;row.inert=true;saveAccount.disabled=true;
 try{await api('/api/purchases/inbox/accounts'+(test?'/test':''),{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(payload())});status.textContent=test?'Conexión correcta.':'Cuenta guardada.';if(!test){password.value='';await loadAccounts();}}
 catch(e){status.textContent=e.message;}finally{row.inert=false;saveAccount.disabled=!accountBox.querySelector('[data-new-mail-account]')||kind.value!=='gmail';}
 }
 row.append(test,connect,accountButton('Cancelar',()=>{polling++;password.value='';help.remove();row.remove();saveAccount.disabled=true;}));
 accountBox.append(row,help);saveAccount.onclick=()=>{if(kind.value==='gmail')sendAccount(false);};showKind();email.focus();
};
from.value=cashOutToday().slice(0,8)+'01';to.value=cashOutToday();
let rows=[],page=0,busy=false;mail.disabled=true;
const head=main.querySelector('.xml-inbox-table thead'),body=main.querySelector('.xml-inbox-table tbody');
const prev=main.querySelector('[data-inbox-prev]'),next=main.querySelector('[data-inbox-next]');
const hr=window.document.createElement('tr');for(const label of ['Detalle','Estado SQL','Estado Hacienda','Tipo','Correo','Fecha','Cédula emisor','Emisor','Tipo de proveedor','Receptor','Clave electrónica','Moneda','Subtotal bruto','Descuento','Subtotal neto','IVA','Otros cargos','Total']){const th=window.document.createElement('th');th.textContent=label;hr.append(th);}head.append(hr);
async function showSqlLines(d){
 const lines=await api('/api/purchases/inbox/'+encodeURIComponent(d.key)+'/lines');
 // The SQL screen replaced the original module, which built this window; build it here the first time.
 let dialog=main.querySelector('dialog:has([data-inbox-document])');
 if(!dialog){
  dialog=window.document.createElement('dialog');dialog.className='cabys-dialog xml-inbox-detail';dialog.setAttribute('aria-labelledby','xml-inbox-detail-title');
  dialog.innerHTML='<header><h3 id="xml-inbox-detail-title">Artículos del XML</h3><button type="button" data-inbox-close>Regresar</button></header><p data-inbox-document></p><details data-inbox-response hidden><summary>Ver respuesta de Hacienda</summary><p></p></details><p>Valores originales del XML. La firma, el esquema y la aceptación de Hacienda no se han verificado.</p><div class="xml-inbox-table" tabindex="0" role="region" aria-label="Artículos del XML"><table><thead></thead><tbody></tbody></table></div>';
  main.append(dialog);const shown=dialog;dialog.querySelector('[data-inbox-close]').onclick=()=>shown.close();
 }
 dialog.querySelector('[data-inbox-document]').textContent=d.supplier+' · '+d.key+' · '+d.currency;
 const response=dialog.querySelector('[data-inbox-response]');if(response)response.hidden=true;
 const head=dialog.querySelector('thead'),body=dialog.querySelector('tbody');head.replaceChildren();body.replaceChildren();
 // Same table as the Excel and the PDF (scripts/native-xml-lines.js): IVA % only, 2 decimals, codes as text.
 const table=xmlLinesTable(lines);
 const hr=window.document.createElement('tr');for(const label of table.header){const th=window.document.createElement('th');th.textContent=label;hr.append(th);}head.append(hr);
 for(const row of table.rows){const tr=window.document.createElement('tr');
 row.forEach((v,c)=>{const td=window.document.createElement('td');td.textContent=table.text.has(c)?(v||(c>0&&c<=table.max?'—':'')):xmlFixed(v);if(!table.text.has(c))td.style.textAlign='right';tr.append(td);});body.append(tr);}
 // Descargar Excel / PDF of this XML, next to Regresar.
 if(!dialog.querySelector('[data-inbox-export]')){
  const close=dialog.querySelector('[data-inbox-close]');const tools=window.document.createElement('span');tools.style.cssText='display:inline-flex;gap:8px;align-items:center;flex-wrap:wrap;margin-left:auto;margin-right:8px';
  tools.innerHTML='<span data-inbox-export-status role="status" style="font-size:12px"></span><button type="button" data-inbox-export="xlsx">Descargar Excel</button><button type="button" data-inbox-export="pdf">Descargar PDF</button>';
  close.before(tools);
  for(const button of tools.querySelectorAll('[data-inbox-export]'))button.onclick=async()=>{const current=dialog.xmlCurrent,note=tools.querySelector('[data-inbox-export-status]');if(!current)return;button.disabled=true;note.textContent='Preparando…';
   try{if(button.dataset.inboxExport==='pdf')await xmlLinesPdfDownload(current.d,current.lines);else await xmlLinesExcel(current.d,current.lines);note.textContent='Descargado. Búsquelo en Descargas.';}
   catch(e){note.textContent=e.message;}finally{button.disabled=false;}};
 }
 dialog.xmlCurrent={d,lines};const exportNote=dialog.querySelector('[data-inbox-export-status]');if(exportNote)exportNote.textContent='';
 const prior=dialog.querySelector('[data-sql-reconciliation]');if(prior)prior.remove();
 if(d.type==='FacturaElectronica'&&d.status==='Pending'){
  const panel=window.document.createElement('section');panel.dataset.sqlReconciliation='1';
  const title=window.document.createElement('h4');title.textContent='Conciliación de artículos con SQL Server';panel.append(title);
  const report=window.document.createElement('p');report.textContent='Consultando catálogo SQL…';panel.append(report);dialog.append(panel);
  if(!dialog.open)dialog.showModal();
  try{
   const matches=await api('/api/purchases/registration/reconcile/'+encodeURIComponent(d.key));
   const found=matches.filter(m=>m.status==='Matched').length;
   report.textContent=found+' de '+matches.length+' líneas con coincidencia única. Esta revisión no registra la compra ni modifica existencias.';
   const list=window.document.createElement('ul');panel.append(list);
   for(const m of matches){const li=window.document.createElement('li');const state=m.status==='Matched'?'Coincidencia':m.status==='Missing'?'Sin artículo':'Coincidencia ambigua';li.textContent='Línea '+m.number+' · '+m.name+' · '+state+(m.candidates.length?' · '+m.candidates.map(p=>p.code+' '+p.name).join(' / '):'');list.append(li);}
  }catch(e){report.textContent=e.message;}
 }
 if(!dialog.open)dialog.showModal();
}
function renderSql(){
 body.replaceChildren();
 page=Math.max(0,Math.min(page,Math.max(0,Math.ceil(rows.length/15)-1)));
 for(const d of rows.slice(page*15,page*15+15)){
 const tr=window.document.createElement('tr'),td=window.document.createElement('td');
 const view=window.document.createElement('button');view.type='button';view.textContent='Ver artículos';view.onclick=async()=>{view.disabled=true;try{await showSqlLines(d);}catch(e){status.textContent=e.message;}finally{view.disabled=false;}};td.append(view);
 const purchase=window.document.createElement('button');purchase.type='button';purchase.textContent='Ingresar compras';purchase.disabled=d.type!=='FacturaElectronica'||d.status!=='Pending';purchase.onclick=async()=>{
 purchase.disabled=true;
 try{
 // Same as Compras → XML…: the 1.97 purchase screen opens with this XML loaded (supplier, articles and amounts).
 const raw=await api('/api/purchases/inbox/'+encodeURIComponent(d.key)+'/xml');
 const bytes=new TextEncoder().encode(raw.xml);
 await openInboxDocumentInPurchases({type:d.type,originalXml:{filename:d.key+'.xml',byteLength:bytes.byteLength,base64:encodeXmlBytes(bytes)}});
 }catch(e){status.textContent=e.message;}finally{purchase.disabled=false;}
 };td.append(purchase);
 // Schema 51: Desactivar keeps the XML in the list (grey, Inactivo), out of Productos de los XML and of Compras; Activar undoes it.
 if(d.active===false){purchase.disabled=true;tr.style.opacity='.55';}
 const toggle=window.document.createElement('button');toggle.type='button';toggle.textContent=d.active===false?'Activar':'Desactivar';toggle.onclick=async()=>{
 const activate=d.active===false;
 if(!activate&&!await xmlAsk('¿Desactivar este XML?',d.supplier+'\n'+d.key+'\n\nSe queda en la lista en gris, no sale en Productos de los XML y no se puede ingresar como compra. Puede activarlo otra vez cuando quiera.','Sí, desactivar','No'))return;
 toggle.disabled=true;
 try{await api('/api/purchases/inbox/'+encodeURIComponent(d.key)+'/active',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({active:activate})});d.active=activate;renderSql();status.textContent=activate?'XML activado.':'XML desactivado. Puede activarlo otra vez con el botón Activar.';}
 catch(e){toggle.disabled=false;status.textContent=e.message;await xmlAsk('No se pudo '+(activate?'activar':'desactivar'),e.message,'Entendido',null);}
 };td.append(toggle);tr.append(td);
 // Schema 46: answer of Hacienda (its detail on hover) and the receiver with name and cédula.
 const receptor=(d.receiverName||'Sin nombre')+' · '+(d.receiverId||'sin cédula');
 // Short words for the state and the type; the amounts come from the XML (Subtotal neto is the total without IVA).
 // An XML whose purchase was annulled in Compras shows Anulado.
 const state=d.active===false?'Inactivo':d.purchaseStatus==='annulled'?'Anulado':{Pending:'Pendiente',Registered:'Ingresado'}[d.status]||d.status;
 // Fecha: the issue day as the XML states it (its own time zone), day/month/year.
 const day=/^(\d{4})-(\d{2})-(\d{2})/.exec(String(d.date||''));const issued=day?day[3]+'/'+day[2]+'/'+day[1]:String(d.date||'');
 const kind={FacturaElectronica:'FE',NotaCreditoElectronica:'NC',NotaDebitoElectronica:'ND',TiqueteElectronico:'TE'}[d.type]||'Otros';
 const money=v=>v==null?'—':Number(v).toFixed(2);
 // Correo: the mail account the XML was read from (schema 50); older ones get it when loaded again from their mail.
 const cells=[[state],[d.hacienda||'Pendiente',d.haciendaDetail],[kind,d.type],[d.sourceEmail||'Sin registro',d.sourceEmail?'':'Se guardó antes de registrar el correo; se completa al cargarlo otra vez desde su correo.'],[issued,String(d.date||'')],[d.supplierId],[d.supplier],[d.supplierKind||'No asignado'],[receptor],[d.key],[d.currency],[money(d.gross)],[money(d.discount)],[money(d.net)],[money(d.vat)],[money(d.other)],[d.total]];
 for(const [v,hint] of cells){const cell=window.document.createElement('td');cell.textContent=v??'';if(hint)cell.title=hint;tr.append(cell);}body.append(tr);
 }
 main.querySelector('[data-inbox-summary]').textContent=rows.length+' comprobantes SQL (máximo 500)';
 main.querySelector('[data-inbox-page]').textContent=(page+1)+' / '+Math.max(1,Math.ceil(rows.length/15));prev.disabled=page===0;next.disabled=(page+1)*15>=rows.length;
}
prev.onclick=()=>{page--;renderSql();};next.onclick=()=>{page++;renderSql();};
async function api(url,opt){const r=await fetch(url,{cache:'no-store',...opt});const d=await r.json().catch(()=>({}));if(!r.ok)throw Error(d.error||d.detail||('HTTP '+r.status));return d;}
async function refreshSql(){try{rows=await api('/api/purchases/inbox/');page=0;renderSql();}catch(e){status.textContent=e.message;}}
mail.onclick=async()=>{if(busy||!picker.value)return;const chosen=picker.value==='*'?savedAccounts.slice():savedAccounts.filter(a=>a.id===picker.value);if(!chosen.length)return;busy=true;picker.disabled=true;mail.disabled=true;try{
 let inserted=0,duplicate=0,ignored=0,errors=0,responses=0;const failed=[];
 // One account after another; a failing account does not stop the others.
 for(const account of chosen){
  status.textContent='Consultando '+account.email+(chosen.length>1?' ('+(chosen.indexOf(account)+1)+' de '+chosen.length+')':'')+'…';
  try{
   let offset=0;
   for(let batch=0;batch<100;batch++){const d=await api('/api/purchases/inbox/search',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({from:from.value,to:to.value,offset,accountId:account.id})});inserted+=d.inserted;duplicate+=d.duplicate;ignored+=d.ignored;errors+=d.errors;responses+=d.responses||0;if(!d.remaining)break;if(d.nextOffset<=offset||batch===99)throw Error('Consulta parcial; reduzca el rango.');offset=d.nextOffset;}
  }catch(e){failed.push(account.email+': '+e.message);}
 }
 status.textContent=(chosen.length>1?'Cuentas revisadas: '+(chosen.length-failed.length)+' de '+chosen.length+' | ':'')+'Nuevos: '+inserted+' | Respuestas Hacienda: '+responses+' | Duplicados: '+duplicate+' | Ignorados: '+ignored+' | Errores: '+errors+(failed.length?' | Sin revisar: '+failed.join(' · '):'');
 if(failed.length<chosen.length)lastManualTo=[to.value,cashOutToday()].sort()[0];
 }catch(e){status.textContent=e.message;}finally{await refreshSql();busy=false;picker.disabled=false;mail.disabled=!picker.value;}};
refreshXmlInbox=()=>{if(!main.hidden)refreshSql();};
// Productos de los XML · Reporte por línea (as in 1.97, under the table): the lines of every XML issued in the range,
// read from SQL (/api/purchases/inbox/products). Code and product name filter the lines here; Excel and PDF use the
// same builders as 1.97.
next.parentElement.insertAdjacentHTML('afterend','<fieldset style="margin-top:14px"><legend>Productos de los XML · Reporte por línea</legend><div class="xml-inbox-range"><label>Fecha emisión XML · Desde<input type="date" data-products-from></label><label>Fecha emisión XML · Hasta<input type="date" data-products-to></label><button type="button" data-products-consult>Consultar</button><button type="button" data-products-export="xlsx">Descargar Excel</button><button type="button" data-products-export="pdf">Descargar PDF</button></div><div class="xml-inbox-range"><label>Proveedor / emisor<input data-product-provider placeholder="Buscar proveedor"></label><label>Cédula jurídica<input data-product-id placeholder="Buscar cédula"></label><label>Código producto<input data-product-code placeholder="Buscar código"></label><label>Nombre producto<input data-product-name placeholder="Buscar producto"></label></div><div class="xi-note" data-products-count aria-live="polite">Elija las fechas y pulse Consultar.</div><div class="xml-inbox-table" tabindex="0" role="region" aria-label="Productos de los XML"><table><thead><tr><th>Consecutivo</th><th>Emisor / proveedor</th><th>Cédula emisor</th><th>Emisión</th><th>Tipo</th><th>Línea</th><th>Código</th><th>Producto</th><th>Cantidad</th><th>Costo</th><th>Descuento</th><th>Impuestos</th><th>Total línea</th><th>Moneda</th></tr></thead><tbody data-product-rows></tbody></table></div><div class="actions"><button type="button" data-products-prev disabled>Anterior</button><span data-products-page aria-live="polite"></span><button type="button" data-products-next disabled>Siguiente</button></div><p class="xi-note" data-products-status role="status"></p></fieldset>');
{
 const pq=s=>main.querySelector(s),panel=pq('[data-products-consult]').closest('fieldset'),pstatus=pq('[data-products-status]');
 let docs=[],applied=null,ppage=0;
 const norm=v=>normalizeCabysText(String(v||''));
 const groups=()=>applied?docs.map(d=>({...d,rows:d.rows.filter(r=>norm(r.name).includes(norm(applied.name))&&(!applied.code||r.codes.some(c=>norm(c.code).includes(norm(applied.code)))))})).filter(d=>d.rows.length):[];
 const values=(d,r)=>[d.invoice,d.issuer.name,d.issuer.identification,d.date.slice(0,10),inboxXmlTypeCode(d.type),r.number,r.codes.map(c=>c.type+': '+c.code).join(', '),r.name,Number(r.quantity),Number(r.cost),Number(r.discount),Number(r.netTax),Number(r.total),d.currency];
 function paintProducts(){
  const rows=groups().flatMap(d=>d.rows.map(r=>values(d,r)));
  const pages=Math.max(1,Math.ceil(rows.length/15));ppage=Math.max(0,Math.min(ppage,pages-1));
  const body=pq('[data-product-rows]');body.replaceChildren();
  for(const v of rows.slice(ppage*15,ppage*15+15)){const tr=body.insertRow();for(const x of v)tr.insertCell().textContent=x;}
  pq('[data-products-count]').textContent=rows.length+' líneas de producto';
  pq('[data-products-page]').textContent='Página '+(ppage+1)+' de '+pages;
  pq('[data-products-prev]').disabled=ppage===0;pq('[data-products-next]').disabled=ppage+1>=pages;
 }
 pq('[data-products-prev]').onclick=()=>{ppage--;paintProducts();};pq('[data-products-next]').onclick=()=>{ppage++;paintProducts();};
 const consult=pq('[data-products-consult]');
 consult.onclick=async()=>{
  const [from,to,provider,id,code,name]=['products-from','products-to','product-provider','product-id','product-code','product-name'].map(f=>pq('[data-'+f+']').value.trim());
  if(from&&to&&from>to){pstatus.textContent='La fecha inicial no puede ser posterior a la final.';return;}
  consult.disabled=true;pstatus.textContent='Consultando XML en SQL Server…';
  try{
   const params=new URLSearchParams({provider,id});if(from)params.set('from',from);if(to)params.set('to',to);
   docs=await api('/api/purchases/inbox/products?'+params);applied={from,to,code,name};ppage=0;paintProducts();
   pstatus.textContent='Consulta aplicada: '+docs.length+' comprobantes.';
  }catch(e){pstatus.textContent=e.message;}finally{consult.disabled=false;}
 };
 for(const button of panel.querySelectorAll('[data-products-export]')){
  button.onclick=async()=>{
   button.disabled=true;
   try{
    const selected=groups();if(!selected.length)throw Error('No hay productos en la consulta. Pulse Consultar primero.');
    const dates=selected.map(d=>d.date.slice(0,10)).sort(),from=applied.from||dates[0],to=applied.to||dates.at(-1),kind=button.dataset.productsExport;
    const header=Array.from(panel.querySelectorAll('thead th'),c=>c.textContent);
    const bytes=kind==='pdf'?Uint8Array.from(buildInboxXmlPdf(selected,from,to,true),ch=>ch.charCodeAt(0)):await buildCediWorkbook([{name:'Productos',data:[header,...selected.flatMap(d=>d.rows.map(r=>values(d,r)))],money:-1,widths:[27,38,20,16,12,10,42,55,15,18,18,18,18,12]}]);
    if(bytes.byteLength>12000000)throw Error('Divida la consulta para reducir el tamaño del reporte.');
    const filename='POS365-productos-XML-'+from+'-a-'+to+'.'+kind,url=URL.createObjectURL(new Blob([bytes],{type:kind==='pdf'?'application/pdf':'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'}));
    const a=window.document.createElement('a');a.href=url;a.download=filename;window.document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),30000);
    pstatus.textContent='Descarga solicitada: '+filename+' ('+selected.length+' comprobantes y '+selected.reduce((n,d)=>n+d.rows.length,0)+' líneas). Búsquela en Descargas.';
   }catch(e){pstatus.textContent=e.message;}finally{button.disabled=false;}
  };
 }
}
'''+(root/'scripts/native-purchases.js').read_text(encoding='utf-8')+'\n'+(root/'scripts/native-xml-lines.js').read_text(encoding='utf-8')+r'''

for(const other of menu.querySelectorAll('.menu-item')){if(other===item)continue;const previous=other.onclick;other.onclick=function(...args){main.hidden=true;item.classList.remove('selected');item.removeAttribute('aria-current');return previous?.apply(this,args);};}
item.onclick=()=>{showConfiguration(false);for(const view of Array.from(root.children).filter(view=>view.tagName==='MAIN'))view.hidden=view!==main;menu.querySelectorAll('.menu-item').forEach(b=>{b.classList.remove('selected');b.removeAttribute('aria-current');});main.hidden=false;item.classList.add('selected');item.setAttribute('aria-current','page');refreshSql();loadPlan();loadAccounts().catch(e=>{status.textContent=e.message;mail.disabled=true;});};
 {const original197=purchasesMenu.onclick;purchasesMenu.onclick=function(...args){sqlPurchaseMain.hidden=true;const result=original197?.apply(this,args);window.sqlPurchasesLoad?.();return result;};}
 for(const other of menu.querySelectorAll('.menu-item')){if(other===purchasesMenu)continue;const previous=other.onclick;other.onclick=function(...args){sqlPurchaseMain.hidden=true;return previous?.apply(this,args);};}

}
'''+s[c:]

# Compras with the 1.97 screen (schema 34), part 1: new purchases typed or searched on that screen.
# Its articles come from SQL (by code when Enter/change is pressed, and in F2 · Buscar artículo) into the
# same catalog map the screen reads; Procesar sends the document to /api/purchases/original, which posts the
# stock, cost and CXP in one transaction. Returns, orders, modification, XML/Excel and the cash purchase from
# Control de salidas come later and are stopped with a message before anything is saved.
# Part 2 (schema 35): returns (D-00001), Modificación and Exclusión are saved in SQL too.
# Schema 36: purchases Contado (also the one opened from Control de salidas → Ir compras) get their entry there.
replace("function searchPurchaseProducts(){\npurchaseProductMatches=searchPurchaseCatalog(purchaseSearchCandidates || allArticleRecords(),purchaseProductQuery.value);\npurchaseProductIndex=0;renderPurchaseProducts();\n}",
r"""var sqlPurchaseFetched=new Set(),sqlPurchaseHooked=false,sqlPurchaseSearchSeq=0,sqlPurchaseSearchTimer=0;
async function sqlPurchaseApi(url,options){const r=await fetch(url,{cache:'no-store',...options});const d=await r.json().catch(()=>({}));if(!r.ok)throw Error(d.error||'Compras SQL no respondió (HTTP '+r.status+').');return d;}
async function sqlPurchaseProducts(params){const d=await sqlPurchaseApi('/api/purchases/original/products?'+new URLSearchParams(params));for(const p of d.items)savedTrialProducts.set(p.barcode||p.id,p);return d.items;}
function sqlPurchaseStatus(text){const status=purchasesMain.querySelector('[data-purchase-status]');if(status)status.textContent=text;}
function sqlHookPurchaseCodes(){
 if(sqlPurchaseHooked)return;sqlPurchaseHooked=true;
 const body=purchasesMain.querySelector('.purchase-table tbody');
 const prefetch=async event=>{
  const input=event.target;if(event.sqlReplay||input?.getAttribute?.('aria-label')!=='Código'||(event.type==='keydown'&&event.key!=='Enter'))return;
  if(input.closest('tr')?.dataset.xmlIndex!==undefined)return;
  const code=input.value.trim();if(!code||sqlPurchaseFetched.has(code))return;
  event.preventDefault();event.stopImmediatePropagation();
  try{await sqlPurchaseProducts({code});sqlPurchaseFetched.add(code);}catch(error){sqlPurchaseStatus(error.message);return;}
  const replay=event.type==='keydown'?new KeyboardEvent('keydown',{key:'Enter',bubbles:true,cancelable:true}):new Event('change',{bubbles:true});replay.sqlReplay=true;input.dispatchEvent(replay);
 };
 // On the table, not the tbody: the tbody's own Enter handler (capture) would otherwise run first, move to the
 // next line and stop the event before the article is fetched from SQL.
 const table=body.closest('table')||body;table.addEventListener('keydown',prefetch,true);table.addEventListener('change',prefetch,true);
}
window.sqlPurchasesLoad=async()=>{
 sqlHookPurchaseCodes();sqlPurchaseFetched.clear();
 try{const d=await sqlPurchaseApi('/api/purchases/original');trialPurchases=d.records;const o=await sqlPurchaseApi('/api/purchases/original/orders');purchaseOrders=o.orders;refreshPurchaseLedger();window.sqlShowPurchaseSequence?.();}
 catch(error){sqlPurchaseStatus('No se pudieron cargar las compras registradas: '+error.message);}
};
// Modificación sends the version it started from, so a change made meanwhile by someone else is not overwritten.
// A purchase Contado makes its Control de salidas entry; a manual entry for the same invoice is linked only after the person confirms it.
window.sqlPurchaseSave=async(record,base)=>{
 let body=base?{...record,sqlBase:base.modifiedAt||base.date}:record;
 for(let attempt=0;attempt<2;attempt++){
  const r=await fetch('/api/purchases/original',{method:'POST',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});const d=await r.json().catch(()=>({}));
  if(r.ok){sqlPurchaseFetched.clear();return d.record;}
  if(r.status===409&&d.confirmCashOut&&attempt===0){if(!window.confirm(d.error))throw Error('Compra pendiente. No se vinculó ni creó una salida.');body={...body,sqlLinkCashOut:d.confirmCashOut};continue;}
  throw Error(d.error||'Compras SQL no respondió (HTTP '+r.status+').');
 }
};
window.sqlPurchaseAnnul=async record=>{const d=await sqlPurchaseApi('/api/purchases/original/annul',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({id:record.id,version:record.modifiedAt||record.date})});sqlPurchaseFetched.clear();return d.record;};
// Archivo… (Excel): the articles of all the codes of the sheet come from SQL before the rows are matched.
window.sqlPurchaseCodesPrefetch=async codes=>{const list=[...new Set(codes.map(code=>String(code||'').trim()).filter(Boolean))];if(!list.length)return;const d=await sqlPurchaseApi('/api/purchases/original/products/lookup',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({codes:list})});for(const product of d.items)savedTrialProducts.set(product.barcode||product.id,product);};
// Orden de compra: the server gives the OC-00001 number and keeps the draft.
window.sqlPurchaseOrderSave=async order=>{const d=await sqlPurchaseApi('/api/purchases/original/orders',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(order)});return d.order;};
// The articles of an order's draft come from SQL before it is placed on the screen.
window.sqlPurchaseDraftPrefetch=async draft=>{
 const guid=/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i,ids=new Set(),codes=new Set();
 for(const row of draft?.rows||[]){if(guid.test(row.productKey||''))ids.add(row.productKey);else{const code=(row.values||[]).find(value=>value[0]==='Código')?.[1];if(code&&String(code).trim())codes.add(String(code).trim());}}
 if(ids.size)await sqlPurchaseProducts({ids:[...ids].join(',')});
 for(const code of codes)await sqlPurchaseProducts({code});
};
// The articles of a saved purchase or return come from SQL before it opens in Modificación.
window.sqlPurchasePrefetch=async record=>{const ids=[...new Set((record.lines||[]).map(line=>String(line.lotProductKey||'')).filter(key=>/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(key)))];if(ids.length)await sqlPurchaseProducts({ids:ids.join(',')});};
function searchPurchaseProducts(){
 if(purchaseSearchCandidates){purchaseProductMatches=searchPurchaseCatalog(purchaseSearchCandidates,purchaseProductQuery.value);purchaseProductIndex=0;renderPurchaseProducts();return;}
 clearTimeout(sqlPurchaseSearchTimer);const seq=++sqlPurchaseSearchSeq,q=purchaseProductQuery.value.trim();
 if(!q){purchaseProductMatches=[];purchaseProductIndex=0;renderPurchaseProducts();return;}
 sqlPurchaseSearchTimer=setTimeout(async()=>{let items=[];try{items=await sqlPurchaseProducts({q});}catch(error){sqlPurchaseStatus(error.message);}if(seq!==sqlPurchaseSearchSeq)return;purchaseProductMatches=items;purchaseProductIndex=0;renderPurchaseProducts();},250);
}""")
replace("const totals=['subtotalCents','discountCents','otherChargesCents','vatCents','totalCents'];\nfunction sequence(){",
 "window.sqlShowPurchaseSequence=()=>displayProcessSequence();\nconst totals=['subtotalCents','discountCents','otherChargesCents','vatCents','totalCents'];\nfunction sequence(){")
purchase_a=s.index('// Reuse a confirmed manual payment instead of creating a second cash outflow.')
purchase_b=s.index("documentMailPanel(dialog.querySelector('[data-purchase-report]'),{kind:'purchase',id:record.id,version:record.modifiedAt||record.date},record.supplier.email||'',true);\n",purchase_a)
purchase_b+=len("documentMailPanel(dialog.querySelector('[data-purchase-report]'),{kind:'purchase',id:record.id,version:record.modifiedAt||record.date},record.supplier.email||'',true);\n")
assert s[purchase_b:].startswith("}catch(error){show('No se pudo ingresar la compra'")
s=s[:purchase_a]+r"""// SQL: the server checks the document, gives the consecutive and posts stock, cost and CXP in one transaction.
// Precio 1 typed on a line (or loaded from Excel) changes the article's price, as in 1.97; returns do not.
const sqlPrice1=[];
if(!returning)for(const row of main.querySelectorAll('.purchase-table tbody tr')){
 if(row.dataset.excelPriceProvided!=='true')continue;
 const product=findArticleByKey(row.dataset.articleKey||row.dataset.xmlProductId||row.dataset.productBarcode);
 if(!product)throw new Error('El artículo del Precio 1 ya no está disponible.');
 const raw=purchaseInputValue(row,'Precio 1');if(raw===''||!Number.isFinite(Number(raw))||Number(raw)<0)throw new Error('Ingresá un Precio 1 igual o mayor que cero.');
 sqlPrice1.push({product:String(articleRecordKey(product)),price:normalizePrimaryPrice(Number(raw),product.currency)});
}
record.sqlPrice1=sqlPrice1;
// Articles created from the XML ("¿Desea crear este producto nuevo?") are saved in SQL with the purchase.
const sqlNewIds=new Set((record.lines||[]).map(line=>String(line.xmlProductId||'')).filter(id=>id.startsWith('xml-')));
record.sqlNewArticles=xmlPendingArticles.filter(p=>sqlNewIds.has(p.id)).map(p=>({id:p.id,name:p.name,cabys:p.cabys,codes:p.codes,general:p.details.general,costs:p.details.costs,prices:p.details.prices,promotions:p.details.promotions}));
// "Buscar coincidencia": the XML code of each line linked by hand stays with the chosen article (Código proveedor when
// it has none, otherwise Otros códigos). The new article it replaced is not created.
const sqlMatchRows=returning?[]:[...main.querySelectorAll('.purchase-table tbody tr[data-xml-match]')];
record.sqlCodeLinks=sqlMatchRows.map(row=>({product:row.dataset.xmlProductId||'',code:String(currentPurchaseXml?.rows[Number(row.dataset.xmlIndex)]?.providerCode||'').trim()})).filter(link=>link.product&&link.code);
const sqlMatchOriginals=new Set(sqlMatchRows.map(row=>row.dataset.xmlMatchOriginal).filter(Boolean));
record.sqlAttachments=await window.sqlPurchaseAttachmentsCommit(status);
status.textContent=returning?'Guardando devolución…':'Guardando compra…';
const saved=await window.sqlPurchaseSave(record,editing?.record);
const savedAt=editing?trialPurchases.findIndex(p=>p.id===editing.record.id):-1;
if(savedAt>=0)trialPurchases[savedAt]=saved;else trialPurchases.push(saved);
discardPurchaseDraft(false);
xmlPendingArticles=xmlPendingArticles.filter(p=>!sqlNewIds.has(p.id)&&!sqlMatchOriginals.has(p.id));
const sqlLinkText=(saved.codeLinks||[]).length?' Códigos del XML: '+saved.codeLinks.map(l=>l.code+' en '+l.article+' ('+l.text+')').join('; ')+'.':'';
refreshPurchaseLedger();refreshXmlInbox();
status.textContent=(returning?'Devolución ':'Compra ')+saved.sequence+(editing?' modificada.':' registrada.')+' Existencias por bodega actualizadas en SQL.'+(saved.cashOutId&&saved.credit==='Contado'?' Salida de contado registrada en Control de salidas.':'')+sqlLinkText;
cashPurchaseSucceeded=Boolean(cashPurchaseReturn);dialog.querySelector('[data-result-close]').textContent=cashPurchaseSucceeded?'Aceptar':'Regresar';
show((returning?'Devolución':'Compra')+(editing?' modificada correctamente':' ingresada correctamente'),saved.sequence+': documento guardado con su detalle y totales. No se emite una factura electrónica.'+sqlLinkText,saved);
documentMailPanel(dialog.querySelector('[data-purchase-report]'),{kind:'purchase',id:saved.id,version:saved.modifiedAt||saved.date},saved.supplier.email||'',true);
"""+s[purchase_b:]

a=s.index("  const updates=purchaseAnnulmentUpdates(record);\n")
b=s.index("[{kind:'purchase',id:record.id}]);\n",a)+len("[{kind:'purchase',id:record.id}]);\n")
assert s.count("  const updates=purchaseAnnulmentUpdates(record);\n")==1
s=s[:a]+"  trialPurchases[index]=await window.sqlPurchaseAnnul(record);\n"+s[b:]
replace("if(selectionMode==='modify'){if(view){view.remove();view=null;}purchasesMain.hidden=false;loadPurchaseForModification(record);popup.close();return;}",
 "if(selectionMode==='modify'){if(!/^[CD]-\\d+$/.test(String(record.sequence))){popup.querySelector('[data-count]').textContent='Las compras ingresadas desde Cargas XML todavía no se modifican en esta pantalla.';return;}if(view){view.remove();view=null;}purchasesMain.hidden=false;popup.close();const opening=purchasesMain.querySelector('[data-purchase-status]');opening.textContent='Cargando artículos del documento…';window.sqlPurchasePrefetch(record).then(()=>loadPurchaseForModification(record)).catch(error=>{opening.textContent='No se pudo abrir el documento: '+error.message;});return;}")

# Schema 38: Precio 1 changes the article price in SQL; Archivo… (Excel) matches its codes against SQL.
replace("const rows=await book.rows(sheet),staged=[],skippedCodes=new Set();","const rows=await book.rows(sheet),staged=[],skippedCodes=new Set();await window.sqlPurchaseCodesPrefetch(rows.map(row=>row.code));")
# XML on the 1.97 Compras screen: the articles of the XML lines come from SQL (by supplier code) before they are
# matched; lines whose article is not in SQL stay pending (it is created first in Artículos). Procesar sends the
# original XML and the server takes the amounts from it, and keeps the XML in Cargas XML as registered.
replace("async function resolveCatalog(){\nconst data=currentPurchaseXml;if(!data){return;}",
 "async function resolveCatalog(){\nconst data=currentPurchaseXml;if(!data){return;}await window.sqlPurchaseCodesPrefetch(data.rows.flatMap(line=>[line.providerCode,...(line.commercial||[]).map(c=>c.code)]));")
replace("' líneas sin artículo vinculado. '","' líneas sin artículo vinculado'+(missing?' (presione Resolver pendientes XML para elegirlo o crearlo)':'')+'. '")
replace("'Los artículos nuevos quedan en Propiedad artículo → Pendientes por XML.';refreshXmlImportStatus();}","'Los artículos nuevos se guardan en SQL (con código, proveedor y código de proveedor) al Procesar la compra. Ítem en naranja: artículo nuevo.';refreshXmlImportStatus();}")
replace("||savedTrialProducts.get(id)||null;}\nfunction articleRecordKey","||savedTrialProducts.get(id)||Array.from(savedTrialProducts.values()).find(p=>p.id===id)||null;}\nfunction articleRecordKey")
# XML lines: articles imported from the CSV carry the supplier of the old list (CSV-… key, e.g. "DISAL S.A."), not a
# Contactos id. The supplier of the XML ("DISAL") matches them by name, ignoring accents, punctuation and S.A./S.R.L./Ltda.,
# so an article that already exists is used instead of being created again.
replace("function resolveXmlProviderCode(products,code,supplier,contacts=[]){",
 "function sqlSupplierNameKey(value){let t=' '+String(value||'').normalize('NFD').replace(/\\p{M}/gu,'').toLowerCase().replace(/[^a-z0-9]+/g,' ').trim()+' ';let prev;do{prev=t;t=t.replace(/ (s a|sa|s r l|srl|ltda|limitada|sociedad anonima|de r l|inc) $/,' ');}while(t!==prev);return t.trim();}\nfunction resolveXmlProviderCode(products,code,supplier,contacts=[]){")
replace("if(assigned===supplier.name){const sameName=contacts.filter(contact=>contact.name===supplier.name);return sameName.length===1&&sameName[0].id===supplier.id;}return false;});",
 "if(assigned===supplier.name){const sameName=contacts.filter(contact=>contact.name===supplier.name);return sameName.length===1&&sameName[0].id===supplier.id;}const imported=sqlSupplierNameKey(product.sqlSupplierName);if(imported&&/^CSV-/.test(assigned)){const fantasy=supplier.fields?.find(field=>field[0]==='nombre2')?.[1];return [supplier.name,fantasy].some(name=>sqlSupplierNameKey(name)===imported);}return false;});")
# XML lines: the XML code kept in Otros códigos of an SQL article ("Buscar coincidencia") links the line by itself
# when no article has it as Código proveedor of this supplier. It does not count when the code is the internal Código
# or the Código proveedor of that article (the old list copied each supplier code into Otros códigos, so the code
# 1001 of one supplier found the article of another supplier), nor when the names have no word in common. These lines
# are shown in light purple with the eye, so they can be checked or changed.
replace("return false;});\n}\n\nfunction xmlProductKey(product)",
 "return false;});\nif(sqlByProvider.length)return sqlByProvider;const sqlWanted=String(code).trim().toLowerCase();\n"
 "return products.filter(product=>product.sqlId&&String(product.code||'').trim().toLowerCase()!==sqlWanted&&String(product.details?.general?.find(f=>f[0]==='referencia')?.[1]||'').trim().toLowerCase()!==sqlWanted&&(product.codes||[]).some(c=>String(c||'').trim().toLowerCase()===sqlWanted)&&(!xmlName||sqlNameScore(xmlName,product.name)>0));\n}\n\nfunction xmlProductKey(product)")
replace("if(!supplier||!code){return [];}\nreturn products.filter(product=>{const providerCode=","if(!supplier||!code){return [];}\nconst sqlByProvider=products.filter(product=>{const providerCode=")
replace("function resolveXmlProviderCode(products,code,supplier,contacts=[]){",
 "function sqlNameWords(value){const skip=new Set(['galon','galones','litro','litros','lt','ml','gr','grs','gramos','kg','kilo','und','unid','unidad','unidades','pack','paq','caja','cs','pz','de','del','la','el','los','las','con','sin','para','por','en','x','y']);return [...new Set(String(value||'').normalize('NFD').replace(/\\p{M}/gu,'').toLowerCase().split(/[^a-z0-9]+/).filter(w=>w.length>=3&&!/^[0-9]+$/.test(w)&&!skip.has(w)&&!/^[0-9]+(g|gr|grs|ml|kg|lt|l|cc|oz|un|pz)$/.test(w)))];}\n"
 "function sqlNameScore(a,b){const words=new Set(sqlNameWords(b));return sqlNameWords(a).filter(w=>words.has(w)).length;}\n"
 "function resolveXmlProviderCode(products,code,supplier,contacts=[],xmlName=''){")
replace("const matches=resolveXmlProviderCode(xmlCatalogProducts(),line.providerCode,supplier,captureContactsState()?.records||[]);",
 "const matches=resolveXmlProviderCode(xmlCatalogProducts(),line.providerCode,supplier,captureContactsState()?.records||[],line.name);")
# Compras F5 from a line: Artículos opens with that line's article (Modificación) or a clean Inclusión for a new
# article, and the line's code in Buscar artículo.
replace("articleMenu.click();\nupdateArticleReturnButtons();\n}\nfunction updateArticleReturnButtons(){",
 """articleMenu.click();
updateArticleReturnButtons();
const sqlRow=focus?.closest?.('.purchase-table tbody tr');
const sqlOverride=window.sqlPurchaseArticleOverride;window.sqlPurchaseArticleOverride=null;
if(sqlOverride&&window.sqlArticleOpenFromPurchase)setTimeout(()=>window.sqlArticleOpenFromPurchase(sqlOverride));
else if(sqlRow&&window.sqlArticleOpenFromPurchase){
 const code=sqlRow.querySelector('[aria-label="Código"]')?.value.trim()||'';
 const key=sqlRow.dataset.articleKey||sqlRow.dataset.xmlProductId||sqlRow.dataset.productBarcode||'';
 const product=key?findArticleByKey(key):null;
 const id=product?.sqlId||(/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(String(product?.id||''))?product.id:'');
 if(code||id)setTimeout(()=>window.sqlArticleOpenFromPurchase({id,code}));
}
}
function updateArticleReturnButtons(){""")
# Compras: Código de barras column beside Código. It shows the article's barcode; only a new article from the XML
# lets it be typed, and Procesar saves it with that article.
replace('<th>Ítem</th><th>Código</th><th>Nombre</th>','<th>Ítem</th><th>Código</th><th>Código de barras</th><th>Nombre</th>')
replace('<col style="width:48px"><col style="width:115px"><col style="width:210px">','<col style="width:48px"><col style="width:115px"><col style="width:140px"><col style="width:210px">')
replace("['Código','text',false],['Nombre','text',true]","['Código','text',false],['Código de barras','text',true],['Nombre','text',true]")
replace('#articulos-cedi .purchase-table td:nth-child(3) input,#articulos-cedi .purchase-table td:nth-child(4) input{text-align:left}','#articulos-cedi .purchase-table td:nth-child(3) input,#articulos-cedi .purchase-table td:nth-child(4) input,#articulos-cedi .purchase-table td:nth-child(5) input{text-align:left}')
replace("record.sqlNewArticles=xmlPendingArticles.filter(p=>sqlNewIds.has(p.id)).map(p=>({id:p.id,name:p.name,","record.sqlNewArticles=xmlPendingArticles.filter(p=>sqlNewIds.has(p.id)).map(p=>({id:p.id,barcode:p.barcode||'',name:p.name,")
# Compras: the F8 "Cantidad por caja" window on Cant. x CJ is removed (no longer used); F5 keeps working.
replace("""row.querySelector('[aria-label="Cant. x CJ"]').setAttribute('aria-keyshortcuts','F8');\nrow.querySelector('[aria-label="Cant. x CJ"]').title='Seleccione esta celda y presione F8 para modificar cantidad por caja';\n""","")
replace("""document.addEventListener('keydown',event=>{\nif(!['F5','F8'].includes(event.key)||purchasesMain.hidden""","""document.addEventListener('keydown',event=>{\nif(event.key!=='F5'||purchasesMain.hidden""")
# Compras XML: a line linked with "Buscar coincidencia" shows the code of the chosen SQL article.
replace("field('Código').value=source.providerCode;","field('Código').value=row.dataset.xmlMatch!==undefined&&product?.code?product.code:source.providerCode;")
replace("function addPurchaseRow(){"+chr(10)+"const row=document.createElement('tr');","function addPurchaseRow(){"+chr(10)+"sqlEnsureItemStyle();const row=document.createElement('tr');")
# % GAN. actual of Compras: the same Precio 1 gain that Mantenimiento de artículos shows (calculated from the article's
# Precio 1 and its current cost of the configured type, with its CABYS IVA). Imported articles have no stored gain.
replace("const gain=stored!==undefined&&String(stored).trim()!==''&&Number.isFinite(Number(stored))?Number(stored):null;\nrow.querySelector('[aria-label=\"% Gan. actual\"]')",
 "const sqlCost=current&&(current.currency||'Colón')==='Colón'?getProductCurrentCost(current,costBasis.value):null,sqlTaxRaw=current?(current.includesVAT===false?0:cabysCatalog?.get(current.cabys)?.[2]):null,sqlTax=sqlTaxRaw==='Exento'?0:sqlTaxRaw;"
 "const sqlGain=sqlCost!==null&&sqlCost>0&&typeof sqlTax==='number'&&Number.isFinite(sqlTax)&&typeof current.price==='number'&&Number.isFinite(current.price)?gainFromPrice(sqlCost,sqlTax,current.price):null;"
 "const gain=sqlGain!==null&&Number.isFinite(sqlGain)?sqlGain:stored!==undefined&&String(stored).trim()!==''&&Number.isFinite(Number(stored))?Number(stored):null;\nrow.querySelector('[aria-label=\"% Gan. actual\"]')")
# Compras: compact header and bottom so the lines table gets the height of the window. Title and tabs share a row,
# the Consecutivo box fits C-00001 / OC-00001, and on wide screens the Factura and N.º electrónico numbers fit whole.
replace('<h2>Mantenimiento de compras</h2>\n<div class="actions" role="tablist" aria-label="Documentos de proveedor" style="justify-content:flex-start;margin-bottom:10px"><button type="button" role="tab" aria-selected="true" class="primary" data-purchase-kind="purchase">Compras</button><button type="button" role="tab" aria-selected="false" data-purchase-kind="return">Devoluciones</button></div>',
 '<style data-sql-purchase-compact>@media(min-width:701px){#articulos-cedi .purchase-view:not([hidden]){height:max(560px,calc(100dvh - 45px));min-height:0}}#articulos-cedi .purchase-title-row{display:flex;align-items:center;gap:14px;flex:none;flex-wrap:wrap}#articulos-cedi .purchase-title-row>h2{font-size:16px;margin:0}#articulos-cedi .purchase-title-row>.actions{margin:0!important}#articulos-cedi .purchase-title-row>.actions button{padding:3px 10px}#articulos-cedi .purchase-top .purchase-consecutive input{flex:0 0 10ch!important;width:10ch!important;min-width:10ch!important}#articulos-cedi .purchase-top .purchase-consecutive input[aria-label="Orden de compra"]{flex:0 0 13ch!important;width:13ch!important;min-width:13ch!important}@media(min-width:1000px){#articulos-cedi .purchase-bottom{grid-template-columns:minmax(0,1fr) minmax(0,.9fr) minmax(0,1.5fr);gap:4px 14px;margin-top:4px}#articulos-cedi .purchase-bottom label{display:flex;flex-direction:row;align-items:center;gap:5px;white-space:nowrap;margin:0!important}#articulos-cedi .purchase-bottom label>input,#articulos-cedi .purchase-bottom label>select{flex:1;min-width:0;height:24px;padding:2px 4px}#articulos-cedi .purchase-bottom>.grid{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:3px 8px}#articulos-cedi .purchase-bottom>.grid>label.wide{grid-column:auto}#articulos-cedi .purchase-bottom>div:nth-child(2){display:grid;grid-template-columns:minmax(0,1fr) auto;gap:3px 6px;align-items:center}#articulos-cedi .purchase-bottom>div:nth-child(2)>label:first-child{grid-column:1/-1}#articulos-cedi .purchase-bottom>div:nth-child(2)>button{margin:0!important;padding:2px 8px}#articulos-cedi .purchase-bottom input[type=file]{height:auto;padding:0;font-size:11px}#articulos-cedi .purchase-bottom .purchase-totals{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:3px 8px;grid-column:auto}#articulos-cedi .purchase-totals input{min-width:70px!important}}@media(min-width:1600px){#articulos-cedi .purchase-bottom .purchase-totals{grid-template-columns:repeat(3,minmax(0,1fr))}}@media(min-width:1400px){#articulos-cedi .purchase-top{grid-template-columns:calc((100% - 10px) * .535) calc((100% - 10px) * .465)!important;column-gap:10px!important}#articulos-cedi .purchase-top>.purchase-fields{grid-template-columns:calc((100% - 18px) * .29) calc((100% - 18px) * .22) calc((100% - 18px) * .25) calc((100% - 18px) * .24)!important;gap:3px 6px!important}#articulos-cedi .purchase-top>.purchase-fields>*{min-width:0}#articulos-cedi .purchase-top>.purchase-fields>label:has([name=compraProveedorCodigo]){grid-column:1!important;grid-row:1}#articulos-cedi .purchase-top>.purchase-fields>label:has([name=compraProveedor]){grid-column:2/4!important;grid-row:1}#articulos-cedi .purchase-top>.purchase-fields>label:has([name=compraBodega]){grid-column:4!important;grid-row:1}#articulos-cedi .purchase-top>.purchase-fields>label:has([name=compraMoneda]){grid-column:1!important;grid-row:2}#articulos-cedi .purchase-top>.purchase-fields>label:has([name=compraTipoCambio]){grid-column:2!important;grid-row:2}#articulos-cedi .purchase-top>.purchase-fields>.purchase-sequence-row{grid-column:3/5!important;grid-row:2}#articulos-cedi .purchase-top>div:last-child{display:flex;flex-wrap:wrap;align-items:center;gap:3px 6px;align-content:start}#articulos-cedi .purchase-top>div:last-child::after{content:"";flex-basis:100%;order:2}#articulos-cedi .purchase-top>div:last-child>.purchase-files{display:contents}#articulos-cedi .purchase-top>div:last-child>.purchase-files>*{order:3}#articulos-cedi .purchase-top>div:last-child>.purchase-files>[data-xml-billing]{order:1;margin-left:auto}#articulos-cedi .purchase-top>div:last-child>fieldset{order:0;flex:0 1 auto;width:auto}#articulos-cedi .purchase-top .purchase-process{display:block;border:0;padding:0 0 2px}#articulos-cedi .purchase-top .purchase-process>legend{float:left;padding:0;margin:0 8px 0 0;font-size:12px;line-height:22px}#articulos-cedi .purchase-top .purchase-process .checks{line-height:22px;gap:4px 8px!important}#articulos-cedi .purchase-view>fieldset .purchase-fields{grid-template-columns:repeat(20,calc((100% - 114px) / 20))!important;gap:3px 6px!important}#articulos-cedi .purchase-view>fieldset .purchase-fields>*{min-width:0}#articulos-cedi .purchase-view>fieldset .purchase-fields>label:has([name=compraFactura]){grid-column:1/5!important;grid-row:1}#articulos-cedi .purchase-view>fieldset .purchase-fields>label:has([name=compraFacturaFecha]){grid-column:5/9!important;grid-row:1}#articulos-cedi .purchase-view>fieldset .purchase-fields>label:has([name=compraRecibido]){grid-column:9/13!important;grid-row:1}#articulos-cedi .purchase-view>fieldset .purchase-fields>label:has([name=compraVia]){grid-column:13/15!important;grid-row:1}#articulos-cedi .purchase-view>fieldset .purchase-fields>label:has([name=compraPedido]){grid-column:15/17!important;grid-row:1}#articulos-cedi .purchase-view>fieldset .purchase-fields>div:has([name=compraFOB]){grid-column:17/21!important;grid-row:1;display:flex;align-items:center;gap:5px;min-width:0}#articulos-cedi .purchase-view>fieldset .purchase-fields>div:has([name=compraFOB])>label{flex:1;min-width:0}#articulos-cedi .purchase-view>fieldset .purchase-fields>div:has([name=compraFOB])>button{padding:2px 6px;font-size:11px;white-space:nowrap}#articulos-cedi .purchase-view>fieldset .purchase-fields>label.purchase-electronic-number{grid-column:1/9!important;grid-row:2}#articulos-cedi .purchase-view>fieldset .purchase-fields>label:has([name=compraOrden]){grid-column:9/13!important;grid-row:2}#articulos-cedi .purchase-view>fieldset .purchase-fields>label:has([name=compraFecha]){grid-column:13/17!important;grid-row:2}#articulos-cedi .purchase-view>fieldset .purchase-fields>.purchase-comment{grid-column:17/21!important;grid-row:2!important;flex-direction:row!important;align-items:center!important;white-space:nowrap!important}#articulos-cedi .purchase-view>fieldset .purchase-fields>.purchase-comment textarea{min-height:0!important;height:24px!important;resize:none}}</style><div class="purchase-title-row"><h2>Mantenimiento de compras</h2><div class="actions" role="tablist" aria-label="Documentos de proveedor" style="justify-content:flex-start;margin-bottom:10px"><button type="button" role="tab" aria-selected="true" class="primary" data-purchase-kind="purchase">Compras</button><button type="button" role="tab" aria-selected="false" data-purchase-kind="return">Devoluciones</button></div></div>')
replace('<label data-xml-billing>El proveedor factura por <select','<label data-xml-billing title="El proveedor factura por unidad o por caja">Factura por <select')
# Factura por also works without an XML on screen (Modificación of a saved purchase, or lines typed by hand):
# switching to Caja reads each line's quantity as boxes (Cantidad × Cant. x CJ, cost ÷ Cant. x CJ) and back,
# so the line totals stay the same. Its name keeps the choice in the saved purchase, so Modificación shows it.
replace('<select disabled aria-label="Presentación de la factura XML">','<select disabled name="compraFacturaPor" aria-label="Factura por unidad o por caja">')
replace('''billing.onchange=()=>{
 const supplier=xmlPurchaseSupplier();''','''billing.onchange=()=>{
 if(!currentPurchaseXml){
  const boxed=billing.value==='box';let changed=0;const skipped=[];
  for(const row of purchasesMain.querySelectorAll('.purchase-table tbody tr')){
   const quantity=row.querySelector('[aria-label="Cantidad"]'),cost=row.querySelector('[aria-label="Precio lista s/IVA"]');
   if(!quantity||!cost||String(purchaseInputRaw(quantity)).trim()==='')continue;
   const factor=Number(row.querySelector('[aria-label="Cant. x CJ"]')?.value),qty=Number(purchaseInputRaw(quantity)),unit=Number(purchaseInputRaw(cost));
   if(!(factor>0)||!Number.isFinite(qty)){skipped.push(row.querySelector('[aria-label="Ítem"]')?.value||row.rowIndex);continue;}
   formatPurchaseNumber(quantity,boxed?qty*factor:qty/factor);
   if(String(purchaseInputRaw(cost)).trim()!==''&&Number.isFinite(unit))formatPurchaseNumber(cost,boxed?unit/factor:unit*factor);
   row.dataset.quantitySource='units';syncPurchaseQuantities(row,'units');changed++;
  }
  updatePurchaseChargeTotal();
  status.textContent=changed?'Factura por '+(boxed?'caja':'unidad')+': se ajustaron '+changed+(changed===1?' línea':' líneas')+' (cantidad y costo; el total de cada línea no cambia).'+(skipped.length?' Sin Cant. x CJ, quedaron igual: '+skipped.join(', ')+'.':''):'No hay líneas con cantidad para ajustar.';
  return;
 }
 const supplier=xmlPurchaseSupplier();''')
# Desc. (%) of Compras: the discount is summed in céntimos and the gross in colones, so it showed 100 times too much.
replace("purchasesMain.querySelector('[name=\"compraDescuento\"]').value=(gross>0?discount/gross*100:0).toFixed(2);","purchasesMain.querySelector('[name=\"compraDescuento\"]').value=(gross>0?discount/100/gross*100:0).toFixed(2);")
replace("refreshXmlImportStatus=()=>{billing.disabled=!currentPurchaseXml?.supplierId;billing.value=currentPurchaseXml?.billingUnit||'unit';resolve.hidden=!currentPurchaseXml;originalDownload.disabled=!currentPurchaseXml?.originalXml;};","refreshXmlImportStatus=()=>{billing.disabled=!!currentPurchaseXml&&!currentPurchaseXml.supplierId;billing.value=currentPurchaseXml?.billingUnit||'unit';resolve.hidden=!currentPurchaseXml;originalDownload.disabled=!currentPurchaseXml?.originalXml;};billing.disabled=!!currentPurchaseXml&&!currentPurchaseXml.supplierId;")
# XML de compra: only the IVA (01/07) needs a Tarifa. Other taxes on the line, such as the selective consumption tax
# (02) of Dos Pinos, may come with only their Monto; they used to stop the whole XML with "Importe XML inválido".
replace("for(const tax of taxDetails){xmlFixed(tax.amount);xmlFixed(tax.rate);}","for(const tax of taxDetails){xmlFixed(tax.amount);if(tax.rate)xmlFixed(tax.rate);}")
# XML de compra: a tax on the line that is not IVA (01/07/08) and that the issuer does not assume (the selective
# consumption tax 02, for example) goes to the line's Otros C. instead of Monto IVA, so it is part of the cost without
# IVA too. The line total does not change; the server applies the same rule.
replace("documentCharges=xmlScaledText(xmlFixed(documentCharges)-allocated);}",
 "documentCharges=xmlScaledText(xmlFixed(documentCharges)-allocated);}"
 "for(const line of rows){const isIva=t=>['01','07','08'].includes(t.code),others=line.taxDetails.filter(t=>!isIva(t));if(!others.length||others.length===line.taxDetails.length)continue;"
 "const moved=xmlSum(others.map(t=>t.amount))-xmlFixed(line.assumedTax||'0');if(moved<=0n)continue;"
 "line.movedOC=xmlScaledText(moved);line.tax=xmlScaledText(xmlFixed(line.tax)-moved);line.originalOC=xmlScaledText(xmlFixed(line.originalOC||'0')+moved);}")
# Compras: Factura ya existe as soon as the cursor leaves Factura (and after an XML fills it), not only at Procesar.
# Regresar keeps selecting the whole invoice; leaving it again unchanged shows the window again. The server is asked
# too, so purchases not listed on the screen count.
replace("duplicateInvoiceDialog.addEventListener('close',()=>{\n const invoiceField=get('compraFactura');\n invoiceField.focus();\n invoiceField.select();\n});",
 "duplicateInvoiceDialog.addEventListener('close',()=>{\n const invoiceField=get('compraFactura');\n invoiceField.focus();\n invoiceField.select();\n});\n"
 "let duplicateInvoiceSeq=0;\n"
 "async function checkDuplicateInvoice(){\n"
 " const field=get('compraFactura'),invoice=field.value.trim(),supplierId=get('compraProveedor').value,seq=++duplicateInvoiceSeq;\n"
 " if(!invoice||!supplierId||purchaseExclusion||main.querySelector('[name=compraProceso][value=orden]')?.checked)return;\n"
 " const returning=purchaseDocumentKind==='return',except=purchaseModification?.record.id||'';\n"
 " let found=trialPurchases.some(p=>p.id!==except&&isPurchaseReturn(p)===returning&&p.supplier?.id===supplierId&&String(p.invoice||'').toLocaleLowerCase('es')===invoice.toLocaleLowerCase('es'));\n"
 " if(!found){try{const r=await fetch('/api/purchases/original/invoice-exists?'+new URLSearchParams({supplier:supplierId,invoice,kind:returning?'return':'purchase',except}),{cache:'no-store'});if(!r.ok)return;found=(await r.json()).exists===true;}catch{return;}}\n"
 " if(!found||seq!==duplicateInvoiceSeq||duplicateInvoiceDialog.open||document.activeElement===field||field.value.trim()!==invoice||get('compraProveedor').value!==supplierId)return;\n"
 " duplicateInvoiceDialog.showModal();\n"
 "}\n"
 "get('compraFactura').addEventListener('blur',()=>{checkDuplicateInvoice();});\n"
 "main.addEventListener('purchase-invoice-check',()=>{checkDuplicateInvoice();});")
replace(" duplicateInvoiceDialog.showModal();\n return;\n}",
 " if(!duplicateInvoiceDialog.open)duplicateInvoiceDialog.showModal();\n return;\n}")
replace("loadRows();if(catalogChanged)persistTrialSnapshot();",
 "loadRows();if(catalogChanged)persistTrialSnapshot();purchasesMain.dispatchEvent(new Event('purchase-invoice-check',{bubbles:true}));")
# Compras · Archivo… (Excel): A Código, B Cantidad, C Costo S/IVA or D Costo C/IVA (only one per row), E Descuento %,
# F Precio 1. A row with both costs is reported (all such rows in one alert). Both costs are the unit cost before the
# discount, as the old C column was; D is divided by the article's IVA. The first row counts as titles when it reads
# like titles, so a plain sheet without titles works too. Plantilla, next to Archivo…, downloads a sheet with the titles.
replace("const result=[];\nfor(const row of rows.slice(hasHeader?1:0)){",
 "const result=[],twoCosts=[];const looksHeader=first&&/codigo|cantidad|costo/.test([0,1,2,3].map(i=>normalize(first[i]?.text)).join(' '))&&Number.isNaN(purchaseExcelNumber(first[1]));\n"
 "for(const row of rows.slice(hasHeader||looksHeader?1:0)){")
replace("const quantity=purchaseExcelNumber(row.cells[1]),cost=purchaseExcelNumber(row.cells[2]),discount=purchaseExcelNumber(row.cells[3]),price=purchaseExcelNumber(row.cells[4]);if(!code||quantity===null||cost===null){throw new Error('Fila '+row.number+': Código, Cantidad unidad y Costo son obligatorios.');}",
 "const quantity=purchaseExcelNumber(row.cells[1]),net=purchaseExcelNumber(row.cells[2]),taxed=purchaseExcelNumber(row.cells[3]),discount=purchaseExcelNumber(row.cells[4]),price=purchaseExcelNumber(row.cells[5]);"
 "if(!code||quantity===null){throw new Error('Fila '+row.number+': Código (columna A) y Cantidad (columna B) son obligatorios.');}"
 "if(net!==null&&taxed!==null){twoCosts.push(row.number);continue;}"
 "if(net===null&&taxed===null){throw new Error('Fila '+row.number+': falta el costo. Llene Costo S/IVA (columna C) o Costo C/IVA (columna D).');}"
 "const cost=net??taxed,costWithVat=net===null;")
replace("result.push({number:row.number,code,quantity,cost,discount,price});}",
 "result.push({number:row.number,code,quantity,cost,costWithVat,discount,price});}"
 "if(twoCosts.length){throw new Error((twoCosts.length===1?'La fila '+twoCosts[0]+' tiene':'Las filas '+twoCosts.join(', ')+' tienen')+' dos costos: Costo S/IVA (columna C) y Costo C/IVA (columna D). Deje solo uno de los dos en cada fila.');}")
replace("throw new Error('Fila '+row.number+': el precio de venta debe ser igual o mayor que cero.');",
 "throw new Error('Fila '+row.number+': Precio 1 debe ser igual o mayor que cero.');")
replace("button.setAttribute('data-tooltip','Cargar Excel .xlsx: Código, Cantidad unidad, Costo, Descuento %, Precio de venta');",
 "button.setAttribute('data-tooltip','Cargar Excel .xlsx: A Código, B Cantidad, C Costo S/IVA o D Costo C/IVA, E Descuento %, F Precio 1');")
replace("const book=await openPurchaseXlsx(new Uint8Array(await file.arrayBuffer()));let sheet=book.sheets[0];if(book.sheets.length>1){const selected=await ask('Elegí la hoja del Excel','Se leerán las primeras cinco columnas.'",
 "const book=await openPurchaseXlsx(new Uint8Array(await file.arrayBuffer()),{columns:6});let sheet=book.sheets[0];if(book.sheets.length>1){const selected=await ask('Elegí la hoja del Excel','Se leerán las primeras seis columnas.'")
replace("if(!staged.length){status.textContent='No se cargaron filas: todos los códigos fueron omitidos. La compra anterior se conserva.';return;}",
 "if(!staged.length){status.textContent='No se cargaron filas: todos los códigos fueron omitidos. La compra anterior se conserva.';return;}"
 "if(staged.some(s=>s.source.costWithVat)&&!cabysCatalog)await loadCabysCatalog();"
 "for(const {source,product} of staged){if(!source.costWithVat)continue;const tax=cabysCatalog?.get(product.cabys)?.[2];if(tax!=='Exento'&&typeof tax!=='number')throw new Error('Fila '+source.number+': no se encontró el IVA del artículo '+source.code+'. Use Costo S/IVA (columna C) en esa fila.');}")
replace("row.querySelector('[aria-label=\"Precio lista s/IVA\"]').value=String(source.cost);",
 "row.querySelector('[aria-label=\"Precio lista s/IVA\"]').value=String(source.costWithVat?source.cost/(1+Number(row.dataset.vatRate||0)):source.cost);")
replace("}catch(error){status.textContent='No se cargó el Excel: '+error.message;}finally{busy=false;button.disabled=false;}};",
 "}catch(error){status.textContent='No se cargó el Excel: '+error.message;alert('No se cargó el Excel.\\n\\n'+error.message);}finally{busy=false;button.disabled=false;}};")
replace("input.dataset.purchaseExcelFile='';purchasesMain.append(input);",
 "input.dataset.purchaseExcelFile='';purchasesMain.append(input);"
 "const template=document.createElement('button');template.type='button';template.textContent='Plantilla';template.dataset.purchaseExcelTemplate='';template.setAttribute('data-tooltip','Descargar la plantilla de Excel para cargar una compra');button.after(template);"
 "template.onclick=()=>{const link=document.createElement('a');link.href='/plantillas/Plantilla-compras-POS365.xlsx';link.download='Plantilla compras POS365.xlsx';document.body.append(link);link.click();link.remove();purchasesMain.querySelector('[data-purchase-status]').textContent='Plantilla descargada: Plantilla compras POS365.xlsx. Búsquela en la carpeta de Descargas.';};")
# Downloads: the page keeps a link handler from its original widget host that swallows every <a href> click when
# there is no host (IIS), so a.click() downloads (Plantilla, Exportar Excel, Descargar XML…) never reached the browser.
# A link with download is left to the browser.
replace('    const href = link?.getAttribute("href");\n    if (href == null) {\n      return;\n    }\n',
 '    const href = link?.getAttribute("href");\n    if (href == null || link.hasAttribute("download")) {\n      return;\n    }\n')
# Administración → Envío por correo (schema 42): fixed mailboxes, each with its own switch per kind of document, get a
# PDF copy of the confirmed documents. Off by default; the server keeps the queue and sends it in the background
# (MailDispatchApi.cs), so this screen only edits the settings and shows the queue.
MAIL_DISPATCH_JS=r"""function installMailDispatch(){
 const button=installEmptyModule('Envío por correo','mail-dispatch-view'),main=root.querySelector('.mail-dispatch-view');
 const types=[['purchase','Compras'],['cashout','Recibos (Control de salidas)'],['cxc','CXC'],['cxp','CXP'],['notes','Notas comerciales'],['closing','Cierre diario 11:00 p. m.']];
 const kinds={'purchase':'Compra','cash-out':'Recibo de Control de salidas','cxc-receipt':'Recibo CXC','cxp-payment':'Pago CXP','daily-closing':'Cierre de caja diario'};
 const states={waiting:'En espera',sending:'Enviando',sent:'Enviado',failed:'Con problema',uncertain:'Por confirmar',cancelled:'Cancelado'};
 main.insertAdjacentHTML('beforeend','<style>#articulos-cedi .mail-dispatch-view{padding:18px;min-width:0}#articulos-cedi .mail-dispatch-view section{border:1px solid var(--line);border-radius:8px;padding:14px;margin:14px 0;background:var(--paper)}#articulos-cedi .mail-dispatch-view h3{margin:0 0 10px}#articulos-cedi .md-row{display:flex;gap:12px;flex-wrap:wrap;align-items:center;margin:8px 0}#articulos-cedi .md-table-wrap{overflow:auto;max-width:100%}#articulos-cedi .mail-dispatch-view table{border-collapse:collapse;width:100%;min-width:760px}#articulos-cedi .mail-dispatch-view th,#articulos-cedi .mail-dispatch-view td{border-bottom:1px solid var(--line);padding:6px 8px;text-align:left;vertical-align:middle}#articulos-cedi .mail-dispatch-view th{font-size:12px}#articulos-cedi .md-recipients td:not(:first-child),#articulos-cedi .md-recipients th:not(:first-child){text-align:center}#articulos-cedi .md-recipients input[type=email]{width:100%;min-width:220px}#articulos-cedi .md-badge{display:inline-block;padding:2px 8px;border-radius:999px;font-size:12px;border:1px solid var(--line)}#articulos-cedi .md-on{background:#e3f4ea;color:#1f5d3c;border-color:#9fd1b3}#articulos-cedi .md-off{background:#f3f3f3;color:#555}#articulos-cedi .md-bad{background:#fdeaea;color:#8a1f1f;border-color:#efb5b5}#articulos-cedi .md-message{min-height:1.4em;margin:6px 0}#articulos-cedi .md-message.md-error{color:#a32020}#articulos-cedi .mail-dispatch-view .md-switch{display:inline-flex;flex-direction:row;gap:8px;align-items:center;font-weight:600}#articulos-cedi .mail-dispatch-view input[type=checkbox]{width:auto;min-width:0;margin:0}#articulos-cedi .md-muted{color:#5b6472;font-size:13px}</style>'
  +'<p class="md-muted">Los correos de esta lista reciben una copia en PDF de cada documento confirmado de los tipos que tengan marcados, aunque no estén registrados en el proveedor, el cliente ni en ningún otro lado. El cierre de caja diario sale a las 11:00 p. m. con el resumen de los cierres del día. Sin internet, los correos esperan guardados y salen solos cuando vuelve la conexión.</p>'
  +'<div class="md-row"><strong>Estado:</strong> <span class="md-badge md-off" data-md-badge>Desactivado</span><span data-md-problem class="md-muted"></span></div>'
  +'<section><h3>Configuración</h3><div class="md-row"><label>Cuenta de correo que envía (Gmail o Hotmail) <select data-md-account></select></label><span class="md-muted" data-md-account-hint></span></div>'
  +'<div class="md-row"><label class="md-switch"><input type="checkbox" data-md-enabled> Envío automático activado</label></div>'
  +'<div class="md-table-wrap"><table class="md-recipients"><thead><tr><th>Correo</th><th>Activo</th>'+types.map(([k,l])=>'<th>'+l+'</th>').join('')+'<th></th></tr></thead><tbody data-md-rows></tbody></table></div>'
  +'<div class="md-row"><button type="button" data-md-add>+ Agregar correo</button><button type="button" class="primary" data-md-save>Guardar</button><button type="button" data-md-test>Enviar prueba</button></div><p class="md-message" data-md-message role="status"></p></section>'
  +'<section><h3>Envíos</h3><div class="md-row"><span data-md-counts class="md-muted"></span><button type="button" data-md-refresh>Actualizar</button></div><div class="md-table-wrap"><table><thead><tr><th>Fecha</th><th>Tipo</th><th>Asunto</th><th>Para</th><th>Estado</th><th>Intentos</th><th>Detalle</th><th></th></tr></thead><tbody data-md-history></tbody></table></div></section>');
 const q=s=>main.querySelector(s),message=q('[data-md-message]');let config=null,busy=false,dirty=false;
 const notify=(text,error=false)=>{message.textContent=text;message.classList.toggle('md-error',error);};
 const api=async(body)=>{const r=await fetch('/api/mail-dispatch',body?{method:'POST',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});const d=await r.json().catch(()=>({}));if(!r.ok)throw Error(d.error||(r.status===403?'Solo un administrador puede usar Envío por correo.':'El servidor no respondió (HTTP '+r.status+').'));return d;};
 const when=v=>{const d=new Date(v);return Number.isNaN(d.getTime())?'':d.toLocaleString('es-CR',{dateStyle:'short',timeStyle:'short'});};
 function addRow(r={email:'',active:true,types:{}}){const tr=document.createElement('tr');const cell=html=>{const td=document.createElement('td');td.append(html);tr.append(td);return td;};
  const email=document.createElement('input');email.type='email';email.placeholder='correo@ejemplo.com';email.value=r.email||'';email.setAttribute('aria-label','Correo');cell(email);
  const active=document.createElement('input');active.type='checkbox';active.checked=r.active!==false;active.dataset.mdActive='';active.setAttribute('aria-label','Correo activo');cell(active);
  for(const [k,l]of types){const box=document.createElement('input');box.type='checkbox';box.dataset.mdType=k;box.checked=Boolean(r.types?.[k]);box.setAttribute('aria-label',l);cell(box);}
  const remove=document.createElement('button');remove.type='button';remove.textContent='Quitar';remove.onclick=()=>{tr.remove();dirty=true;};cell(remove);
  q('[data-md-rows]').append(tr);return tr;}
 function readRows(){return [...q('[data-md-rows]').children].map(tr=>({email:tr.querySelector('input[type=email]').value.trim(),active:tr.querySelector('[data-md-active]').checked,types:Object.fromEntries(types.map(([k])=>[k,tr.querySelector('[data-md-type="'+k+'"]').checked]))})).filter(r=>r.email);}
 function paintSettings(c){const select=q('[data-md-account]');select.replaceChildren(new Option('— Seleccione —',''),...c.accounts.map(a=>new Option(a.email,a.id)));select.value=c.account||(c.accounts.length===1?c.accounts[0].id:'');
  q('[data-md-account-hint]').textContent=c.accounts.length?'':'Aún no hay cuenta. Guárdela en Cargas XML → Cuentas (Gmail con su clave de aplicación, o Hotmail con Conectar con Microsoft).';
  q('[data-md-enabled]').checked=c.enabled;q('[data-md-rows]').replaceChildren();for(const r of c.recipients)addRow(r);if(!c.recipients.length)addRow();dirty=false;}
 function paintStatus(c){const badge=q('[data-md-badge]');badge.textContent=c.enabled?(c.problem?'Activado · con problema':'Activado'):'Desactivado';badge.className='md-badge '+(c.enabled?(c.problem?'md-bad':'md-on'):'md-off');q('[data-md-problem]').textContent=c.problem||'';
  const n=c.counts||{};q('[data-md-counts]').textContent='En espera: '+((n.waiting||0)+(n.sending||0))+' · Con problema: '+(n.failed||0)+' · Por confirmar: '+(n.uncertain||0)+' · Enviados: '+(n.sent||0);
  const body=q('[data-md-history]');body.replaceChildren();
  if(!c.history.length){const tr=document.createElement('tr');const td=document.createElement('td');td.colSpan=8;td.className='md-muted';td.textContent='Todavía no hay envíos.';tr.append(td);body.append(tr);}
  for(const h of c.history){const tr=document.createElement('tr');const put=t=>{const td=document.createElement('td');td.textContent=t??'';tr.append(td);return td;};
   put(when(h.createdAt));put(kinds[h.kind]||(h.kind.startsWith('note-')?'Nota comercial':h.kind));put(h.subject||'(se arma al enviar)');put(Array.isArray(h.recipients)?h.recipients.join(', '):'');
   const st=put('');const b=document.createElement('span');b.className='md-badge '+(h.state==='sent'?'md-on':['failed','uncertain'].includes(h.state)?'md-bad':'md-off');b.textContent=states[h.state]||h.state;st.append(b);
   put(String(h.attempts));put(h.error?(h.state==='waiting'?h.error+' Próximo intento: '+when(h.nextAttemptAt):h.error):'');
   const act=put('');for(const [a,l]of [['retry','Reintentar'],['cancel','Cancelar']]){if(a==='retry'&&!['failed','uncertain','cancelled'].includes(h.state)&&!(h.state==='waiting'&&h.error))continue;if(a==='cancel'&&!['waiting','failed','uncertain'].includes(h.state))continue;const btn=document.createElement('button');btn.type='button';btn.textContent=l;btn.dataset.mdAction=a;btn.dataset.mdId=String(h.id);act.append(btn);}
   body.append(tr);}}
 async function refresh(all){try{const c=await api();config=c;if(all||!dirty)paintSettings(c);paintStatus(c);}catch(e){notify(e.message,true);}}
 const run=async fn=>{if(busy)return;busy=true;try{await fn();}catch(e){notify(e.message,true);}finally{busy=false;}};
 main.addEventListener('input',e=>{if(e.target.closest('[data-md-rows]')||e.target.matches('[data-md-enabled],[data-md-account]'))dirty=true;});
 main.addEventListener('change',e=>{if(e.target.closest('[data-md-rows]')||e.target.matches('[data-md-enabled],[data-md-account]'))dirty=true;});
 q('[data-md-add]').onclick=()=>{if(q('[data-md-rows]').children.length>=20){notify('Máximo 20 correos.',true);return;}addRow().querySelector('input').focus();dirty=true;};
 q('[data-md-save]').onclick=()=>run(async()=>{notify('Guardando…');const on=q('[data-md-enabled]').checked;try{await api({action:'settings',enabled:on,account:q('[data-md-account]').value,recipients:readRows(),version:config?.version??0});dirty=false;await refresh(true);notify(on?'Guardado. El envío automático está activado.':'Guardado. El envío automático está desactivado.');}catch(e){if(/Otra persona/.test(e.message))await refresh(true);throw e;}});
 q('[data-md-test]').onclick=()=>run(async()=>{if(dirty){notify('Primero presione Guardar para usar los correos de la lista.',true);return;}notify('Enviando prueba…');const r=await api({action:'test'});notify(r.message);});
 q('[data-md-refresh]').onclick=()=>run(()=>refresh(false));
 q('[data-md-history]').onclick=e=>{const b=e.target.closest('[data-md-action]');if(!b)return;run(async()=>{await api({action:b.dataset.mdAction,id:Number(b.dataset.mdId)});await refresh(false);notify(b.dataset.mdAction==='retry'?'Listo: se enviará en el próximo minuto.':'Envío cancelado.');});};
 button.addEventListener('click',()=>run(()=>refresh(!dirty)));
 setInterval(()=>{if(!main.hidden&&!busy&&document.visibilityState==='visible')refresh(false);},30000);
}
"""
replace("\nfunction installWhatsapp(){\n","\n"+MAIL_DISPATCH_JS+"function installWhatsapp(){\n")
replace("\ninstallWhatsapp();\n","\ninstallWhatsapp();\ninstallMailDispatch();\n")
replace("'Avisos','Envío por WhatsApp']]]","'Avisos','Envío por WhatsApp','Envío por correo']]]")
replace("'Envío por WhatsApp':'message-circle',","'Envío por WhatsApp':'message-circle','Envío por correo':'mail',")
# Artículos › Precios and Dinámicas show the same switch: Activada is the dynamic switched on (its state below says
# Vigente, Programada, Finalizada or that the dates are wrong), and a switched-on dynamic can always be switched off.
# The end date cannot be before the start: an earlier date is moved to the start date.
replace("const active=configured && state==='active';","const active=configured;")
for prefix,flag,status in (('scanner','scannerCheckbox.checked','scannerStatus'),('escala','scaleEnabled','scaleSummary')):
    replace("if("+flag+" && ['expired','scheduled','invalid'].includes(state)){\n"+status+".textContent=promotionMessages[state]+' Modificá las fechas para establecer una vigencia actual.';\npriceForm.elements[state==='expired'?'"+prefix+"Fin':'"+prefix+"Inicio'].focus();return;\n}\n","")
    replace("priceForm.elements."+prefix+"Inicio.onchange=()=>{\npriceForm.elements."+prefix+"Fin.min=priceForm.elements."+prefix+"Inicio.value;\n};",
     "priceForm.elements."+prefix+"Inicio.onchange=priceForm.elements."+prefix+"Fin.onchange=()=>{\nconst start=priceForm.elements."+prefix+"Inicio,end=priceForm.elements."+prefix+"Fin;\nend.min=start.value;\nif(start.value&&end.value&&end.value<start.value){end.value=start.value;end.dispatchEvent(new Event('input',{bubbles:true}));}\n};")
# Existencia y bodegas: only active warehouses are offered (inactive ones are hidden, not only greyed), a
# selector whose warehouse is switched off moves to the Bodega principal (ID-BODEGA-002), and the same applies
# to warehouse lists filled later (Dashboard POS) the moment they are opened.
replace("if(w){option.value=w.key;option.textContent=w.name;option.disabled=!w.active;}","if(w){option.value=w.key;option.textContent=w.name;option.disabled=!w.active;option.hidden=!w.active;}")
replace("if(w){box.nextSibling.textContent=w.name;box.disabled=!w.active;}","if(w){box.nextSibling.textContent=w.name;box.disabled=!w.active;box.closest('label')?.toggleAttribute('hidden',!w.active);}")
replace("root.querySelectorAll('select[name=compraBodega],select[name=bodega],select[data-warehouse]')","root.querySelectorAll(sqlWarehouseSelects)")
replace("if(select.selectedOptions[0]?.disabled){select.selectedIndex=[...select.options].findIndex(o=>!o.disabled);",
 "if(select.selectedOptions[0]?.disabled){const opts=[...select.options];let at=opts.findIndex(o=>!o.disabled&&o.value===sqlPrincipalWarehouseKey());if(at<0)at=opts.findIndex(o=>!o.disabled);select.selectedIndex=at;")
replace("select.dispatchEvent(new Event('change',{bubbles:true}));}\n }\n}\nfunction renderWarehouseDirectory(){","select.dispatchEvent(new Event('change',{bubbles:true}));}\n }\n sqlWarehouseSyncAll();\n}\nfunction renderWarehouseDirectory(){")
# Artículos → Bodegas y ubicación: the search box and its reset never bring back an inactive warehouse.
replace("root.querySelectorAll('#art-bodegas label').forEach(label=>{label.hidden=!label.textContent.toLocaleLowerCase('es').includes(query)});","root.querySelectorAll('#art-bodegas label').forEach(label=>{label.hidden=!label.textContent.toLocaleLowerCase('es').includes(query)||!!label.querySelector('input')?.disabled});")
replace("root.querySelectorAll('#art-bodegas label').forEach(label=>{label.hidden=false});","root.querySelectorAll('#art-bodegas label').forEach(label=>{label.hidden=!!label.querySelector('input')?.disabled});")
replace("const warehouseDirectory=[","""const sqlWarehouseSelects='select[name=compraBodega],select[name=bodega],select[data-warehouse],select[data-inv-filter=warehouse],select[data-sp-warehouse]';
function sqlPosWarehouseKey(){const w=warehouseDirectory.find(w=>w.active&&w.key===posBillingWarehouse);return w?w.key:sqlPrincipalWarehouseKey();}
function sqlPosWarehouseShow(){const key=sqlPosWarehouseKey();for(const s of document.querySelectorAll('select[data-pos-warehouse],select[data-billing-warehouse]'))s.value=key;}
function sqlPrincipalWarehouseKey(){const p=warehouseDirectory.find(w=>w.id==='ID-BODEGA-002');return p?.active?p.key:(warehouseDirectory.find(w=>w.active)?.key||'');}
// Inactive or removed warehouses are taken out of every list (an iPhone still shows hidden options, greyed), a
// list on one of them moves to the Bodega principal, and warehouses added in Bodegas join every list.
function sqlWarehouseSyncSelect(select){
 const opts=[...select.options],known=opts.filter(o=>warehouseDirectory.some(w=>w.key===o.value));
 if(!known.length)return;
 const isOff=o=>{const w=warehouseDirectory.find(w=>w.key===o.value);return w&&!w.active;};
 let moved=false;
 if(select.selectedOptions[0]&&isOff(select.selectedOptions[0])){const main=sqlPrincipalWarehouseKey();const to=opts.find(o=>o.value===main&&!isOff(o))||opts.find(o=>!isOff(o));if(to){select.value=to.value;moved=true;}}
 for(const o of known){const w=warehouseDirectory.find(w=>w.key===o.value);if(!w.active)o.remove();else{if(o.textContent!==w.name)o.textContent=w.name;o.disabled=false;o.hidden=false;}}
 for(const w of warehouseDirectory)if(w.active&&![...select.options].some(o=>o.value===w.key))select.append(new Option(w.name,w.key));
 if(moved)select.dispatchEvent(new Event('change',{bubbles:true}));
}
function sqlWarehouseSyncBoxes(){
 const list=document.querySelector('#art-bodegas');if(!list)return;
 for(const w of warehouseDirectory){
  let box=[...list.querySelectorAll('input[name=bodega]')].find(b=>b.value===w.key);
  if(!box&&w.active){const sample=list.querySelector('label');if(!sample)continue;const label=sample.cloneNode(true);box=label.querySelector('input');box.value=w.key;box.checked=box.defaultChecked=false;label.lastChild.textContent=w.name;list.append(label);}
  if(box){box.disabled=!w.active;box.closest('label')?.toggleAttribute('hidden',!w.active);}
 }
}
function sqlWarehouseSyncAll(){for(const s of document.querySelectorAll(sqlWarehouseSelects))sqlWarehouseSyncSelect(s);sqlWarehouseSyncBoxes();window.sqlArticleStockPaint?.();}
for(const type of ['focusin','mousedown','touchstart'])document.addEventListener(type,e=>{const select=e.target instanceof HTMLSelectElement?e.target:null;if(select?.matches(sqlWarehouseSelects))sqlWarehouseSyncSelect(select);},{capture:true,passive:true});
{let queued=new Set();new MutationObserver(records=>{
  for(const r of records)for(const n of r.addedNodes){
   if(n.nodeType!==1)continue;
   if(n.tagName==='OPTION'){const s=n.parentElement?.closest?.('select');if(s?.matches(sqlWarehouseSelects))queued.add(s);continue;}
   if(n.tagName==='SELECT'){if(n.matches(sqlWarehouseSelects))queued.add(n);continue;}
   if(n.getElementsByTagName('select').length)for(const s of n.querySelectorAll(sqlWarehouseSelects))queued.add(s);
  }
  if(queued.size){const list=[...queued];queued=new Set();for(const s of list)if(s.isConnected)sqlWarehouseSyncSelect(s);}
 }).observe(document.documentElement,{childList:true,subtree:true});}
const warehouseDirectory=[""")
# Configuración → Facturación: Bodega de facturación POS (only active warehouses; Bodega principal when none
# is chosen or the chosen one is switched off). The POS shows it and the server takes it from this setting.
replace("let roundingEnabled=true;","let roundingEnabled=true;let posBillingWarehouse='';")
replace("electronicPanel.append(missingSoundControls);",r"""const posWarehouseControls=document.createElement('fieldset');posWarehouseControls.style.marginTop='12px';
posWarehouseControls.innerHTML='<legend>Bodega de facturación POS</legend><p>Las ventas y devoluciones de Facturación POS usan esta bodega. Solo aparecen las bodegas activas.</p><label>Bodega<select data-billing-warehouse data-warehouse></select></label>';
{const sel=posWarehouseControls.querySelector('select');const main=sqlPrincipalWarehouseKey();sel.append(...warehouseDirectory.map(w=>new Option(w.name,w.key,w.key===main,w.key===main)));
 sel.addEventListener('change',()=>{posBillingWarehouse=sel.value;sqlPosWarehouseShow();window.sqlConfigSync?.();});}
electronicPanel.append(posWarehouseControls,missingSoundControls);""")
replace("headerStyle.textContent=`#articulos-cedi .pos-window .pos-header.pos-header-row{",
 "headerStyle.textContent=`#articulos-cedi .pos-window select[data-pos-warehouse]:disabled{opacity:1;color:inherit;appearance:none;-webkit-appearance:none;background-image:none;cursor:default;background-color:var(--soft)} #articulos-cedi .pos-window .pos-header.pos-header-row{")
replace("""function renderWarehouseDirectory(){
 const body=warehouseTable.tBodies[0];body.replaceChildren();
 for(const w of warehouseDirectory){
  const row=body.insertRow();row.insertCell().textContent=w.id;""","""function renderWarehouseDirectory(){
 const body=warehouseTable.tBodies[0];body.replaceChildren();
 for(const w of [...warehouseDirectory].sort((a,b)=>(a.code||'~').localeCompare(b.code||'~')).filter(w=>!w.deleted&&(w.active||sqlShowInactiveWarehouses))){
  const row=body.insertRow();row.insertCell().textContent=w.code||'';""")
replace("const actions=row.insertCell(),edit=document.createElement('button');edit.type='button';edit.textContent='Cambiar nombre';actions.append(edit);",
 r"""const actions=row.insertCell(),edit=document.createElement('button');edit.type='button';edit.textContent='Cambiar nombre';actions.append(edit);
  if(w.id!=='ID-BODEGA-002'){const del=document.createElement('button');del.type='button';del.textContent='Eliminar';del.dataset.deleteWarehouse=w.id;del.style.marginLeft='6px';actions.append(del);
   del.onclick=async()=>{
    if(!await window.pos365Confirm('¿Eliminar la bodega '+(w.code?w.code+' · ':'')+w.name+'?\n\nSolo se puede si todos los artículos tienen existencia 0 en ella. Queda guardada en SQL para el historial, pero ya no aparecerá en el sistema y su ID no se vuelve a usar.',{title:'Eliminar bodega',ok:'Eliminar'}))return;
    del.disabled=true;
    try{
     const r=await fetch('/api/warehouses/'+encodeURIComponent(w.id)+'/delete',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({revision:w.revision||0})});
     const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'No se eliminó la bodega (HTTP '+r.status+').');
     sqlWarehouseApply(data.items);sqlWarehouseStatus.textContent='Bodega '+w.name+' eliminada. Queda guardada en SQL para el historial.';
    }catch(e){del.disabled=false;sqlWarehouseStatus.textContent=e.message;}
   };}""")
# Notas Comercial Internos and CXC list only the active warehouses.
replace("Array.from(document.querySelectorAll('[name=bodega] option, [name=compraBodega] option'),o=>o.value).filter(Boolean))];if(!warehouses.length)warehouses.push('Belén');",
 "Array.from(document.querySelectorAll('[name=bodega] option, [name=compraBodega] option'),o=>o.disabled?'':o.value).filter(Boolean))];if(!warehouses.length)warehouses.push(sqlPrincipalWarehouseKey()||'Desamparados');")
replace("root.querySelectorAll('[data-ii-form] [name=bodega] option,[name=compraBodega] option,#art-bodegas input[name=bodega]'),o=>o.value).filter(Boolean))];",
 "root.querySelectorAll('[data-ii-form] [name=bodega] option,[name=compraBodega] option,#art-bodegas input[name=bodega]'),o=>o.disabled?'':o.value).filter(Boolean))];")
# Facturación POS: its Bodega selector starts on the Bodega principal; each sale takes its units out of it.
replace("posWarehouseLabel.append(posWarehouseSelect);compactHeader.append(posWarehouseLabel);","{const main=sqlPosWarehouseKey();for(const o of posWarehouseSelect.options)o.defaultSelected=o.value===main;if(main)posWarehouseSelect.value=main;}posWarehouseSelect.setAttribute('aria-label','Bodega de la venta');posWarehouseSelect.disabled=true;posWarehouseSelect.title='Se fija en Configuración → Facturación';posWarehouseLabel.append(posWarehouseSelect);compactHeader.append(posWarehouseLabel);")
# Dashboard POS: an article with no stock row has 0, in every warehouse and in total.
replace("""function inventoryStock(product,warehouse=''){
 const byWarehouse=product.stockByWarehouse;
 if(warehouse){const value=byWarehouse?.[warehouse];return typeof value==='number'&&Number.isFinite(value)?value:null;}""","""function inventoryStock(product,warehouse=''){
 const byWarehouse=product.stockByWarehouse;
 if(warehouse){const value=Number(byWarehouse?.[warehouse]??0);return Number.isFinite(value)?value:0;}""")
replace("""if(values.length&&values.every(value=>typeof value==='number'&&Number.isFinite(value)))return values.reduce((sum,value)=>sum+value,0);}
 return null;
}""","""if(values.length&&values.every(value=>typeof value==='number'&&Number.isFinite(value)))return values.reduce((sum,value)=>sum+value,0);}
 return 0;
}""")
replace("controls.warehouse.value?'. Se muestran existencias de la bodega elegida solo cuando existe ese desglose.'","controls.warehouse.value?'. Existencia de la bodega elegida.'")
replace("'. Existencia agregada registrada; compras y ventas de prueba aún no modifican inventario.'","'. Existencia total de todas las bodegas; sin movimientos es 0.'")
# Ítem column of Compras: light orange fill when the line's article is new; existing articles keep the normal look.
# !important: the general rule '#articulos-cedi input[readonly]' (gray background) would win otherwise.
# Every cell of the table that cannot be edited gets a very soft green; editable ones stay plain (style added with the first row).
replace("function showPurchaseCurrentGain(row,product){\n",
 """let sqlItemStyle=null;
function sqlEnsureItemStyle(){
 if(!sqlItemStyle){sqlItemStyle=document.createElement('style');sqlItemStyle.textContent='#articulos-cedi .purchase-table td input:not([type=checkbox]):is([readonly],:disabled){background:light-dark(#eef7f1,#1f2d24)!important}#articulos-cedi .purchase-table tr[data-article-state=new] input[aria-label="Ítem"]{background:light-dark(#ffedd5,#5a3412)!important;color:light-dark(#9a3412,#fed7aa)!important;border-color:light-dark(#fdba74,#9a3412)!important;font-weight:700}#articulos-cedi .purchase-table td:has(>output[aria-label="% Gan. actual"]){text-align:center}';purchasesMain.append(sqlItemStyle);}
}
function sqlMarkPurchaseItem(row,product){
 sqlEnsureItemStyle();
 const state=product?(product.sqlId||!String(product.id||'').startsWith('xml-')?'existing':'new'):(row.dataset.xmlIndex!==undefined&&currentPurchaseXml?'new':'');
 const item=row.querySelector('[aria-label="Ítem"]');
 if(state){row.dataset.articleState=state;if(item){if(state==='new')item.title='Artículo nuevo';else item.removeAttribute('title');}}
 else{delete row.dataset.articleState;if(item)item.removeAttribute('title');}
 // Only a new article (created from this XML) lets Nombre and Cant. x CJ be changed before it is saved.
 const editable=state==='new'&&Boolean(product)&&String(product.id||'').startsWith('xml-');
 const barcode=row.querySelector('[aria-label="Código de barras"]');if(barcode)barcode.value=product?.barcode||'';
 for(const label of ['Código de barras','Nombre','Cant. x CJ']){
  const input=row.querySelector('[aria-label="'+label+'"]');if(!input)continue;
  input.readOnly=!editable;
  if(editable&&!input.dataset.sqlNewEdit){input.dataset.sqlNewEdit='1';input.addEventListener('change',()=>sqlEditNewArticle(input,label));}
 }
 // Linked by itself through Otros códigos (not by the Código proveedor of this supplier): light purple, to be checked.
 const source=row.dataset.xmlIndex!==undefined?currentPurchaseXml?.rows[Number(row.dataset.xmlIndex)]:null;
 const byOther=Boolean(source&&product?.sqlId&&row.dataset.xmlMatch===undefined&&String(product.details?.general?.find(f=>f[0]==='referencia')?.[1]||'').trim()!==String(source.providerCode||'').trim());
 if(byOther)row.dataset.xmlAuto='1';else delete row.dataset.xmlAuto;
 // A purple line (match chosen with the eye or linked by Otros códigos) lets Código de barras be typed: the line
 // takes the SQL article that has that code.
 const barcodeInput=row.querySelector('[aria-label="Código de barras"]');
 if(barcodeInput&&product?.sqlId&&(byOther||row.dataset.xmlMatch!==undefined)){
  barcodeInput.readOnly=false;
  if(!barcodeInput.dataset.sqlRelink){barcodeInput.dataset.sqlRelink='1';barcodeInput.addEventListener('change',()=>sqlBarcodeRelink(barcodeInput));}
 }
 if(row.dataset.xmlMatch!==undefined&&product&&item)item.title='Coincidencia elegida: '+[product.code,product.name].filter(Boolean).join(' · ');
 else if(byOther&&item)item.title='Coincidencia automática por otros códigos: '+[product.code,product.name].filter(Boolean).join(' · ')+'. Revísela con el ojito.';
 sqlXmlEye(row,state);
}
// Aviso when the typed barcode belongs to an existing article: Regresar keeps the line as it was; the other button
// opens that article in Mantenimiento de artículos (Modificación, as F5 does) so the XML or supplier code can be added.
function sqlBarcodeTakenNotice(input,value,found){
 const dialog=document.createElement('dialog');dialog.className='cabys-dialog';dialog.setAttribute('aria-labelledby','sql-barcode-title');
 const title=document.createElement('h3');title.id='sql-barcode-title';title.textContent='Aviso';
 const text=document.createElement('p');text.textContent='Ya existe un producto con este código de barras ('+value+'): '+[found.code,found.name].filter(Boolean).join(' · ')+'.';
 const actions=document.createElement('div');actions.style.cssText='display:flex;gap:8px;justify-content:flex-end;flex-wrap:wrap';
 const back=document.createElement('button');back.type='button';back.textContent='Regresar';
 const open=document.createElement('button');open.type='button';open.className='primary';open.textContent='Ir a Mantenimiento de artículo';
 actions.append(back,open);dialog.append(title,text,actions);purchasesMain.append(dialog);
 const close=()=>{dialog.close();dialog.remove();};
 back.onclick=()=>{close();input.focus();input.select();};
 dialog.addEventListener('cancel',event=>{event.preventDefault();back.onclick();});
 open.onclick=()=>{close();input.focus({preventScroll:true});window.sqlPurchaseArticleOverride={id:found.sqlId||found.id,code:value};openArticlesFromPurchases();};
 dialog.showModal();back.focus();
}
// Artículos saved after it was opened from Compras (F5 or the barcode Aviso): back to Compras at the same line. A line
// of a new XML article takes the article just saved (it is no longer orange) and the pending new article is dropped;
// a line of an existing article is refreshed with its saved data.
window.sqlArticleSavedFromPurchase=async id=>{
 const context=purchaseArticleReturn;if(!context)return;
 const row=context.focus?.closest?.('.purchase-table tbody tr');
 let product=null;
 try{
  const r=await fetch('/api/purchases/original/products?ids='+encodeURIComponent(id),{cache:'no-store'});
  const d=r.ok?await r.json():{items:[]};
  for(const item of d.items||[])savedTrialProducts.set(item.barcode||item.id,item);
  product=(d.items||[])[0]||null;
 }catch{}
 returnToPurchases();
 if(!product||!row?.isConnected||row.dataset.xmlIndex===undefined||!currentPurchaseXml)return;
 const oldKey=currentPurchaseXml.mapping[Number(row.dataset.xmlIndex)];
 const rows=[...purchasesMain.querySelectorAll('.purchase-table tbody tr')].filter(r=>r.dataset.xmlIndex!==undefined&&currentPurchaseXml.mapping[Number(r.dataset.xmlIndex)]===oldKey);
 const status=purchasesMain.querySelector('[data-purchase-status]');
 if(String(oldKey||'').startsWith('xml-')){
  for(const r of rows)populateXmlPurchaseRow(r,product);
  xmlPendingArticles=xmlPendingArticles.filter(p=>p.id!==oldKey);
  if(status)status.textContent='Línea vinculada al artículo '+[product.code,product.name].filter(Boolean).join(' · ')+'.';
 }else{
  for(const r of rows)populateXmlPurchaseRow(r);
 }
 requestAnimationFrame(()=>{if(context.focus?.isConnected)context.focus.focus({preventScroll:true});});
};
// A change goes to the new article (name or units per box) and to every line of the XML that uses it.
function sqlEditNewArticle(input,label){
 const row=input.closest('tr'),key=row?.dataset.xmlProductId||'',product=key?pendingProduct(key):null;
 if(input.readOnly||!product||!String(product.id||'').startsWith('xml-'))return;
 const general=product.details.general,set=(name,value)=>{const field=general.find(f=>f[0]===name);if(field)field[1]=value;else general.push([name,value,null]);};
 const rows=[...purchasesMain.querySelectorAll('.purchase-table tbody tr')].filter(r=>r.dataset.xmlProductId===key);
 const status=purchasesMain.querySelector('[data-purchase-status]');
 if(label==='Código de barras'){
  const value=input.value.trim().slice(0,100);
  const other=xmlPendingArticles.find(p=>p!==product&&value&&String(p.barcode||'')===value);
  if(other){input.value=product.barcode||'';if(status)status.textContent='El código de barras '+value+' ya está en el artículo nuevo '+other.name+'.';return;}
  const apply=()=>{product.barcode=value;set('barras',value);for(const r of rows)r.querySelector('[aria-label="Código de barras"]').value=value;};
  if(!value){apply();return;}
  // An article already in SQL with this code: the barcode is not taken and the Aviso offers to open that article.
  input.readOnly=true;
  // The barcode is only taken after the check: when it cannot be done (session closed, server down) the cell goes back.
  fetch('/api/purchases/original/products?code='+encodeURIComponent(value),{cache:'no-store'}).then(r=>r.ok?r.json():Promise.reject(Object.assign(Error('HTTP '+r.status),{status:r.status}))).then(data=>{
   const found=(data.items||[]).find(p=>[p.code,p.barcode,...(Array.isArray(p.codes)?p.codes:[])].some(c=>String(c||'').trim()===value));
   if(!found){apply();return;}
   input.value=product.barcode||'';
   sqlBarcodeTakenNotice(input,value,found);
  }).catch(error=>{
   input.value=product.barcode||'';
   const text=error.status===401||error.status===403?'Su sesión se cerró, por eso no se pudo revisar el código de barras '+value+'. Entre de nuevo al sistema y vuelva a cargar el XML.':'No se pudo revisar el código de barras '+value+' ('+error.message+'). Intente de nuevo.';
   if(status)status.textContent=text;
   alert(text);
  })
  .finally(()=>{input.readOnly=false;});
  return;
 }
 if(label==='Nombre'){
  const name=input.value.replace(/\\s+/g,' ').trim().slice(0,250);
  if(!name){input.value=product.name;if(status)status.textContent='El artículo nuevo necesita un nombre.';return;}
  product.name=name;set('nombre',name);
  for(const r of rows)r.querySelector('[aria-label="Nombre"]').value=name;
 }else{
  const units=Number(String(input.value).replace(',','.'));
  if(!Number.isSafeInteger(units)||units<1||units>100000){formatPurchaseNumber(input,getProductUnitsPerBox(product));if(status)status.textContent='Cant. x CJ debe ser un número entero de 1 o más.';return;}
  set('caja',String(units));
  for(const r of rows){formatPurchaseNumber(r.querySelector('[aria-label="Cant. x CJ"]'),units);applyXmlPurchasePresentation(r);}
 }
}
// Compras XML "Buscar coincidencia": an orange line (new article, or without article) has an eye at the right of
// Código de barras. It opens the articles of SQL whose code, barcode, other codes or supplier code (of any supplier) is
// the code of the XML line, the same search as the Conciliación de artículos, and a search by name or code. The chosen
// article replaces the line (Código, Código de barras, Nombre, Cant. x CJ, Existencia, % Gan. actual and Costo actual
// come from SQL; Nombre and Cant. x CJ cannot be changed) and Ítem turns light purple. The XML quantity, cost, discounts
// and IVA stay. No new article is created for it, and Procesar keeps the XML code with that article.
let sqlMatchStyle=null;
function sqlEnsureMatchStyle(){
 if(sqlMatchStyle)return;
 sqlMatchStyle=document.createElement('style');
 sqlMatchStyle.textContent='#articulos-cedi .purchase-table :is(tr[data-xml-match],tr[data-xml-auto]) input[aria-label="Ítem"]{background:light-dark(#d8b4fe,#581c87)!important;color:light-dark(#3b0764,#f3e8ff)!important;border-color:light-dark(#9333ea,#c084fc)!important;font-weight:700}'
  +'#articulos-cedi .purchase-table td.sql-eye-cell{position:relative}#articulos-cedi .purchase-table td.sql-eye-cell>input{padding-right:22px}'
  +'#articulos-cedi .sql-xml-eye{position:absolute;right:3px;top:50%;transform:translateY(-50%);width:19px;height:19px;min-width:0;min-height:0;padding:0;margin:0;border:0;border-radius:4px;background:transparent;color:light-dark(#6d28d9,#c4b5fd);cursor:pointer;display:flex;align-items:center;justify-content:center;box-shadow:none}'
  +'#articulos-cedi .sql-xml-eye svg{display:block;flex:none;width:15px!important;height:15px!important;min-width:15px;max-width:none!important;max-height:none!important}'
  +'#articulos-cedi .sql-xml-eye:hover,#articulos-cedi .sql-xml-eye:focus-visible{background:light-dark(#ede9fe,#3b2a63)}'
  +'#articulos-cedi .sql-match-dialog{width:min(1150px,96vw);max-width:96vw}#articulos-cedi .sql-match-dialog table{table-layout:auto!important;width:max-content!important;min-width:100%;border-collapse:collapse;font-size:13px}'
  +'#articulos-cedi .sql-match-dialog th,#articulos-cedi .sql-match-dialog td{padding:5px 6px;border-bottom:1px solid light-dark(#e5e7eb,#374151);text-align:left;white-space:nowrap;vertical-align:middle}'
  +'#articulos-cedi .sql-match-dialog th{position:sticky;top:0;background:light-dark(#f9fafb,#1f2937)}#articulos-cedi .sql-match-dialog .num{text-align:right}#articulos-cedi .sql-match-dialog td.name{white-space:normal;min-width:220px}'
  +'#articulos-cedi .sql-match-dialog tbody tr{cursor:pointer}#articulos-cedi .sql-match-dialog tbody tr:hover,#articulos-cedi .sql-match-dialog tbody tr.current{background:light-dark(#f5f3ff,#2e2450)}';
 purchasesMain.append(sqlMatchStyle);
}
function sqlXmlEye(row,state){
 const input=row.querySelector('[aria-label="Código de barras"]'),cell=input?.closest('td');if(!cell)return;
 const wanted=row.dataset.xmlIndex!==undefined&&Boolean(currentPurchaseXml);
 let eye=cell.querySelector('.sql-xml-eye');
 if(!wanted){eye?.remove();cell.classList.remove('sql-eye-cell');return;}
 sqlEnsureMatchStyle();cell.classList.add('sql-eye-cell');
 if(eye)return;
 eye=document.createElement('button');eye.type='button';eye.className='sql-xml-eye';eye.title='Buscar coincidencia';eye.setAttribute('aria-label','Buscar coincidencia');eye.tabIndex=-1;
 eye.innerHTML='<svg width="15" height="15" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><path d="M2 12s3.5-7 10-7 10 7 10 7-3.5 7-10 7S2 12 2 12z"/><circle cx="12" cy="12" r="3"/></svg>';
 eye.addEventListener('mousedown',event=>event.preventDefault());
 eye.addEventListener('click',event=>{event.preventDefault();event.stopPropagation();sqlOpenXmlMatch(row);});
 cell.append(eye);
}
function sqlXmlRowsByKey(key){return [...purchasesMain.querySelectorAll('.purchase-table tbody tr')].filter(r=>r.dataset.xmlIndex!==undefined&&currentPurchaseXml.mapping[Number(r.dataset.xmlIndex)]===key);}
function sqlMatchSupplierName(product){
 const value=purchaseSupplierValue(product);if(!value||value==='Sin asignar')return '';
 const contact=(captureContactsState()?.records||[]).find(c=>c.id===value);
 return contact?.name||product.sqlSupplierName||value;
}
function sqlMatchNumber(value,decimals){return value===null||value===undefined||value===''||!Number.isFinite(Number(value))?'':Number(value).toLocaleString('es-CR',{minimumFractionDigits:decimals,maximumFractionDigits:decimals});}
function sqlOpenXmlMatch(row){
 if(!currentPurchaseXml||row.dataset.xmlIndex===undefined)return;
 const index=Number(row.dataset.xmlIndex),source=currentPurchaseXml.rows[index];if(!source)return;
 sqlEnsureMatchStyle();
 const matched=row.dataset.xmlMatch!==undefined,currentKey=matched?currentPurchaseXml.mapping[index]:'';
 const dialog=document.createElement('dialog');dialog.className='cabys-dialog sql-match-dialog';dialog.setAttribute('aria-labelledby','sql-match-title');
 dialog.innerHTML='<h3 id="sql-match-title" style="margin:0 0 6px">Buscar coincidencia</h3><p data-line style="margin:0 0 8px"></p>'
  +'<label style="display:flex;gap:8px;align-items:center;margin:0 0 6px">Buscar <input type="search" data-q placeholder="Nombre o código del artículo" autocomplete="off" style="flex:1;min-width:0"></label>'
  +'<p data-note role="status" style="margin:0 0 6px;opacity:.85"></p>'
  +'<div style="max-height:min(420px,52vh);overflow:auto"><table><thead><tr><th>Código</th><th>Código de barras</th><th>Código proveedor</th><th>Nombre</th><th>Proveedor</th><th class="num">Cant. x CJ</th><th class="num">Existencia</th><th class="num">Costo actual S/IVA</th><th>Coincide por</th><th></th></tr></thead><tbody></tbody></table></div>'
  +'<div style="display:flex;gap:8px;justify-content:flex-end;flex-wrap:wrap;margin-top:10px"><button type="button" data-new hidden>Dejar como artículo nuevo</button><button type="button" data-unmatch hidden>Quitar coincidencia</button><button type="button" data-esc title="Salir sin cambiar la línea (tecla Esc)">ESC</button></div>';
 const q=dialog.querySelector('[data-q]'),note=dialog.querySelector('[data-note]'),body=dialog.querySelector('tbody'),unmatch=dialog.querySelector('[data-unmatch]');
 dialog.querySelector('[data-line]').textContent='Línea '+(index+1)+' del XML · Código '+source.providerCode+' · '+source.name;
 let items=[],current=0,seq=0,timer=0;
 const close=()=>{clearTimeout(timer);seq++;dialog.close();dialog.remove();row.querySelector('[aria-label="Cantidad"]')?.focus({preventScroll:true});};
 const choose=product=>{close();sqlApplyXmlMatch(row,product);};
 const paint=()=>{[...body.rows].forEach((tr,i)=>tr.classList.toggle('current',i===current));body.rows[current]?.scrollIntoView({block:'nearest'});};
 const render=list=>{
  items=list.filter(p=>p&&p.sqlId);current=0;body.replaceChildren();
  for(const product of items){
   const tr=document.createElement('tr');
   const cells=[product.code,product.barcode,String(product.details?.general?.find(f=>f[0]==='referencia')?.[1]||''),product.name,sqlMatchSupplierName(product),
    sqlMatchNumber(getProductUnitsPerBox(product),0),sqlMatchNumber(purchaseWarehouseStock(product),2),sqlMatchNumber(getProductCurrentCost(product,costBasis.value),2)];
   cells.push(product.sqlMatchReason||'');
   cells.forEach((value,i)=>{const td=document.createElement('td');td.textContent=value||'';if(i===3)td.className='name';if(i>=5&&i<=7)td.className='num';tr.append(td);});
   const td=document.createElement('td'),pick=document.createElement('button');pick.type='button';pick.className='primary';
   pick.textContent=product.id===currentKey?'Elegida':'Elegir';pick.disabled=product.id===currentKey;td.append(pick);tr.append(td);
   tr.onclick=()=>{if(product.id!==currentKey)choose(product);};
   body.append(tr);
  }
  paint();
 };
 const fetchItems=async params=>{
  const r=await fetch('/api/purchases/original/products?'+new URLSearchParams(params),{cache:'no-store'});
  if(r.status===401||r.status===403)throw Error('Su sesión se cerró. Entre de nuevo al sistema y vuelva a cargar el XML.');
  if(!r.ok)throw Error('No se pudo buscar en SQL (error '+r.status+'). Intente de nuevo.');
  return (await r.json()).items||[];
 };
 const codes=[...new Set([source.providerCode,...(source.commercial||[]).map(c=>c.code)].map(c=>String(c||'').trim()).filter(Boolean))];
 // By code (code, barcode, other codes or supplier code of any supplier) and by name: the longest words of the XML
 // name, ranked by how many words they share. Code matches go first.
 const auto=async()=>{
  const my=++seq;note.textContent='Buscando coincidencias en SQL…';
  try{
   const found=new Map();
   for(const code of codes)for(const product of await fetchItems({code})){product.sqlMatchReason='Código';product.sqlMatchScore=1000;found.set(product.id,product);}
   const byCode=found.size;
   const words=sqlNameWords(source.name).sort((a,b)=>b.length-a.length).slice(0,3);
   const byName=new Map();
   for(const word of words)for(const product of await fetchItems({q:word})){if(found.has(product.id)||byName.has(product.id))continue;const score=sqlNameScore(source.name,product.name);if(score>0){product.sqlMatchReason='Nombre ('+score+(score===1?' palabra)':' palabras)');product.sqlMatchScore=score;byName.set(product.id,product);}}
   if(my!==seq)return;
   const named=[...byName.values()].sort((a,b)=>b.sqlMatchScore-a.sqlMatchScore||String(a.name).localeCompare(String(b.name))).slice(0,40);
   render([...found.values(),...named]);
   note.textContent=byCode||named.length?(byCode?byCode+' por código ('+codes.join(', ')+')':'Ninguna por código ('+codes.join(', ')+')')+' y '+named.length+' por nombre. Revise el nombre antes de elegir.':'No hay coincidencias en SQL por código ('+codes.join(', ')+') ni por nombre. Busque por nombre o código.';
  }catch(error){if(my===seq){render([]);note.textContent=error.message;}}
 };
 q.addEventListener('input',()=>{
  clearTimeout(timer);const text=q.value.trim();
  if(!text){auto();return;}
  timer=setTimeout(async()=>{
   const my=++seq;note.textContent='Buscando…';
   try{const list=await fetchItems({q:text});if(my!==seq)return;render(list);note.textContent=list.length?list.length+(list.length>=100?' o más':'')+(list.length===1?' artículo encontrado.':' artículos encontrados.'):'No se encontró ningún artículo con "'+text+'".';}
   catch(error){if(my===seq){render([]);note.textContent=error.message;}}
  },300);
 });
 q.addEventListener('keydown',event=>{
  if(event.key==='ArrowDown'&&items.length){event.preventDefault();current=Math.min(items.length-1,current+1);paint();}
  else if(event.key==='ArrowUp'&&items.length){event.preventDefault();current=Math.max(0,current-1);paint();}
  else if(event.key==='Enter'){event.preventDefault();const product=items[current];if(product&&product.id!==currentKey)choose(product);}
 });
 dialog.addEventListener('cancel',event=>{event.preventDefault();close();});
 dialog.querySelector('[data-esc]').onclick=close;
 unmatch.hidden=!matched;
 unmatch.onclick=()=>{close();sqlRemoveXmlMatch(row);};
 // A line linked by itself through Otros códigos can go back to a new article.
 const asNew=dialog.querySelector('[data-new]');asNew.hidden=row.dataset.xmlAuto===undefined;
 asNew.onclick=()=>{close();sqlXmlLineAsNew(row);};
 purchasesMain.append(dialog);dialog.showModal();q.focus();auto();
}
function sqlApplyXmlMatch(row,product){
 if(!currentPurchaseXml||row.dataset.xmlIndex===undefined)return;
 const index=Number(row.dataset.xmlIndex),key=currentPurchaseXml.mapping[index]||'',matched=row.dataset.xmlMatch!==undefined;
 // The lines that share the new article of this XML code change together; a line without article changes alone.
 const code=currentPurchaseXml.rows[index]?.providerCode;
 const rows=key?sqlXmlRowsByKey(key).filter(r=>(r.dataset.xmlMatch!==undefined)===matched&&currentPurchaseXml.rows[Number(r.dataset.xmlIndex)]?.providerCode===code):[row];
 const original=matched?row.dataset.xmlMatchOriginal||'':key;
 savedTrialProducts.set(product.barcode||product.id,product);
 for(const r of rows){r.dataset.xmlMatch='1';r.dataset.xmlMatchOriginal=original;populateXmlPurchaseRow(r,product);}
 const status=purchasesMain.querySelector('[data-purchase-status]');
 if(status)status.textContent=(rows.length===1?'Línea vinculada':rows.length+' líneas vinculadas')+' por coincidencia al artículo '+[product.code,product.name].filter(Boolean).join(' · ')+'. Al Procesar, el código '+currentPurchaseXml.rows[index].providerCode+' del XML queda guardado en ese artículo.';
}
function sqlBarcodeRelink(input){
 const row=input.closest('tr');
 if(!row||!currentPurchaseXml||row.dataset.xmlIndex===undefined||(row.dataset.xmlAuto===undefined&&row.dataset.xmlMatch===undefined))return;
 const key=currentPurchaseXml.mapping[Number(row.dataset.xmlIndex)],current=key?pendingProduct(key):null;
 if(!current?.sqlId)return;
 const value=input.value.trim().slice(0,100),status=purchasesMain.querySelector('[data-purchase-status]');
 const back=()=>{input.value=current.barcode||'';};
 if(!value||value===String(current.barcode||'').trim()){back();return;}
 input.readOnly=true;
 fetch('/api/purchases/original/products?code='+encodeURIComponent(value),{cache:'no-store'}).then(r=>r.ok?r.json():Promise.reject(Object.assign(Error('error '+r.status),{status:r.status}))).then(data=>{
  const found=(data.items||[]).filter(p=>[p.code,p.barcode,...(Array.isArray(p.codes)?p.codes:[])].some(c=>String(c||'').trim().toLowerCase()===value.toLowerCase()));
  if(found.length===1){
   if(found[0].id===current.id){back();return;}
   sqlApplyXmlMatch(row,found[0]);
   return;
  }
  back();
  const text=found.length>1?'El código '+value+' está en '+found.length+' artículos. Use el ojito para elegir el correcto.':'No existe ningún artículo en SQL con el código de barras '+value+'. La línea quedó como estaba.';
  if(status)status.textContent=text;
  alert(text);
 }).catch(error=>{
  back();
  const text=error.status===401||error.status===403?'Su sesión se cerró, por eso no se pudo buscar el código '+value+'. Entre de nuevo al sistema y vuelva a cargar el XML.':'No se pudo buscar el código '+value+' ('+error.message+'). Intente de nuevo.';
  if(status)status.textContent=text;
  alert(text);
 }).finally(()=>{if(row.dataset.xmlAuto!==undefined||row.dataset.xmlMatch!==undefined)input.readOnly=false;});
}
function sqlXmlLineAsNew(row){
 if(!currentPurchaseXml||row.dataset.xmlIndex===undefined)return;
 const index=Number(row.dataset.xmlIndex),source=currentPurchaseXml.rows[index],key=currentPurchaseXml.mapping[index]||'',supplierId=currentPurchaseXml.supplierId;
 const status=purchasesMain.querySelector('[data-purchase-status]');
 if(!supplierId){if(status)status.textContent='Elija primero el proveedor del XML.';return;}
 let product=xmlPendingArticles.find(p=>p.details?.general?.some(f=>f[0]==='referencia'&&f[1]===source.providerCode));
 if(!product){product=createXmlPendingProduct(source,'sql-new-'+supplierId);const field=product.details.general.find(f=>f[0]==='proveedor');if(field)field[1]=supplierId;}
 const rows=key?sqlXmlRowsByKey(key).filter(r=>r.dataset.xmlMatch===undefined&&currentPurchaseXml.rows[Number(r.dataset.xmlIndex)]?.providerCode===source.providerCode):[row];
 for(const r of rows)populateXmlPurchaseRow(r,product);
 if(status)status.textContent='La línea quedó como artículo nuevo (ítem en naranja). Se crea al Procesar la compra.';
}
function sqlRemoveXmlMatch(row){
 if(!currentPurchaseXml||row.dataset.xmlMatch===undefined)return;
 const key=currentPurchaseXml.mapping[Number(row.dataset.xmlIndex)]||'',original=row.dataset.xmlMatchOriginal||'';
 const rows=sqlXmlRowsByKey(key).filter(r=>r.dataset.xmlMatch!==undefined&&(r.dataset.xmlMatchOriginal||'')===original);
 const back=original?pendingProduct(original):null;
 for(const r of rows){
  delete r.dataset.xmlMatch;delete r.dataset.xmlMatchOriginal;
  if(back)populateXmlPurchaseRow(r,back);
  else{currentPurchaseXml.mapping[Number(r.dataset.xmlIndex)]=null;populateXmlPurchaseRow(r);applyXmlPurchasePresentation(r);}
 }
 const status=purchasesMain.querySelector('[data-purchase-status]');
 if(status)status.textContent='Coincidencia quitada: la línea quedó como venía del XML.';
}
function showPurchaseCurrentGain(row,product){
sqlMarkPurchaseItem(row,product);
""")
# Schema 37: Proceso → Orden de compra saves OC-00001 in SQL and Buscar órdenes loads its articles from SQL.
replace("try{trialHasEdits=true;await persistPurchaseConfirmed();}\n catch(error){purchaseOrders.pop();",
 "try{Object.assign(order,await window.sqlPurchaseOrderSave(order));}\n catch(error){purchaseOrders.pop();")
replace("status.textContent='Orden de compra '+sequence+' guardada como pendiente.';","status.textContent='Orden de compra '+order.sequence+' guardada como pendiente.';")
replace("select.onclick=()=>{\n   restorePurchaseDraft(structuredClone(order.draft));",
 "select.onclick=async()=>{\n   select.disabled=true;try{await window.sqlPurchaseDraftPrefetch(order.draft);}catch(error){status.textContent='No se pudo cargar la orden: '+error.message;select.disabled=false;return;}\n   restorePurchaseDraft(structuredClone(order.draft));")

# Original main layouts and promotion rules, adapted to SQL catalog and transactional edits.
a=s.index("const dynamicsMenu=document.createElement('button');")
b=s.index("const purchasesMenu=document.createElement('button');",a)
s=s[:a]+(root/'scripts/native-dynamics.js').read_text(encoding='utf-8')+'\n'+s[b:]
a=s.index('function installTwinCodesModule(){')
b=s.index('function cashOutExportRows(',a)
s=s[:a]+(root/'scripts/native-provider-codes.js').read_text(encoding='utf-8')+'\n'+s[b:]
# Cloud-only notice settings cannot operate against the local SQL API.
replace("const dynamicAdd=root.querySelector('[data-dynamics-add]');","const dynamicAdd=null;")


# Control de salidas: retain the original view and exports, connect only its own persistence.
cash_start=s.index('function bindCashOutForm(')
cash_end=s.index('\nfunction getTwinCodeRows(',cash_start)
cash=s[cash_start:cash_end]
def cash_replace(old,new):
 global cash
 if cash.count(old)!=1: raise RuntimeError('Anclaje Control de salidas: '+old[:100])
 cash=cash.replace(old,new)
# Version 1.97 brings its own Rubros field (same three rubros the SQL API validates), awaits saveRecord
# in commit() and exports the rubro, so only the persistence and wording are adapted here.
cash=cash.replace('salidas de prueba','salidas registradas').replace('en esta prueba','en SQL Server')
s=s[:cash_start]+cash+s[cash_end:]
a=s.index('function installCashOutModule(){')
b=s.index('\nfunction purchaseHasPayments(',a)
cash=s[a:b]
cash_replace("panel.querySelector('.cash-preview-label').textContent='Vista de prueba';","panel.querySelector('.cash-preview-label').textContent='SQL Server · Control de salidas';")
a2=cash.index('const controller=bindCashOutForm(')
b2=cash.index('\nconst purchaseAccess=',a2)
cash=cash[:a2]+(root/'scripts/native-cash-outs.js').read_text(encoding='utf-8')+cash[b2:]
cash_replace('item.onclick=()=>{showConfiguration(false);','item.onclick=async()=>{showConfiguration(false);')
cash_replace("controller.refresh();purchaseAccess.refresh();panel.querySelector('[data-cash-name]').focus();","purchaseAccess.refresh();await sqlCashLoad();")
cash=cash.replace('Aún no hay salidas registradas en esta prueba.','Aún no hay salidas registradas.').replace('Salidas de prueba','Salidas registradas')
s=s[:a]+cash+s[b:]
# Version 1.97 already exports the rubro in the workbook and PDF.

# Contactos in SQL Server (schema 13): the screen loads its records from /api/contacts and every
# save or annulment waits for the server before it is applied, so code/cédula duplicates and
# concurrent edits are refused there. Other writers (Compras XML supplier) sync through persistTrialSnapshot.
replace("if(operation==='modificacion'){records=records.map(item=>item.id===record.id?record:item);}else{records.push(record);}\nclear();persist();showResult(operation==='modificacion'?'Contacto modificado':'Contacto guardado',record.code+' · '+record.name);message.textContent=record.name+' se guardó en esta vista de prueba.';",
 "const sqlProcess=root.querySelector('[data-process]');sqlProcess.disabled=true;message.textContent='Guardando contacto en SQL Server…';\nreturn sqlContactSave({...record,sqlRevision:existing?.sqlRevision||0}).then(saved=>{if(operation==='modificacion'){records=records.map(item=>item.id===saved.id?saved:item);}else{records.push(saved);}\nclear();persist();showResult(operation==='modificacion'?'Contacto modificado':'Contacto guardado',saved.code+' · '+saved.name);message.textContent=saved.name+' se guardó en SQL Server.';}).catch(e=>{message.textContent='';showErrors([e.message]);}).finally(()=>{sqlProcess.disabled=false;});")
replace("root.querySelector('[data-annul-yes]').onclick=()=>{const record=records.find(record=>record.id===selectedId);if(!record){annul.close();return;}record.status='annulled';record.active=false;record.updatedAt=new Date().toISOString();const flag=record.fields.find(field=>field[0]==='activo');if(flag){flag[2]=false;}annul.close();clear();persist();showResult('Contacto anulado',record.code+' · '+record.name);};",
 "root.querySelector('[data-annul-yes]').onclick=async()=>{const current=records.find(record=>record.id===selectedId);if(!current){annul.close();return;}const record=structuredClone(current);record.status='annulled';record.active=false;record.updatedAt=new Date().toISOString();const flag=record.fields.find(field=>field[0]==='activo');if(flag){flag[2]=false;}annul.close();try{const saved=await sqlContactSave(record);records=records.map(item=>item.id===saved.id?saved:item);clear();persist();showResult('Contacto anulado',saved.code+' · '+saved.name);}catch(e){showErrors([e.message]);}};")
# The Compras XML supplier editor checks the records right after the save; wait for the SQL save first.
replace("processButton.onclick=event=>{original.call(processButton,event);const contact=records.find(","processButton.onclick=async event=>{await original.call(processButton,event);const contact=records.find(")
# Compras › Proveedor del XML: the way out is always at hand. "ESC · Cancelar y volver a Compras", the Esc key
# (caught before any other screen's Esc handler, unless a list inside Contactos is open) and "No procesar"
# all close the window without creating the supplier.
replace("cancel.textContent='Cancelar y volver a Compras';","cancel.textContent='ESC · Cancelar y volver a Compras';cancel.setAttribute('aria-keyshortcuts','Escape');")
replace("const processButton=root.querySelector('[data-process]'),original=processButton.onclick;let finished=false;const finish=contact=>{if(finished){return;}finished=true;processButton.onclick=original;",
 "const processButton=root.querySelector('[data-process]'),original=processButton.onclick,noProcess=root.querySelector('[data-clear]'),originalNoProcess=noProcess.onclick;let finished=false;"
 "const escape=event=>{if(event.key!=='Escape'||!editor.open||root.querySelector('dialog[open]'))return;event.preventDefault();event.stopImmediatePropagation();finish(null);};window.addEventListener('keydown',escape,true);"
 "const finish=contact=>{if(finished){return;}finished=true;window.removeEventListener('keydown',escape,true);processButton.onclick=original;noProcess.onclick=originalNoProcess;")
replace("cancel.onclick=()=>finish(null);editor.oncancel=","cancel.onclick=()=>finish(null);noProcess.onclick=()=>finish(null);editor.oncancel=")
replace("restoreState(contactsHost.widgetState);\n})();","""restoreState(contactsHost.widgetState);
const sqlContactSynced=new Map();
async function sqlContactSave(record){
 const r=await fetch('/api/contacts/'+encodeURIComponent(record.id),{method:'PUT',headers:{'Content-Type':'application/json'},body:JSON.stringify(record)});
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se guardó el contacto en SQL Server (HTTP '+r.status+').');
 sqlContactSynced.set(data.record.id,JSON.stringify(data.record));return data.record;
}
// Records changed outside this screen (Compras XML supplier) are sent when the original persists.
window.sqlContactsSync=async()=>{
 for(const record of records){
  if(sqlContactSynced.get(record.id)===JSON.stringify(record))continue;
  try{const saved=await sqlContactSave({...record,sqlRevision:record.sqlRevision||0});records=records.map(item=>item.id===saved.id?saved:item);savedContactState={...captureContactsState()};}
  catch(e){message.textContent='Contacto '+record.code+' no se guardó en SQL: '+e.message;}
 }
};
(async()=>{
 try{
  const r=await fetch('/api/contacts',{cache:'no-store'});const data=await r.json().catch(()=>({}));
  if(!r.ok)throw Error(data.error||'HTTP '+r.status);
  for(const record of data.records)sqlContactSynced.set(record.id,JSON.stringify(record));
  savedContactState={version:1,records:data.records,draft:[],draftAttachments:[],mode:'inclusion',tab:'general'};
  restoreContactsState(savedContactState);
 }catch(e){message.textContent='No se pudieron cargar los contactos desde SQL Server: '+e.message;}
})();
})();""")
# Categorías in SQL Server (schema 14): the directory loads from /api/categories, and saving waits
# for the server, which also renames or reclassifies the products that use the category.
replace("let categoryViewRefresh=()=>{};","""let categoryViewRefresh=()=>{};
// Articles that use each Artículos category ("level|name" -> count), shown and checked by Categorías.
let categoryUsage=new Map(),categoryLoadError='';
async function sqlCategoryLoad(){
 try{
  const r=await fetch('/api/categories',{cache:'no-store'});const data=await r.json().catch(()=>({}));
  if(!r.ok)throw Error(data.error||'HTTP '+r.status);
  categoryUsage=new Map(Object.entries(data.usage||{}));categoryLoadError='';
  categoryDirectory=data.items;refreshCategoryChoices();
 }catch(e){console.warn('Categorías SQL',e);categoryLoadError=e.message;categoryViewRefresh();}
}
async function sqlCategorySave(operation,origin,next){
 const r=await fetch('/api/categories/save',{method:'POST',headers:{'Content-Type':'application/json'},
  body:JSON.stringify({operation,id:(origin||next).id,revision:origin?.revision||0,category:next})});
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se guardó la categoría en SQL Server (HTTP '+r.status+').');
 const values=categoryLevels.map(level=>form.elements['categoria'+level].value);
 categoryDirectory=data.items;refreshCategoryChoices();
 categoryLevels.forEach((level,i)=>{const select=form.elements['categoria'+level];if([...select.options].some(o=>o.value===values[i]))select.value=values[i];});
 return data;
}""")
# Mantenimiento de categorías: the original screen is replaced by scripts/native-categories.js, which lists the
# SQL categories with how many articles use each one and saves through sqlCategorySave.
_a=s.index('function installCatalog(main){');_b=s.index('\nfunction surveySummary(',_a)
s=s[:_a]+(root/'scripts/native-categories.js').read_text(encoding='utf-8')+s[_b:]
replace("""installCatalog(root.querySelector('.categories-view'));
installCategorySearch();""","""installCatalog(root.querySelector('.categories-view'));
installCategorySearch();
sqlCategoryLoad();""")
# Bodegas in SQL Server (schema 15): names and active flags load from /api/warehouses and each
# rename or switch waits for the server before it is shown.
replace("warehouseView.append(warehouseStyle,warehouseScroll);","""warehouseView.append(warehouseStyle,warehouseScroll);
const sqlWarehouseStatus=document.createElement('p');sqlWarehouseStatus.setAttribute('role','status');warehouseView.append(sqlWarehouseStatus);
// Bodegas is the one place that lists inactive warehouses (marked Inactiva) so they can be switched on again;
// every other screen shows only the active ones. Removed warehouses never show.
const sqlShowInactiveWarehouses=true;
// Agregar bodega: the new one takes the next consecutive ID (the server assigns it) and joins every list.
const sqlWarehouseBar=document.createElement('div');sqlWarehouseBar.style.cssText='display:flex;gap:8px 20px;align-items:center;flex-wrap:wrap;margin:8px 0';
const sqlAddWarehouse=document.createElement('button');sqlAddWarehouse.type='button';sqlAddWarehouse.textContent='Agregar bodega';sqlAddWarehouse.dataset.addWarehouse='';
const sqlAddForm=document.createElement('form');sqlAddForm.style.cssText='display:none;gap:8px;align-items:center;flex-wrap:wrap;width:100%';sqlAddForm.dataset.addWarehouseForm='';
sqlAddForm.innerHTML='<strong data-next-code></strong><input name="nombre" maxlength="60" required placeholder="Nombre de la bodega" aria-label="Nombre de la nueva bodega"><button type="submit">Guardar</button><button type="button" data-cancel>Cancelar</button>';
const sqlNextWarehouseCode=()=>'BOG'+String(Math.max(0,...warehouseDirectory.map(w=>Number(String(w.code||'').slice(3))||0))+1).padStart(2,'0');
sqlAddWarehouse.onclick=()=>{sqlAddForm.querySelector('[data-next-code]').textContent='ID '+sqlNextWarehouseCode();sqlAddForm.reset();sqlAddForm.style.display='flex';sqlAddWarehouse.hidden=true;sqlAddForm.elements.nombre.focus();};
sqlAddForm.querySelector('[data-cancel]').onclick=()=>{sqlAddForm.style.display='none';sqlAddWarehouse.hidden=false;};
sqlAddForm.elements.nombre.oninput=e=>e.target.setCustomValidity('');
sqlAddForm.onsubmit=async e=>{
 e.preventDefault();const input=sqlAddForm.elements.nombre,name=input.value.trim(),save=sqlAddForm.querySelector('[type=submit]');
 if(!name||warehouseDirectory.some(w=>!w.deleted&&w.name.localeCompare(name,'es',{sensitivity:'base'})===0)){input.setCustomValidity('Ingrese un nombre único para la bodega.');input.reportValidity();return;}
 save.disabled=true;
 try{
  const r=await fetch('/api/warehouses',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({name})});
  const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'No se agregó la bodega (HTTP '+r.status+').');
  sqlWarehouseApply(data.items);sqlAddForm.style.display='none';sqlAddWarehouse.hidden=false;
  sqlWarehouseStatus.textContent='Bodega '+name+' agregada con el ID '+(data.code||'')+(data.articles!=null?' y existencia 0 para '+Number(data.articles).toLocaleString('es-CR')+' artículos':'')+'. Ya aparece en todo el sistema.';
 }catch(err){input.setCustomValidity(err.message);input.reportValidity();sqlWarehouseStatus.textContent=err.message;}
 finally{save.disabled=false;}
};
sqlWarehouseBar.append(sqlAddWarehouse,sqlAddForm);warehouseScroll.before(sqlWarehouseBar);
// The rule for removing a warehouse, written on the screen (the server enforces it).
const sqlWarehouseRule=document.createElement('p');sqlWarehouseRule.dataset.warehouseRule='';
sqlWarehouseRule.style.cssText='margin:4px 0 10px;padding:8px 10px;border:1px solid var(--line,#d9dee3);border-radius:6px;background:var(--soft,#f6f7f5);font-size:.92em;line-height:1.4';
sqlWarehouseRule.innerHTML='<strong>Eliminar una bodega:</strong> solo se permite si todos los artículos tienen existencia 0 en ella. Si algún artículo tiene existencia mayor o menor que 0, no se puede eliminar. La bodega eliminada no se borra: queda registrada en SQL para el historial, pero ya no se ve en el sistema y su ID no se vuelve a usar. La bodega principal (BOG01) y la bodega de facturación POS no se pueden eliminar.';
sqlWarehouseBar.after(sqlWarehouseRule);
function sqlWarehouseApply(items){
 for(const item of items||[]){let w=warehouseDirectory.find(w=>w.id===item.id);if(!w){w={id:item.id,key:item.key,defaultName:item.defaultName||item.name};warehouseDirectory.push(w);}if(w){w.name=item.name;w.deleted=!!item.deleted;w.active=item.active&&!item.deleted;w.revision=item.revision;w.code=item.code||'';}}
 refreshWarehouseLabels();renderWarehouseDirectory();sqlPosWarehouseShow();
}
async function sqlWarehouseLoad(){
 try{const r=await fetch('/api/warehouses',{cache:'no-store'});const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'HTTP '+r.status);sqlWarehouseApply(data.items);}
 catch(e){sqlWarehouseStatus.textContent='No se pudieron cargar las bodegas desde SQL Server: '+e.message;}
}
async function sqlWarehouseSave(w,change){
 const r=await fetch('/api/warehouses/'+encodeURIComponent(w.id),{method:'PUT',headers:{'Content-Type':'application/json'},body:JSON.stringify({...change,revision:w.revision||0})});
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se guardó la bodega en SQL Server (HTTP '+r.status+').');
 sqlWarehouseStatus.textContent='Bodega guardada en SQL Server.';sqlWarehouseApply(data.items);
}""")
replace("w.name=value;refreshWarehouseLabels();persistTrialSnapshot();renderWarehouseDirectory();",
 "save.disabled=true;sqlWarehouseSave(w,{name:value,active:w.active}).catch(e=>{save.disabled=false;input.setCustomValidity(e.message);input.reportValidity();sqlWarehouseStatus.textContent=e.message;});")
replace("toggle.onclick=()=>{w.active=!w.active;refreshWarehouseLabels();persistTrialSnapshot();renderWarehouseDirectory();};",
 "toggle.onclick=()=>{toggle.disabled=true;const on=!w.active;sqlWarehouseSave(w,{name:w.name,active:on}).then(()=>{sqlWarehouseStatus.textContent='Bodega '+w.name+(on?' activada: ya aparece en todo el sistema.':' desactivada: solo se ve aquí, en Bodegas.');}).catch(e=>{toggle.disabled=false;sqlWarehouseStatus.textContent=e.message;});};")
replace("""warehouseMenu.addEventListener('click',renderWarehouseDirectory);
refreshWarehouseLabels();renderWarehouseDirectory();""","""warehouseMenu.addEventListener('click',()=>{sqlWarehouseStatus.textContent='';renderWarehouseDirectory();});
refreshWarehouseLabels();renderWarehouseDirectory();sqlWarehouseLoad();""")
# Lotes in SQL Server (schema 17): balances and movements come from /api/lots instead of the cloud
# channel; lot entries are the SQL purchase lines that carry a lot.
replace("function requestLotRecords(body){","""async function sqlLotRequest(body){
 const r=await fetch('/api/lots',body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se pudieron consultar o guardar los lotes en SQL Server (HTTP '+r.status+').');
 if(!body)data.purchases=(data.purchases||[]).map(p=>({...p.header,lines:p.lines}));
 return data;
}
function requestLotRecords(body){return sqlLotRequest(body);}
function requestLotRecordsCloud(body){""")
replace(" const rows=()=>purchaseLotRows(demo?demo.purchases:trialPurchases,demo?demo.remote:remote);"," const rows=()=>purchaseLotRows(demo?demo.purchases:(remote.purchases||[]),demo?demo.remote:remote);")
# Productos restringidos in SQL Server (schema 18): restrictions and history from /api/restrictions,
# and the product list from /api/restrictions/products (the screen's own catalog is not in SQL).
replace("function requestProductRestrictions(client,body,before){","""async function sqlRestrictionRequest(client,body,before){
 const url=body?'/api/restrictions':'/api/restrictions?'+new URLSearchParams(before?{client,before}:{client});
 const r=await fetch(url,body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se pudieron consultar o guardar las restricciones en SQL Server (HTTP '+r.status+').');
 return data;
}
let sqlRestrictionCatalog=null;
async function sqlRestrictionLoadCatalog(){
 const r=await fetch('/api/restrictions/products',{cache:'no-store'});const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se pudo cargar el catálogo de artículos (HTTP '+r.status+').');
 sqlRestrictionCatalog=data.items.map(([product,code,name,supplier,manufacturer,c1,c2,c3,c4])=>({product,code,name,supplier,manufacturer,categories:[c1,c2,c3,c4]}));
}
function requestProductRestrictions(client,body,before){return sqlRestrictionRequest(client,body,before);}
function requestProductRestrictionsCloud(client,body,before){""")
replace(" function catalog(){products=allArticleRecords().map(restrictionProduct);"," function catalog(){if(!sqlRestrictionCatalog){status.textContent='Cargando artículos desde SQL Server…';sqlRestrictionLoadCatalog().then(()=>{catalog();render();if(!state)status.textContent=client.value?'':'Seleccione un cliente interno.';},e=>{status.textContent=e.message;});}products=sqlRestrictionCatalog||[];")
replace("if(draft.size&&!confirm('¿Descartar los cambios sin guardar y recargar?'))return;catalog();load();","if(draft.size&&!confirm('¿Descartar los cambios sin guardar y recargar?'))return;sqlRestrictionCatalog=null;catalog();load();")
# Encuestas, Configuración and Encabezado in SQL Server (schema 19): each is one document in
# /api/app-state with a revision. They load when the original would restore its snapshot.
# Encuestas waits for the server; a finished survey that collides with another save is re-applied
# on the newest copy (surveyApply ignores an entry it already has). Configuración is sent when the
# original persists; the Encabezado save waits for the server.
replace("""  try{await persistPurchaseConfirmed();status.textContent='Guardado.';return true;}
  catch(error){surveyState=previous;status.textContent='No se confirmó el guardado. '+error.message;return false;}""",
"""  try{await sqlSurveySave(next,rebase);status.textContent='Guardado en SQL Server.';return true;}
  catch(error){if(!error.sqlReloaded)surveyState=previous;status.textContent='No se confirmó el guardado. '+error.message;return false;}""")
replace("async function save(next,status){\n  if(busy)return false;","async function save(next,status,rebase){\n  if(busy)return false;")
replace("const ok=await save(next,q('[data-survey-message]'));","const ok=await save(next,q('[data-survey-message]'),state=>surveyApply(state,answers,sessionEntry));")
replace("function persistCompanyHeaderConfirmed(){\n","function persistCompanyHeaderConfirmed(){return sqlHeaderSave();\n")
replace("async function restoreTrialState(){return;\n",r"""let sqlSurveyRevision=0,sqlConfigRevision=0,sqlHeaderRevision=0,sqlConfigReady=false,sqlConfigSynced='',sqlConfigBusy=false,sqlConfigAgain=false;
async function sqlAppStateGet(key){
 const r=await fetch('/api/app-state/'+key,{cache:'no-store'});const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'HTTP '+r.status);return data;
}
async function sqlAppStatePut(key,value,revision){
 const r=await fetch('/api/app-state/'+key,{method:'PUT',headers:{'Content-Type':'application/json'},body:JSON.stringify({revision,value})});
 const data=await r.json().catch(()=>({}));
 if(r.status===409){const e=Error(data.error||'Otro usuario guardó un cambio antes.');e.conflict=true;throw e;}
 if(!r.ok)throw Error(data.error||'No se guardó en SQL Server (HTTP '+r.status+').');
 return data.revision;
}
async function sqlSurveySave(next,rebase){
 for(let attempt=0;;attempt++){
  try{sqlSurveyRevision=await sqlAppStatePut('surveys',next,sqlSurveyRevision);surveyState=next;return;}
  catch(e){
   if(!e.conflict)throw e;
   const latest=await sqlAppStateGet('surveys');sqlSurveyRevision=latest.revision;
   const server=latest.value||{questions:[],completed:0};
   const reload=error=>{surveyState=server;error.sqlReloaded=true;setTimeout(()=>refreshSurveys(),0);return error;};
   if(!rebase||attempt>=3)throw reload(Error('Otro usuario cambió las encuestas. Se cargó la versión más reciente; repita el cambio.'));
   try{next=rebase(server);}catch(error){throw reload(error);}
  }
 }
}
function sqlConfigCapture(){
 return {costBasis:costBasis.value,expectedEnabled,roundingEnabled,defaultExpected:defaultExpectedInput.value,missingProductSoundId,posWarehouse:posBillingWarehouse,
  posThemeSettings:{...posThemeSettings},posValentineSettings:{...posValentineSettings},posMothersSettings:{...posMothersSettings},posNewYearSettings:{...posNewYearSettings}};
}
// Same steps as the original restore for these settings.
function sqlConfigApply(settings){
 costBasis.value=['reposicion','promedio'].includes(settings.costBasis)?settings.costBasis:'reposicion';
 expectedEnabled=settings.expectedEnabled===true;
 roundingEnabled=settings.roundingEnabled!==false;
 posBillingWarehouse=typeof settings.posWarehouse==='string'?settings.posWarehouse:'';sqlPosWarehouseShow();
 missingProductSoundId=normalizeMissingProductSound(settings.missingProductSoundId);renderMissingSoundControls();if(!missingProductSoundId)stopMissingProductSound();
 const theme=settings.posThemeSettings;posThemeSettings={enabled:theme?.enabled===true,start:validThemeMonthDay(theme?.start)?theme.start:'12-01',end:validThemeMonthDay(theme?.end)?theme.end:'01-06'};const valentine=settings.posValentineSettings;posValentineSettings={enabled:valentine?.enabled===true,start:validThemeMonthDay(valentine?.start)?valentine.start:'02-01',end:validThemeMonthDay(valentine?.end)?valentine.end:'02-14'};const mothers=settings.posMothersSettings;posMothersSettings={enabled:mothers?.enabled===true,start:validThemeMonthDay(mothers?.start)?mothers.start:'08-01',end:validThemeMonthDay(mothers?.end)?mothers.end:'08-15'};const newyear=settings.posNewYearSettings;posNewYearSettings={enabled:newyear?.enabled===true,start:validThemeMonthDay(newyear?.start)?newyear.start:'12-31',end:validThemeMonthDay(newyear?.end)?newyear.end:'01-02'};applyPosTheme();
 updateRoundingSwitch();
 defaultExpectedInput.value=settings.defaultExpected ?? '';
 expectedSwitch.setAttribute('aria-checked',String(expectedEnabled));
 expectedSwitch.querySelector('.switch-label').textContent=expectedEnabled?'Activado':'Desactivado';
 try{recalculatePrices();}catch(e){console.warn('Precios',e);}
}
window.sqlConfigSync=async()=>{
 if(!sqlConfigReady)return;
 if(sqlConfigBusy){sqlConfigAgain=true;return;}
 sqlConfigBusy=true;
 try{
  do{
   sqlConfigAgain=false;const value=sqlConfigCapture(),text=JSON.stringify(value);if(text===sqlConfigSynced)continue;
   try{sqlConfigRevision=await sqlAppStatePut('configuration',value,sqlConfigRevision);sqlConfigSynced=text;}
   catch(e){
    if(e.conflict){const latest=await sqlAppStateGet('configuration').catch(()=>null);if(latest){sqlConfigRevision=latest.revision;if(latest.value)sqlConfigApply(latest.value);sqlConfigSynced=JSON.stringify(sqlConfigCapture());}}
    alert('Configuración: '+e.message);
   }
  }while(sqlConfigAgain);
 }finally{sqlConfigBusy=false;}
};
async function sqlHeaderSave(){
 try{sqlHeaderRevision=await sqlAppStatePut('companyHeader',JSON.parse(JSON.stringify(companyHeaderState)),sqlHeaderRevision);}
 catch(e){
  if(e.conflict){const latest=await sqlAppStateGet('companyHeader').catch(()=>null);if(latest)sqlHeaderRevision=latest.revision;throw Error('Otro usuario guardó el encabezado antes. Presione Guardar otra vez para reemplazarlo.');}
  throw e;
 }
}
async function sqlAppStateLoad(){
 try{const data=await sqlAppStateGet('surveys');sqlSurveyRevision=data.revision;if(data.value){surveyState=data.value;refreshSurveys();}}
 catch(e){console.warn('Encuestas SQL',e);}
 try{
  const [config,header]=await Promise.all([sqlAppStateGet('configuration'),sqlAppStateGet('companyHeader')]);
  sqlConfigRevision=config.revision;sqlHeaderRevision=header.revision;
  if(config.value)sqlConfigApply(config.value);
  if(header.value){validateCompanyHeader(header.value);companyHeaderState=JSON.parse(JSON.stringify(header.value));refreshCompanyHeaderForm();printDesignService?.refreshHeader?.();}
  sqlConfigSynced=JSON.stringify(sqlConfigCapture());sqlConfigReady=true;
  // These controls did not persist on their own in the original; send them when they change.
  costBasis.addEventListener('change',()=>window.sqlConfigSync());expectedSwitch.addEventListener('click',()=>window.sqlConfigSync());defaultExpectedInput.addEventListener('change',()=>window.sqlConfigSync());
 }catch(e){console.warn('Configuración SQL',e);alert('No se pudo cargar la configuración desde SQL Server: '+e.message);}
}
async function restoreTrialState(){sqlAppStateLoad();sqlPosSalesLoad().catch(e=>{console.warn('Ventas SQL',e);alert(e.message);});return;
""")
# CXC in SQL Server (schema 20): receipts, balances and open invoices come from /api/cxc-receipts
# with the same rules as the original server. The commercial ledger shows the receipts and the
# Notas Comercial Internos from SQL. Services still served by the cloud (mail) answer at once
# instead of waiting 45–70 seconds for a parent window that does not exist here.
replace("const api=(body,query)=>documentServiceRequest('pos365-cxc-receipts',body,query);","const api=(body,query)=>sqlCxcRequest(body,query);")
replace("async function refreshCommercialLedger(){const result=await commercialRequest({ledger:'1'});",
 "async function refreshCommercialLedger(){const result=await fetch('/api/cxc-receipts/ledger',{cache:'no-store'}).then(r=>r.json()).catch(e=>({error:'No se pudieron consultar los movimientos CXC: '+e.message}));")
# Notas Comercial Internos from SQL Server (schema 26): the catalog, notes, history, print designs and
# every save go to /api/commercial-notes; the server answers {error} like the original bridge did. The
# note movements are added to the CXC/CXP ledger above, and exported files download in the browser.
replace("function commercialRequest(query={},body){return new Promise(",
 r"""async function sqlCommercialRequest(query={},body){
 try{
  const params=new URLSearchParams(Object.entries(query).filter(([,v])=>v!==undefined&&v!==null&&v!=='')).toString();
  const r=await fetch('/api/commercial-notes'+(params?'?'+params:''),body===undefined?{cache:'no-store'}:{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
  const data=await r.json().catch(()=>({}));
  if(!r.ok&&!data.error)data.error='Notas comerciales no respondió (HTTP '+r.status+').';
  return data;
 }catch(e){return {error:'No se recibió confirmación de SQL Server. Reintente con los mismos datos. '+e.message};}
}
function commercialRequest(query={},body){if(window.parent===window)return sqlCommercialRequest(query,body);return new Promise(""")
replace("noteRoot.commercialExport=(filename,mime,content)=>window.parent.postMessage({type:'cedi-cash-export',filename,mime,content},'*');",
 "noteRoot.commercialExport=(filename,mime,content)=>{if(window.parent!==window){window.parent.postMessage({type:'cedi-cash-export',filename,mime,content},'*');return;}const bytes=Uint8Array.from(atob(content),c=>c.charCodeAt(0)),url=URL.createObjectURL(new Blob([bytes],{type:mime})),a=document.createElement('a');a.href=url;a.download=filename;document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),60000);};")
replace("{action:'pdf',...descriptor});window.parent.postMessage({type:'cedi-cash-export',filename:result.filename,mime:'application/pdf',content:result.pdf},'*');","{action:'pdf',...descriptor});sqlMailPdf(result);")
# Artículos › Tipo y estado: the type boxes work as one choice (Producto, Servicio, Alquiler, Materia
# prima or Activo fijo). Ticking one clears the others and the ticked one cannot be left empty; they stay
# checkboxes so the saved General fields keep their shape. Producto inactivo stays independent.
replace('<fieldset><legend>Tipo y estado</legend><div class="checks"><label class="check"><input name="tipo"',
 '<fieldset><legend>Tipo y estado</legend><div class="checks" onchange="const t=event.target;if(t.name===\'tipo\'&amp;&amp;t.type===\'checkbox\'){if(!t.checked)t.checked=true;else this.querySelectorAll(\'input[name=tipo]\').forEach(x=>{if(x!==t)x.checked=false;});}"><label class="check"><input name="tipo"')
# "Aplicado en FMG": a switch beside Tipo de Notas. Notes saved with it on are listed in FMG › Servicios.
# (The notes screen is a JS string, so "<" and "É" are written as backslash-u escapes there.)
def js_escaped(t): return t.replace('<',chr(92)+'u003c').replace('É',chr(92)+'u00c9')
replace(js_escaped(r'value=\"debito\" required>N. DÉBITO</label></div></fieldset>'),
 js_escaped(r'value=\"debito\" required>N. DÉBITO</label><label style=\"margin-left:auto;padding:3px 10px;border:1px solid #194632;border-radius:5px;background:#eef6f1;color:#194632;font-weight:700;cursor:pointer\"><input type=\"checkbox\" data-fmg>Aplicado en FMG</label></div></fieldset>'))
replace("other:cents(q('[data-other]').value),state:'Activa'}}","other:cents(q('[data-other]').value),fmg:q('[data-fmg]').checked,state:'Activa'}}")
replace("q('[data-number]').value=r.id;q('[data-state]').value=r.state;}","q('[data-number]').value=r.id;q('[data-state]').value=r.state;q('[data-fmg]').checked=r.fmg===true;}")
replace("q('[data-reason]').selectedIndex=-1;unlink();","q('[data-reason]').selectedIndex=-1;q('[data-fmg]').checked=false;unlink();")
replace("for(const selector of ['date','term','warehouse','rate','reference','reason','comment','subtotal','tax','other'])q('[data-'+selector+']').disabled=!editable;",
 "for(const selector of ['date','term','warehouse','rate','reference','reason','comment','subtotal','tax','other','fmg'])q('[data-'+selector+']').disabled=!editable;")
replace("function documentServiceRequest(service,body,query={}){\n",r"""async function sqlCxcRequest(body,query={}){
 const params=new URLSearchParams(query).toString();
 const r=await fetch('/api/cxc-receipts'+(params?'?'+params:''),body===undefined?{cache:'no-store'}:{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)});
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Object.assign(Error(data.error||'CXC no respondió (HTTP '+r.status+').'),{httpStatus:r.status});
 return data;
}
async function sqlDocumentMailRequest(body,query={}){
 let r;try{r=await fetch('/api/document-mail'+(query&&query.history?'?history=1':''),body?{method:'POST',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});}catch{throw Error('No se recibió confirmación. Consulte el estado o reintente sin volver a procesar el documento.');}
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Object.assign(Error(data.error||'El envío por Gmail no respondió (HTTP '+r.status+').'),{httpStatus:r.status});
 return data;
}
function sqlMailPdf(result){
 if(window.parent!==window){window.parent.postMessage({type:'cedi-cash-export',filename:result.filename,mime:'application/pdf',content:result.pdf},'*');return;}
 const bytes=Uint8Array.from(atob(result.pdf),c=>c.charCodeAt(0)),url=URL.createObjectURL(new Blob([bytes],{type:'application/pdf'})),a=document.createElement('a');
 a.href=url;a.download=result.filename;document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),60000);
}
async function sqlWhatsappRequest(body,query={}){
 const params=new URLSearchParams();for(const [key,value]of Object.entries(query||{}))if(['view','id','state','q','cursor'].includes(key)&&typeof value==='string'&&value.length<=250)params.set(key,value);
 let r;try{r=await fetch('/api/whatsapp?'+params.toString(),body?{method:'POST',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});}catch{throw Error('Sin conexión con el servicio de documentos. La cola confirmada se conserva.');}
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Object.assign(Error(data.error||'WhatsApp no respondió (HTTP '+r.status+').'),{httpStatus:r.status});
 return data;
}
function documentServiceRequest(service,body,query={}){
 if(window.parent===window&&service==='pos365-whatsapp')return sqlWhatsappRequest(body,query);
 if(window.parent===window&&service==='pos365-document-mail')return sqlDocumentMailRequest(body,query);
 if(window.parent===window)return Promise.reject(Object.assign(Error('Función pendiente de migración a SQL Server.'),{httpStatus:501}));
""")
# Envío por WhatsApp · a quién se envía cada tipo (schema 52): two groups of administración mobiles written once
# (Compras y proveedores, Control de salidas) and, in each type card, "Enviar a": the client in Contactos or a group.
replace("for(const [kind,label]of Object.entries(whatsappKinds)){const el=document.createElement('label');el.className='wa-switch';const input=document.createElement('input');input.type='checkbox';input.dataset.waKind=kind;el.append(input,document.createTextNode(label));q('[data-wa-types]').append(el);}",
 r'''{const groups=document.createElement('div');groups.className='wa-groups';groups.innerHTML='<h4>Grupos de celulares de administración</h4><p class="wa-muted">Escriba los celulares de cada grupo separados con punto y coma (por ejemplo 8888-8888; 8777-7777). Cada tipo de documento elige abajo si va al cliente o a uno de estos grupos.</p>';
 for(const [group,label] of [['purchases','Grupo Compras y proveedores'],['cash-out','Grupo Control de salidas']]){const l=document.createElement('label');l.textContent=label;const i=document.createElement('input');i.dataset.waGroup=group;i.placeholder='8888-8888; 8777-7777';i.maxLength=500;i.autocomplete='off';l.append(i);groups.append(l);}
 q('[data-wa-types]').before(groups);}
 for(const [kind,label]of Object.entries(whatsappKinds)){const card=document.createElement('div');card.className='wa-type';const el=document.createElement('label');el.className='wa-switch';const input=document.createElement('input');input.type='checkbox';input.dataset.waKind=kind;el.append(input,document.createTextNode(label));
 const toLabel=document.createElement('label');toLabel.textContent='Enviar a';const to=document.createElement('select');to.dataset.waTo=kind;for(const [v,t] of [['contact','Cliente (celular en Contactos)'],['purchases','Grupo Compras y proveedores'],['cash-out','Grupo Control de salidas']])to.add(new Option(t,v));toLabel.append(to);
 card.append(el,toLabel);q('[data-wa-types]').append(card);}
 {const st=document.createElement('style');st.textContent='.whatsapp-view .wa-groups{display:grid;grid-template-columns:repeat(2,minmax(0,1fr));gap:10px;margin:16px 0 0;padding:12px;border:1px solid var(--wa-line);border-radius:7px}.whatsapp-view .wa-groups h4,.whatsapp-view .wa-groups p{grid-column:1/-1;margin:0}.whatsapp-view .wa-groups input{width:100%;max-width:none;box-sizing:border-box}.whatsapp-view .wa-types .wa-type{display:grid;gap:8px;align-content:start;padding:12px;border:1px solid var(--wa-line);border-radius:7px;background:var(--wa-soft);min-width:0}.whatsapp-view .wa-types .wa-type label{padding:0;border:0;background:none}.whatsapp-view .wa-types .wa-type select{width:100%;max-width:none;box-sizing:border-box}@media(max-width:640px){.whatsapp-view .wa-groups{grid-template-columns:1fr}}';main.append(st);}
 main.addEventListener('input',event=>{if(event.target.matches('[data-wa-group]'))dirty=true;});''')
replace("main.querySelectorAll('[data-wa-kind]').forEach(input=>{if(!dirty)input.checked=!!c.types[input.dataset.waKind];input.disabled=!c.mayConfigure;});",
 "main.querySelectorAll('[data-wa-kind]').forEach(input=>{if(!dirty)input.checked=!!c.types[input.dataset.waKind];input.disabled=!c.mayConfigure;});main.querySelectorAll('[data-wa-to]').forEach(to=>{if(!dirty&&c.recipients?.kinds?.[to.dataset.waTo])to.value=c.recipients.kinds[to.dataset.waTo];to.disabled=!c.mayConfigure;});main.querySelectorAll('[data-wa-group]').forEach(input=>{if(!dirty)input.value=c.recipients?.groups?.[input.dataset.waGroup]||'';input.disabled=!c.mayConfigure;});")
replace("await request({action:'settings',version:config.version,enabled:q('[data-wa-enabled]').checked,paused:config.paused,types,...extra});",
 "const recipients={groups:Object.fromEntries([...main.querySelectorAll('[data-wa-group]')].map(i=>[i.dataset.waGroup,i.value])),kinds:Object.fromEntries([...main.querySelectorAll('[data-wa-to]')].map(s=>[s.dataset.waTo,s.value]))};await request({action:'settings',version:config.version,enabled:q('[data-wa-enabled]').checked,paused:config.paused,types,recipients,...extra});")
# Pausar / Reanudar cola keeps the saved recipients (undefined is left out of the request).
replace("saveConfig({paused:!config.paused,types:config.types,enabled:config.enabled})","saveConfig({paused:!config.paused,types:config.types,enabled:config.enabled,recipients:undefined})")
replace("event.target.matches('[data-wa-kind],[data-wa-enabled],[data-wa-device]')","event.target.matches('[data-wa-kind],[data-wa-enabled],[data-wa-device],[data-wa-to],[data-wa-group]')")
replace("Cada documento toma el celular de su cliente o proveedor; no modifica sus montos ni movimientos.","Los documentos de clientes van al celular del cliente en Contactos; los de compras, proveedores y salidas van a los grupos de administraci\u00f3n. No modifica montos ni movimientos.")
# Guardar activación: the result also shows next to the button (the notice at the top is out of sight at the bottom of the list).
replace("q('[data-wa-save-types]').onclick=()=>run(()=>saveConfig());",
 r'''q('[data-wa-save-types]').onclick=()=>run(async()=>{const button=q('[data-wa-save-types]');let note=q('[data-wa-save-note]');if(!note){note=document.createElement('p');note.dataset.waSaveNote='';note.setAttribute('role','status');note.style.cssText='margin:8px 0 0;font-weight:600';button.after(note);}
 note.style.color='';note.textContent='Guardando…';
 try{await saveConfig();note.style.color='var(--wa-ok,#1f6f43)';note.textContent='✓ Configuración guardada ('+new Date().toLocaleTimeString('es-CR',{hour:'2-digit',minute:'2-digit'})+').';}
 catch(error){note.style.color='#b42318';note.textContent=error.message||'No se pudo guardar.';throw error;}});''')
# CXP in SQL Server (schema 21): the credit purchases are the invoices, payments are real records
# (no 20-payment demo limit) and the server writes the linked Control de salidas entry and the
# purchase balance in the same transaction, replacing the original's snapshot and syncCxpCashOut.
replace("function installCxpModule(){\n",r"""let sqlCxpData={invoices:[],providers:[],payments:[]};
async function sqlCxpLoad(){
 const r=await fetch('/api/cxp-payments',{cache:'no-store'});const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||(r.status===403?'Solo un administrador puede usar CXP.':'No se pudieron consultar los saldos CXP (HTTP '+r.status+').'));
 sqlCxpData=data;
}
function installCxpModule(){
""")
replace("const invoices=trialPurchases.filter(p=>p.status!=='annulled'&&p.credit && p.credit!=='Contado').map(p=>({id:p.id,supplier:p.supplier.id,warehouse:p.warehouse,account:(isPurchaseReturn(p)?p.sequence+' · ':'')+p.invoice,date:p.invoiceDate,due:'—',original:p.totalCents/100,balance:p.totalCents/100}));",
 "const invoices=sqlCxpData.invoices;")
replace("const cxpProviders=Array.from(new Map(trialPurchases.filter(p=>p.status!=='annulled'&&p.credit && p.credit!=='Contado').map(p=>[p.supplier.id,p.supplier.name])).entries());",
 "const cxpProviders=sqlCxpData.providers.map(p=>[p.id,p.name]);")
replace("""async function persistPayment(record){
 const cashBefore=structuredClone(cashOutEntries),contactsBefore=structuredClone(cashOutContacts),stateBefore=structuredClone(savedCxpState);
 try{syncCxpCashOut(record);savedCxpState={supplier:'',selected:{},payments:structuredClone(payments),document:'',date:cashOutToday(),comment:'',cash:'0,00'};await persistPurchaseConfirmed(undefined,undefined,undefined,undefined,[{kind:'cxp-payment',id:record.id}]);}
 catch(error){cashOutEntries=cashBefore;cashOutContacts=contactsBefore;savedCxpState=stateBefore;throw error;}
}""","""async function persistPayment(record){
 const known=sqlCxpData.payments.find(p=>p.id===record.id),action=record.status==='annulled'?'annul':known?'modify':'include';
 const r=await fetch('/api/cxp-payments',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({action,id:known?.id||null,revision:known?.revision||0,supplier:record.supplier,document:record.document,date:record.date,comment:record.comment,cash:Math.round(record.cash*100),allocations:Object.entries(record.allocations).map(([invoice,amount])=>({invoice,amount:Math.round(amount*100)}))})});
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se confirmó el abono en SQL Server (HTTP '+r.status+').');
 sqlCxpData.payments=data.payments;Object.assign(record,data.payments.find(p=>p.id===data.id));payments=structuredClone(data.payments);
}""")
replace("if(!existing&&payments.length>=20){throw new Error('Esta demostración admite hasta 20 abonos de prueba.');}","")
replace("restore(cxpHost?.widgetState);renderMain();renderPayments();","payments=structuredClone(sqlCxpData.payments);renderMain();renderPayments();")
replace("main.textContent='Cargando saldos CXP…';try{await refreshCommercialLedger();render();","main.textContent='Cargando saldos CXP…';try{await refreshCommercialLedger();await sqlCxpLoad();render();")
# FMG in SQL Server (schema 22): the product list lives in POS365_FmgProduct, the picker searches
# the SQL catalog and the report sums the SQL purchases of those products (/api/fmg). The original
# header, picker dialog and removal dialog are kept; only the data paths are replaced.
fmg_a=s.index('function installFmgProducts(main){')
fmg_end=' refreshFmgProducts=refresh;refresh();\n}'
fmg_b=s.index(fmg_end,fmg_a)+len(fmg_end)
fmg_old=s[fmg_a:fmg_b]
fmg_head=fmg_old[:fmg_old.index(" let applied=")]
fmg_p0=fmg_old.index(" const picker=document.createElement('dialog');")
fmg_picker=fmg_old[fmg_p0:fmg_old.index("let selected=new Set(),page=0;\n",fmg_p0)]
fmg_r0=fmg_old.index(" const remove=document.createElement('dialog');")
fmg_remove=fmg_old[fmg_r0:fmg_old.index("q('[data-fmg-delete]').onclick=",fmg_r0)]
s=s[:fmg_a]+fmg_head+r"""let applied={from:q('[data-fmg-from]').value,to:today,query:''},busy=false,marked=new Set(),list=[];
 const api=async(path,body)=>{const r=await fetch('/api/fmg/'+path,body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'FMG no respondió (HTTP '+r.status+').');return data;};
 function updateListDelete(){q('[data-fmg-delete]').disabled=busy||!marked.size;}
 function paintList(){const body=q('[data-fmg-list]');body.replaceChildren();for(const product of list){const tr=body.insertRow(),td=tr.insertCell(),check=document.createElement('input');check.type='checkbox';check.checked=marked.has(product.id);check.disabled=busy;check.setAttribute('aria-label','Marcar '+product.name);check.onchange=()=>{check.checked?marked.add(product.id):marked.delete(product.id);updateListDelete();};td.append(check);for(const value of [product.code,product.supplierCode||'—',product.name])tr.insertCell().textContent=value;}if(!body.children.length){const td=body.insertRow().insertCell();td.colSpan=4;td.textContent='No hay códigos incluidos en FMG.';}updateListDelete();}
 function paint(result){paintList();const body=q('[data-fmg-report]');body.replaceChildren();for(const item of result.rows){const tr=body.insertRow();for(const value of [item.supplierCode||'Sin código proveedor',item.name,Number(item.quantity).toLocaleString('es-CR',{maximumFractionDigits:6}),formatPosProductMoney(item.totalCents/100,'Colón'),item.invoice,item.supplier])tr.insertCell().textContent=value;}
  if(!result.rows.length){const td=body.insertRow().insertCell();td.colSpan=6;td.textContent=list.length?'No hay compras de estos productos en el período consultado.':'Usá Incluir para seleccionar productos.';}
  q('[data-fmg-total]').textContent='Total compra con IVA: '+formatPosProductMoney(result.totalCents/100,'Colón');status.textContent=list.length+' productos incluidos · '+result.rows.length+' registros por producto y factura.';
 }
 const report=(from,to,query)=>api('report?'+new URLSearchParams({from,to,q:query}));
 async function refresh(){try{list=(await api('products')).items;paint(await report(applied.from,applied.to,applied.query));}catch(error){paintList();status.textContent=error.message;}}
 q('form').onsubmit=async e=>{e.preventDefault();const from=q('[data-fmg-from]').value,to=q('[data-fmg-to]').value,query=q('[data-fmg-query]').value;try{const result=await report(from,to,query);applied={from,to,query};paint(result);}catch(error){status.textContent=error.message;}};
"""+fmg_picker+r"""let selected=new Set(),page=0,pickerSeq=0,pickerData=null,pickerTimer;
 function pickerButtons(){const pages=pickerData?.pages||1;picker.querySelector('[data-count]').textContent=pickerData?pickerData.total+' productos · Página '+(page+1)+' de '+pages:'Buscando en SQL Server…';picker.querySelector('[data-prev]').disabled=busy||page===0;picker.querySelector('[data-next]').disabled=busy||page+1>=pages;picker.querySelector('[data-close]').disabled=busy;picker.querySelector('[data-select]').disabled=busy||!selected.size;picker.querySelector('[data-select]').textContent='Seleccionar'+(selected.size?' ('+selected.size+')':'');}
 function paintPicker(){const body=picker.querySelector('tbody');body.replaceChildren();const included=new Set(list.map(p=>p.id));for(const p of pickerData?.items||[]){const tr=body.insertRow(),td=tr.insertCell(),check=document.createElement('input');check.type='checkbox';check.checked=included.has(p.id)||selected.has(p.id);check.disabled=busy||included.has(p.id);check.setAttribute('aria-label','Marcar '+p.name);check.onchange=()=>{check.checked?selected.add(p.id):selected.delete(p.id);pickerButtons();};td.append(check);for(const value of [p.code,p.supplierCode||'—',p.name])tr.insertCell().textContent=value;}pickerButtons();}
 async function renderPicker(){const seq=++pickerSeq;try{const data=await api('catalog?'+new URLSearchParams({code:picker.querySelector('[data-code]').value,name:picker.querySelector('[data-name]').value,page}));if(seq!==pickerSeq)return;pickerData=data;page=data.page;paintPicker();}catch(error){if(seq===pickerSeq)picker.querySelector('[data-count]').textContent=error.message;}}
 q('[data-fmg-include]').onclick=()=>{selected.clear();page=0;pickerData=null;picker.querySelector('[data-code]').value='';picker.querySelector('[data-name]').value='';paintPicker();renderPicker();picker.showModal();picker.querySelector('[data-code]').focus();};
 for(const input of picker.querySelectorAll('input[type=search]')){input.oninput=()=>{page=0;clearTimeout(pickerTimer);pickerTimer=setTimeout(renderPicker,250);};input.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();page=0;clearTimeout(pickerTimer);renderPicker();}};}
 picker.querySelector('[data-prev]').onclick=()=>{page--;renderPicker();};picker.querySelector('[data-next]').onclick=()=>{page++;renderPicker();};picker.querySelector('[data-close]').onclick=()=>{if(!busy)picker.close();};picker.oncancel=e=>{if(busy)e.preventDefault();};
 async function saveList(change,onSaved){busy=true;panel.querySelectorAll('input,button').forEach(el=>el.disabled=true);pickerButtons();try{list=(await api('products',change)).items;marked.clear();onSaved();try{paint(await report(applied.from,applied.to,applied.query));}catch(error){status.textContent='Lista guardada. '+error.message;}}catch(error){status.textContent='No se confirmó el guardado de FMG: '+error.message;}finally{busy=false;panel.querySelectorAll('input,button').forEach(el=>el.disabled=false);paintList();paintPicker();}}
 picker.querySelector('[data-select]').onclick=async()=>{if(busy)return;const included=new Set(list.map(p=>p.id)),additions=[...selected].filter(id=>!included.has(id));if(additions.length)await saveList({add:additions},()=>picker.close());};
"""+fmg_remove+r"""q('[data-fmg-delete]').onclick=()=>{if(!busy&&marked.size)remove.showModal();};remove.querySelector('[data-no]').onclick=()=>{if(!busy)remove.close();};remove.oncancel=e=>{if(busy)e.preventDefault();};remove.querySelector('[data-yes]').onclick=async()=>{if(busy||!marked.size)return;remove.querySelectorAll('button').forEach(b=>b.disabled=true);await saveList({remove:[...marked]},()=>remove.close());remove.querySelectorAll('button').forEach(b=>b.disabled=false);};
 // Pestaña Servicios: movements of articles marked Servicio (compras, devoluciones, facturación interna)
 // and the Notas Comercial Internos saved with "Aplicado en FMG" (/api/fmg/services).
 const tabs=document.createElement('div');tabs.className='fmg-tabs';tabs.setAttribute('role','tablist');tabs.innerHTML='<button type="button" role="tab" data-fmg-tab="compras" aria-selected="true">Compras FMG</button><button type="button" role="tab" data-fmg-tab="servicios" aria-selected="false">Servicios</button>';main.insertBefore(tabs,panel);
 const svc=document.createElement('section');svc.className='fmg-products fmg-services';svc.hidden=true;svc.innerHTML='<h3>Servicios en FMG</h3><form class="fmg-controls"><label>Desde<input type="date" data-svc-from></label><label>Hasta<input type="date" data-svc-to></label><label>Buscar<input type="search" data-svc-query placeholder="Código, nombre, referencia o contacto"></label><button type="submit" class="primary">Buscar</button></form><p data-svc-status role="status"></p><div class="fmg-table-wrap"><table><thead><tr><th>Fecha</th><th>Código</th><th>Nombre</th><th>Movimiento</th><th>Referencia</th><th>Contacto</th><th>Monto</th></tr></thead><tbody data-svc-report></tbody></table></div><p data-svc-total class="fmg-svc-total"></p>';main.append(svc);
 const svcStyle=document.createElement('style');svcStyle.textContent='#articulos-cedi .fmg-tabs{display:flex;gap:6px;margin:0 0 12px}#articulos-cedi .fmg-tabs button{padding:7px 16px;border:1px solid #194632;border-radius:6px;background:#fff;color:#194632;font-weight:700;cursor:pointer}#articulos-cedi .fmg-tabs button[aria-selected=true]{background:#194632;color:#fff}#articulos-cedi .fmg-services.fmg-products .fmg-table-wrap td{text-align:left}#articulos-cedi .fmg-services.fmg-products .fmg-table-wrap td.amount{text-align:right;font-variant-numeric:tabular-nums;white-space:nowrap}#articulos-cedi .fmg-services.fmg-products .fmg-table-wrap td.negative,#articulos-cedi .fmg-svc-total .negative{color:#c62828}#articulos-cedi .fmg-svc-total{font-weight:700;text-align:right}';root.append(svcStyle);
 const sq=s=>svc.querySelector(s),svcStatus=sq('[data-svc-status]');sq('[data-svc-from]').value=today.slice(0,8)+'01';sq('[data-svc-to]').value=today;let svcLoaded=false;
 const svcMoney=(cents,currency)=>formatPosProductMoney(cents/100,currency==='USD'?'Dólar':'Colón');
 async function loadServices(){const from=sq('[data-svc-from]').value,to=sq('[data-svc-to]').value,query=sq('[data-svc-query]').value;svcStatus.textContent='Consultando servicios…';
  try{const result=await api('services?'+new URLSearchParams({from,to,q:query}));svcLoaded=true;const body=sq('[data-svc-report]');body.replaceChildren();
   for(const row of result.rows){const tr=body.insertRow();for(const value of [row.date.split('-').reverse().join('/'),row.code||'—',row.name,row.movement,row.reference,row.contact])tr.insertCell().textContent=value;const td=tr.insertCell();td.className='amount'+(row.amountCents<0?' negative':'');td.textContent=svcMoney(row.amountCents,row.currency);}
   if(!result.rows.length){const td=body.insertRow().insertCell();td.colSpan=7;td.textContent='No hay movimientos de servicios en el período consultado.';}
   const total=sq('[data-svc-total]');total.replaceChildren('Total: ');(result.totals.length?result.totals:[{currency:'CRC',cents:0}]).forEach((t,i)=>{const span=document.createElement('span');span.textContent=(i?' · ':'')+svcMoney(t.cents,t.currency);if(t.cents<0)span.className='negative';total.append(span);});
   svcStatus.textContent=result.rows.length+' movimientos.';
  }catch(error){svcStatus.textContent=error.message;}}
 sq('form').onsubmit=e=>{e.preventDefault();loadServices();};
 tabs.onclick=e=>{const button=e.target.closest('[data-fmg-tab]');if(!button)return;const services=button.dataset.fmgTab==='servicios';tabs.querySelectorAll('[data-fmg-tab]').forEach(b=>b.setAttribute('aria-selected',String(b===button)));panel.hidden=services;svc.hidden=!services;if(services&&!svcLoaded)loadServices();};
 refreshFmgProducts=refresh;refresh();
}"""+s[fmg_b:]
# Dashboard POS from SQL Server: the inventory tab reads every SQL product (/api/dashboard/inventory)
# rebuilt with the fields the original reads, instead of the empty trial catalog. The sales tabs asked
# the cloud for sales; they get the SQL products and the SQL POS sales (schema 27).
replace("function inventoryStock(product,warehouse=''){",r"""let sqlDashboardData=null,sqlDashboardAt=0,sqlDashboardBusy=null;
// The catalog is read once and kept for two minutes, so moving between the dashboard tabs (and the sales
// tabs, which need it too) does not download it again; Actualizar forces a fresh copy. Two tabs asking at
// the same time share one request.
function sqlDashboardLoad(force){
 if(!force&&sqlDashboardData&&Date.now()-sqlDashboardAt<120000)return Promise.resolve();
 if(sqlDashboardBusy)return sqlDashboardBusy;
 sqlDashboardBusy=sqlDashboardFetch().finally(()=>{sqlDashboardBusy=null;});
 return sqlDashboardBusy;
}
async function sqlDashboardFetch(){
 const r=await fetch('/api/dashboard/inventory',{cache:'no-store'});const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se pudo consultar el inventario en SQL Server (HTTP '+r.status+').');
 sqlDashboardAt=Date.now();
 sqlDashboardData=data.products.map(([id,code,barcode,name,cabys,includesVAT,price,currency,general,costs,prices,codes,stock])=>({id,code,barcode,name,cabys,includesVAT,price:typeof price==='number'?price:null,currency,codes:[...new Set([code,barcode,...codes].filter(Boolean))],details:{general,costs,prices},...(stock?{stockByWarehouse:stock}:{})}));
}
function sqlDashboardProducts(){return sqlDashboardData||[];}
function sqlSalesAnalysis(port){Promise.all([sqlDashboardLoad(),sqlPosSalesLoad()]).then(([,sales])=>port.postMessage({ok:true,data:{sales,products:sqlDashboardProducts(),purchases:[],suppliers:[]}}),e=>port.postMessage({ok:false,data:{error:e.message}}));}
function inventoryStock(product,warehouse=''){""")
replace("function refreshOptions(){const products=allArticleRecords();","function refreshOptions(){const products=sqlDashboardProducts();")
replace("const stocks=allArticleRecords().map(p=>inventoryStock(","const stocks=sqlDashboardProducts().map(p=>inventoryStock(")
replace("rows=[];if(!invalid)for(const product of allArticleRecords()){","rows=[];if(!invalid)for(const product of sqlDashboardProducts()){")
replace("main.hidden=false;item.classList.add('selected');item.setAttribute('aria-current','page');refreshInventoryDashboard();};",
 "main.hidden=false;item.classList.add('selected');item.setAttribute('aria-current','page');refreshInventoryDashboard();main.querySelector('[data-inv-status]').textContent='Cargando inventario desde SQL Server…';sqlDashboardLoad().then(()=>refreshInventoryDashboard(),e=>{main.querySelector('[data-inv-status]').textContent=e.message;});};")
# Dashboard POS · % Gan. is worked out from today's Precio 1 and cost (as Compras shows it); the stored list 0
# margin can be left over from an older cost, so it is only used when the live one cannot be computed.
replace("function margin(product,cost){const stored=product.details?.prices?.find(row=>row[0]==='lista0_ganancia')?.[1];if(stored!==undefined&&stored!==''&&Number.isFinite(Number(stored)))return Number(stored);if(cost===null||cost<=0||typeof product.price!=='number'||product.currency!=='Colón')return null;const tax=cabysCatalog?.get(product.cabys)?.[2];if(typeof tax!=='number'&&tax!=='Exento')return null;",
 "function margin(product,cost){const stored=product.details?.prices?.find(row=>row[0]==='lista0_ganancia')?.[1],kept=stored!==undefined&&stored!==''&&Number.isFinite(Number(stored))?Number(stored):null;if(cost===null||cost<=0||typeof product.price!=='number'||product.currency!=='Colón')return kept;const tax=cabysCatalog?.get(product.cabys)?.[2];if(typeof tax!=='number'&&tax!=='Exento')return kept;")
# Dashboard POS · Resumen tab (scripts/native-dashboard-summary.js): sales, purchases and inventory at a glance.
replace("function installInventoryDashboard(){",(root/'scripts/native-dashboard-summary.js').read_text(encoding='utf-8')+"\nfunction installInventoryDashboard(){")
replace(" installWeeklySales(main,tabs);\n"," installWeeklySales(main,tabs);\n installDashboardSummary(main,tabs,panel);\n")
# Inicio · shortcuts to Compras and Cargas XML next to Artículos (admin only, like their menu items). The
# menu item is looked up again on click, in case it is added after the home screen.
replace("['Artículos','package','Artículos'],","['Artículos','package','Artículos'],['Compras','shopping-cart','Compras'],['Cargas XML','file-code','Cargas XML'],")
replace("if(target){button.onclick=()=>target.click();}else{","if(target||['Compras','Cargas XML'].includes(targetName)){button.onclick=()=>(target||Array.from(menu.querySelectorAll('button.menu-item')).find(b=>b.textContent.trim()===targetName))?.click();}else{")
# Inicio · each shortcut shows the same icon as its module in the menu (the menu's own list decides).
replace("'Análisis perecederos':'leaf'};","'Análisis perecederos':'leaf'};for(const tile of document.querySelectorAll('[data-home-target]')){const icon=icons[tile.dataset.homeTarget],old=tile.querySelector('[data-lucide],svg');if(icon&&old){const i=document.createElement('i');i.dataset.lucide=icon;i.setAttribute('aria-hidden','true');old.replaceWith(i);}}")
# Dashboard POS · Análisis de ventas (scripts/native-sales-analysis.js): Tipo de facturación (POS, interna o
# ambas), filters from the whole catalog, profit and comparison, and Sugerir compras with stock, trend,
# delivery days and safety stock. It replaces the original tab.
_a=s.index("function installSalesAnalysis(main,tabs,inventoryPanel){");_b=s.index("\nfunction depositDistributionColumns(",_a)
s=s[:_a]+(root/'scripts/native-sales-analysis.js').read_text(encoding='utf-8').rstrip()+s[_b:]
replace("['Origen','Facturación POS']","['Origen',report.originLabel||'Facturación POS']")
replace("' | Facturación POS | CRC'","' | '+(report.originLabel||'Facturación POS')+' | CRC'")
replace("'Sin descontar existencias. Recepciones de Compras como referencia; no crea órdenes.'","(report.note||'Sin descontar existencias. Recepciones de Compras como referencia; no crea órdenes.')")
# Compras on a phone (scripts/native-purchases-phone.css): the screen scrolls and the fields, choices, lines
# and totals fit a narrow screen.
_head=s.index('</head>')
# The screen adds its own styles to <head> while it starts, so once loaded this one moves to <body> to stay last.
s=s[:_head]+'<style id="pos365-phone-purchases">'+(root/'scripts/native-purchases-phone.css').read_text(encoding='utf-8')+'</style><script>addEventListener("DOMContentLoaded",()=>document.body.append(document.getElementById("pos365-phone-purchases")));</script>'+s[_head:]
# Usuarios y permisos · Bitácora (schema 55, scripts/native-audit-log.js): a fourth tab with the audit log of
# /api/audit (entering, wrong claves, locks, changes of users, profiles, permissions and boxes), filters and Excel.
_head=s.index('</head>')
s=s[:_head]+'<script>'+(root/'scripts/native-audit-log.js').read_text(encoding='utf-8').rstrip()+'</script>'+s[_head:]
replace("installEmptyModule('Usuarios y permisos','users-permissions-view',['Usuarios','Permisos','Cajeros'])","installEmptyModule('Usuarios y permisos','users-permissions-view',['Usuarios','Permisos','Cajeros','Bitácora'])")
replace("if(className==='users-permissions-view')installUserDirectory(entries[0].panel);","if(className==='users-permissions-view'){installUserDirectory(entries[0].panel);window.sqlAuditLogInstall?.(entries[3].panel);}")
replace("async function buildCediWorkbook(sheets,options={}){","window.buildCediWorkbook=buildCediWorkbook;async function buildCediWorkbook(sheets,options={}){")
replace("const select=index=>{if(index===2&&refreshCashiers)refreshCashiers();","const select=index=>{if(index===3&&className==='users-permissions-view')window.sqlAuditLogRefresh?.();if(index===2&&refreshCashiers)refreshCashiers();")
# Facturación interna on a phone or handheld (scripts/native-internal-phone.css/.js): fields to bill first, each
# line as a card, a bar with Total, Buscar artículo and Cobrar; the style also moves to <body> to stay last.
s=s[:_head]+'<style id="pos365-phone-internal">'+(root/'scripts/native-internal-phone.css').read_text(encoding='utf-8')+'</style><script>addEventListener("DOMContentLoaded",()=>document.body.append(document.getElementById("pos365-phone-internal")));</script><script>'+(root/'scripts/native-internal-phone.js').read_text(encoding='utf-8').rstrip()+'</script>'+s[_head:]
# Compras · Seleccione un archivo (schema 54, scripts/native-purchase-attachments.js): several files are kept with
# the document, images also go into the report PDF (one page each), Modificación keeps or takes them off and
# Consulta downloads them.
s=s[:_head]+'<script>'+(root/'scripts/native-purchase-attachments.js').read_text(encoding='utf-8').rstrip()+'</script>'+s[_head:]
replace('<input name="compraAdjunto" type="file">','<input name="compraAdjunto" type="file" multiple>')
replace("function discardPurchaseDraft(persist=true){","function discardPurchaseDraft(persist=true){window.sqlPurchaseAttachmentsReset?.();")
replace(" purchasesMain.querySelector('[data-purchase-status]').textContent='Modificando compra '+record.sequence"," window.sqlPurchaseAttachmentsLoad?.(record);\n purchasesMain.querySelector('[data-purchase-status]').textContent='Modificando compra '+record.sequence")
replace("modes[0].onchange=returnToInclusion;modes[1].onclick=()=>openSelector('consult');","modes[0].onchange=returnToInclusion;modes[1].onclick=()=>openSelector('consult');window.sqlPurchaseAttachmentsView?.(view,record);if(!excluding){const resend=view.querySelector('[data-purchase-process]');resend.disabled=false;resend.textContent='Reenviar al correo';resend.onclick=()=>purchasesMain.dispatchEvent(new CustomEvent('purchase-request-resend',{detail:{record,view}}));if(!view.querySelector('[data-doc-print-group]'))documentPrintControls(resend,()=>({descriptor:{kind:'purchase',id:record.id},title:record.sequence+' · '+(record.supplier?.name||'')}));}")
# Consulta · Reenviar (in place of Procesar): the same window as after Procesar (moved into the visible Consulta
# copy while open, since the Compras screen is hidden), with the document's PDF, XML and
# the mail panel; nothing is sent until Enviar / Reenviar is pressed there.
replace("main.addEventListener('purchase-request-annul',event=>{","main.addEventListener('purchase-request-resend',event=>{const record=trialPurchases.find(p=>p.id===event.detail.record.id)||event.detail.record;if(event.detail.view?.isConnected){event.detail.view.append(dialog);dialog.addEventListener('close',()=>main.append(dialog),{once:true});}cashPurchaseSucceeded=false;dialog.querySelector('[data-result-close]').textContent='Regresar';show((isPurchaseReturn(record)?'Devolución ':'Compra ')+record.sequence,'Consulta: puede reenviar el documento por correo o descargar su PDF.',record);documentMailPanel(dialog.querySelector('[data-purchase-report]'),{kind:'purchase',id:record.id,version:record.modifiedAt||record.date},record.supplier?.email||'',false);});\nmain.addEventListener('purchase-request-annul',event=>{")
# Análisis de ventas has its own loader now; Distribución de flujos and Venta semanal keep this one.
sales_anchor="parent.postMessage({type:'pos365-sales-analysis'},'*',[channel.port2]);"
if s.count(sales_anchor)!=2: raise RuntimeError('Original POS changed; review sales analysis anchors')
s=s.replace(sales_anchor,"sqlSalesAnalysis(channel.port2);")
# Riesgo de hurto from SQL Server (schema 23): the list searches the SQL catalog (/api/theft-risk) and
# the classifications and annulments are saved in POS365_TheftRisk instead of inside the trial products.
# Saving waits for SQL before clearing the pending changes, so a failed save keeps them on screen.
replace("const controller=bindTheftRiskModule(main.querySelector('#cedi-risk-preview'),()=>Array.from(savedTrialProducts.values()),(updates)=>{const before=updates.map(({barcode})=>[barcode,savedTrialProducts.get(barcode)]);if(before.some(([barcode,product])=>!product)){throw new Error('Artículo no encontrado.');}try{for(const {barcode,profile} of updates){const product=savedTrialProducts.get(barcode);savedTrialProducts.set(barcode,{...product,theftRisk:{...profile}});}persistTrialSnapshot();}catch(error){for(const [barcode,product] of before){savedTrialProducts.set(barcode,product);}throw error;}});",
 r"""let sqlRiskData=[],sqlRiskStatus={suspended:false,canToggle:false};
async function sqlRiskRequest(body,path=''){const r=await fetch('/api/theft-risk'+path,body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'SQL Server no respondió (HTTP '+r.status+').');return data;}
async function sqlRiskLoad(){const data=await sqlRiskRequest();sqlRiskStatus={suspended:data.suspended===true,canToggle:data.canToggle===true};sqlRiskData=data.products.map(([id,code,barcode,name,codes,reference,risk])=>({id,code,barcode,name,codes:[...new Set([code,barcode,...codes].filter(Boolean))],details:{general:reference?[['referencia',reference]]:[]},...(risk?{theftRisk:risk}:{})}));}
async function sqlRiskSave(updates){const byBarcode=new Map(sqlRiskData.map(p=>[p.barcode,p]));const items=updates.map(({barcode,profile})=>{const product=byBarcode.get(barcode);if(!product)throw Error('Artículo no encontrado.');return {productId:product.id,level:profile.level,note:profile.note,active:profile.active!==false};});const data=await sqlRiskRequest({updates:items});const byId=new Map(sqlRiskData.map(p=>[p.id,p]));for(const {productId,risk} of data.saved){const product=byId.get(productId);if(product)product.theftRisk=risk;}}
const controller=bindTheftRiskModule(main.querySelector('#cedi-risk-preview'),()=>sqlRiskData,sqlRiskSave);
const riskPanel=main.querySelector('#cedi-risk-preview'),riskToggle=document.createElement('button'),riskNotice=document.createElement('p'),riskStyle=document.createElement('style');
riskStyle.textContent='#cedi-risk-preview.sql-risk-suspended>:not(style):not(h2):not([data-caption]):not([data-risk-toggle]):not([data-risk-notice]){display:none!important}#cedi-risk-preview [data-risk-notice]{margin:8px 0 14px;padding:8px 10px;border:1px solid #c9a227;border-radius:6px;background:light-dark(#fff7d6,#3b3212)}';
riskToggle.type='button';riskToggle.className='cursor-interaction';riskToggle.dataset.riskToggle='';riskToggle.hidden=true;riskNotice.dataset.riskNotice='';riskNotice.setAttribute('role','status');riskNotice.hidden=true;riskPanel.querySelector('[data-caption]').after(riskToggle,riskNotice);riskPanel.append(riskStyle);
function sqlRiskPaintStatus(){const off=sqlRiskStatus.suspended;riskPanel.classList.toggle('sql-risk-suspended',off);riskNotice.hidden=!off;riskNotice.textContent='Riesgo de hurto está suspendido. No se pueden incluir, clasificar ni anular artículos hasta que un administrador lo active.';riskToggle.hidden=!sqlRiskStatus.canToggle;riskToggle.textContent=off?'Activar función':'Suspender función';if(off)riskPanel.querySelectorAll('dialog[open]').forEach(d=>d.close());}
riskToggle.onclick=async()=>{riskToggle.disabled=true;try{const data=await sqlRiskRequest({suspended:!sqlRiskStatus.suspended},'/status');sqlRiskStatus.suspended=data.suspended===true;sqlRiskPaintStatus();controller.refresh();riskPanel.querySelector('[data-status]').textContent=sqlRiskStatus.suspended?'':'Riesgo de hurto activado.';}catch(error){riskNotice.hidden=false;riskNotice.textContent='No se cambió el estado: '+error.message;}finally{riskToggle.disabled=false;}};""")
replace("try{onSave(updates);drafts.clear();render();status.textContent='Clasificación guardada para '+updates.length+(updates.length===1?' artículo.':' artículos.');}catch(error){status.textContent='No se pudieron guardar las clasificaciones.';}};",
 "button.disabled=true;status.textContent='Guardando en SQL Server…';Promise.resolve().then(()=>onSave(updates)).then(()=>{drafts.clear();render();status.textContent='Clasificación guardada para '+updates.length+(updates.length===1?' artículo.':' artículos.');},error=>{updateCounts();status.textContent='No se pudieron guardar las clasificaciones: '+error.message;});};")
replace("try{onSave(updates);for(const {barcode} of updates){drafts.delete(barcode);selection.delete(barcode);}marked.clear();render();status.textContent=updates.length+' artículos anulados del seguimiento. Los productos se conservan.';}catch(error){status.textContent='No se pudo anular el seguimiento.';}};",
 "panel.querySelector('[data-risk-annul]').disabled=true;status.textContent='Anulando en SQL Server…';Promise.resolve().then(()=>onSave(updates)).then(()=>{for(const {barcode} of updates){drafts.delete(barcode);selection.delete(barcode);}marked.clear();render();status.textContent=updates.length+' artículos anulados del seguimiento. Los productos se conservan.';},error=>{updateCounts();status.textContent='No se pudo anular el seguimiento: '+error.message;});};")
replace("panel.isConnected&&!panel.closest('[hidden]')","panel.isConnected&&!panel.closest('[hidden]')&&!panel.classList.contains('sql-risk-suspended')")
replace("main.hidden=false;item.classList.add('selected');item.setAttribute('aria-current','page');controller.refresh();};",
 "main.hidden=false;item.classList.add('selected');item.setAttribute('aria-current','page');controller.refresh();main.querySelector('[data-status]').textContent='Cargando artículos desde SQL Server…';sqlRiskLoad().then(()=>{sqlRiskPaintStatus();controller.refresh();main.querySelector('[data-status]').textContent='';},e=>{main.querySelector('[data-status]').textContent=e.message;});};")
# Análisis perecederos from SQL Server (schema 24): each list (vegetal, animal) and the monthly inventories
# are saved in SQL, the report and the closed months sum the SQL purchases of the listed products, and the
# picker searches the SQL catalog 20 at a time. Sales are not in SQL yet, so they total zero.
replace('function installPerishableProducts(panel,kind){',"async function sqlPerishableApi(path,body){const r=await fetch('/api/perishables/'+path,body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'SQL Server no respondió (HTTP '+r.status+').');return data;}\nfunction sqlPerishableVat(cabys){const rate=cabysCatalog?.get(cabys)?.[2];return typeof rate==='number'?rate*100:0;}\nasync function sqlPerishableReport(kind,from,to){if(!cashOutDateISO(from)||!cashOutDateISO(to)||from>to)throw new Error('Revisá las fechas Desde y Hasta.');const data=await sqlPerishableApi(kind+'/report?'+new URLSearchParams({from,to}));return {...data,rows:data.rows.map(row=>({...row,vat:sqlPerishableVat(row.cabys)}))};}\nfunction installPerishableProducts(panel,kind){")
replace("function query(){try{last=perishableReport(perishablesState[kind],q('[data-from]').value,q('[data-to]').value,kind);marked.clear();status.textContent=last.missingReceived?'Se excluyeron '+last.missingReceived+' líneas de compra sin Fecha recibido.':'';paint();}catch(error){status.textContent=error.message;}}",
 "let querySeq=0;async function query(){const seq=++querySeq;status.textContent='Consultando SQL Server…';try{const report=await sqlPerishableReport(kind,q('[data-from]').value,q('[data-to]').value);if(seq!==querySeq)return;last=report;marked.clear();status.textContent='';paint();}catch(error){if(seq===querySeq)status.textContent=error.message;}}")
replace("function periods(){const year=Number(q('[data-year]').value),body=q('[data-period-table] tbody');body.replaceChildren();try{for(let month=1;month<=12;month++){if(!closed(year,month))break;const key=periodKey(year,month),until=key+'-'+new Date(year,month,0).getDate(),report=balances(perishableReport(perishablesState[kind],key+'-01',until,kind)),tr=body.insertRow();for(const value of [monthNames[month-1],money(report.salesCents),money(report.purchaseCents),money(report.openingCents),money(report.closingCents),money(report.resultCents)])tr.insertCell().textContent=value;}q('[data-period-status]').textContent=body.children.length?'':'Este año aún no tiene meses cerrados.';}catch(error){q('[data-period-status]').textContent=error.message;}}",
 "let periodSeq=0;async function periods(){const seq=++periodSeq,year=Number(q('[data-year]').value),body=q('[data-period-table] tbody');try{const data=await sqlPerishableApi(kind+'/year?year='+year);if(seq!==periodSeq)return;body.replaceChildren();for(let month=1;month<=12;month++){if(!closed(year,month))break;const key=periodKey(year,month),until=key+'-'+new Date(year,month,0).getDate(),totals=data.months[month-1],report=balances({from:key+'-01',to:until,salesCents:totals.salesCents,purchaseCents:totals.purchaseCents}),tr=body.insertRow();for(const value of [monthNames[month-1],money(report.salesCents),money(report.purchaseCents),money(report.openingCents),money(report.closingCents),money(report.resultCents)])tr.insertCell().textContent=value;}q('[data-period-status]').textContent=body.children.length?'':'Este año aún no tiene meses cerrados.';}catch(error){if(seq===periodSeq)q('[data-period-status]').textContent=error.message;}}")
replace("const years=new Set([Number(today.slice(0,4)),Number(today.slice(0,4))-1]);for(const r of [...trialCompletedSales,...trialPurchases]){const year=Number(perishableDay(r.receivedDate||r.date).slice(0,4));if(year>1900&&year<=Number(today.slice(0,4)))years.add(year);}for(const key of Object.keys(perishablesState.inventory?.[kind]||{}))years.add(Number(key.slice(0,4)));for(const year of [...years].sort((a,b)=>b-a)){const option=document.createElement('option');option.value=String(year);option.textContent=String(year);q('[data-year]').append(option);}q('[data-year]').onchange=periods;",
 'function fillYears(extra=[]){const select=q(\'[data-year]\'),current=select.value,thisYear=Number(today.slice(0,4)),years=new Set([thisYear,thisYear-1,...extra]);for(const key of Object.keys(perishablesState.inventory?.[kind]||{}))years.add(Number(key.slice(0,4)));select.replaceChildren();for(const year of [...years].filter(y=>y>1900&&y<=thisYear).sort((a,b)=>b-a)){const option=document.createElement(\'option\');option.value=String(year);option.textContent=String(year);select.append(option);}if([...select.options].some(o=>o.value===current))select.value=current;const iyear=root.querySelector(\'.perishable-inventory[data-perishable-kind="\'+kind+\'"] [data-iyear]\');if(iyear)iyear.innerHTML=select.innerHTML;}fillYears();q(\'[data-year]\').onchange=periods;')
replace("function renderPicker(){const normalize=v=>normalizeCabysText(String(v??'')),code=normalize(picker.querySelector('[data-code]').value),name=normalize(picker.querySelector('[data-name]').value),products=allArticleRecords().filter(p=>(!code||[p.cabys,...articleCodeValues(p)].some(v=>normalize(v).includes(code)))&&normalize(p.name).includes(name));page=Math.max(0,Math.min(page,Math.ceil(products.length/20)-1));const body=picker.querySelector('tbody');body.replaceChildren();for(const p of products.slice(page*20,(page+1)*20)){const key=articleRecordKey(p),tr=body.insertRow(),td=tr.insertCell(),check=document.createElement('input');check.type='checkbox';const included=perishablesState[kind].some(k=>k===key||articleRecordKey(findArticleByKey(k)||{})===key);check.checked=included||picking.has(key);check.disabled=busy||included;check.setAttribute('aria-label','Marcar '+p.name);check.onchange=()=>{check.checked?picking.add(key):picking.delete(key);renderPicker();};td.append(check);for(const value of [p.barcode||'—',p.name,p.price==null?'—':formatPosProductMoney(p.price,p.currency),p.cabys,typeof cabysCatalog?.get(p.cabys)?.[2]==='number'?cabysCatalog.get(p.cabys)[2]*100+' %':'0 %'])tr.insertCell().textContent=value;}picker.querySelector('[data-count]').textContent=products.length+' productos · Página '+(page+1);picker.querySelector('[data-prev]').disabled=busy||page===0;picker.querySelector('[data-next]').disabled=busy||(page+1)*20>=products.length;picker.querySelector('[data-add]').disabled=busy||!picking.size;picker.querySelector('[data-add]').textContent='Agregar ('+picking.size+')';picker.querySelector('[data-close]').disabled=busy;}",
 "let pickerSeq=0,pickerData=null,pickerTimer,listIds=new Set();\n function paintPicker(){const body=picker.querySelector('tbody');body.replaceChildren();for(const p of pickerData?.items||[]){const tr=body.insertRow(),td=tr.insertCell(),check=document.createElement('input');check.type='checkbox';const included=listIds.has(p.id);check.checked=included||picking.has(p.id);check.disabled=busy||included;check.setAttribute('aria-label','Marcar '+p.name);check.onchange=()=>{check.checked?picking.add(p.id):picking.delete(p.id);paintPicker();};td.append(check);for(const value of [p.barcode||'—',p.name,p.price==null?'—':formatPosProductMoney(p.price,p.currency),p.cabys,sqlPerishableVat(p.cabys)+' %'])tr.insertCell().textContent=value;}const pages=pickerData?.pages||1;picker.querySelector('[data-count]').textContent=pickerData?pickerData.total+' productos · Página '+(page+1)+' de '+pages:'Buscando en SQL Server…';picker.querySelector('[data-prev]').disabled=busy||page===0;picker.querySelector('[data-next]').disabled=busy||page+1>=pages;picker.querySelector('[data-add]').disabled=busy||!picking.size;picker.querySelector('[data-add]').textContent='Agregar ('+picking.size+')';picker.querySelector('[data-close]').disabled=busy;}\n async function renderPicker(){paintPicker();const seq=++pickerSeq;try{const data=await sqlPerishableApi('catalog?'+new URLSearchParams({code:picker.querySelector('[data-code]').value,name:picker.querySelector('[data-name]').value,page}));if(seq!==pickerSeq)return;pickerData=data;page=data.page;paintPicker();}catch(error){if(seq===pickerSeq)picker.querySelector('[data-count]').textContent=error.message;}}")
replace("async function saveList(next,done){const previous=perishablesState[kind];let nextReport;try{nextReport=last?perishableReport(next,last.from,last.to,kind):null;}catch(error){status.textContent=error.message;return;}busy=true;updateButtons();try{perishablesState[kind]=next;trialHasEdits=true;await persistPurchaseConfirmed();marked.clear();last=nextReport;paint();periods();done();}catch(error){perishablesState[kind]=previous;status.textContent='No se confirmó el guardado: '+error.message;}finally{busy=false;paint();renderPicker();}}",
 "async function saveList(change,done){busy=true;updateButtons();paintPicker();try{const data=await sqlPerishableApi(kind+'/products',change);listIds=new Set(data.products);marked.clear();await Promise.all([query(),periods()]);done();}catch(error){status.textContent='No se confirmó el guardado: '+error.message;}finally{busy=false;paint();paintPicker();}}")
replace("q('[data-vegetable-include]').onclick=()=>{picking.clear();page=0;picker.querySelector('[data-code]').value='';picker.querySelector('[data-name]').value='';renderPicker();picker.showModal();};for(const input of picker.querySelectorAll('input[type=search]')){input.oninput=()=>{page=0;renderPicker();};",
 "q('[data-vegetable-include]').onclick=()=>{picking.clear();page=0;pickerData=null;picker.querySelector('[data-code]').value='';picker.querySelector('[data-name]').value='';renderPicker();picker.showModal();};for(const input of picker.querySelectorAll('input[type=search]')){input.oninput=()=>{page=0;clearTimeout(pickerTimer);pickerTimer=setTimeout(renderPicker,250);};")
replace("picker.querySelector('[data-add]').onclick=async()=>{if(busy)return;const existing=new Set(perishablesState[kind].map(k=>articleRecordKey(findArticleByKey(k)||{})||k)),additions=[...picking].filter(k=>findArticleByKey(k)&&!existing.has(k));if(!additions.length)return;await saveList([...perishablesState[kind],...additions],()=>{picker.close();status.textContent='Productos agregados a la lista.';});};",
 "picker.querySelector('[data-add]').onclick=async()=>{if(busy)return;const additions=[...picking].filter(id=>!listIds.has(id));if(!additions.length)return;await saveList({add:additions},()=>{picker.close();status.textContent='Productos agregados a la lista.';});};")
replace('await saveList(perishablesState[kind].filter(k=>!marked.has(articleRecordKey(findArticleByKey(k)||{})||k)),()=>{confirm.close();',
 'await saveList({remove:[...marked]},()=>{confirm.close();')
replace('try{perishablesState.inventory??={vegetal:{}};perishablesState.inventory[kind]??={};perishablesState.inventory[kind][key]={openingCents,closingCents,updatedAt:new Date().toISOString(),history:[...(existing?.history||[]),...(existing?[{openingCents:existing.openingCents,closingCents:existing.closingCents,changedAt:new Date().toISOString()}]:[])]};trialHasEdits=true;await persistPurchaseConfirmed();',
 "try{const saved=await sqlPerishableApi(kind+'/inventory',{period:key,mode:inventoryMode,openingCents,closingCents});perishablesState.inventory??={vegetal:{},animal:{}};perishablesState.inventory[kind]??={};perishablesState.inventory[kind][key]=saved.entry;fillYears();")
replace('perishablesRefreshers.push(()=>{if(last){try{last=perishableReport(perishablesState[kind],last.from,last.to,kind);}catch(error){status.textContent=error.message;last=null;}}else query();paint();periods();});query();periods();',
 "perishablesRefreshers.push(()=>{query();periods();});sqlPerishableApi(kind+'/state').then(data=>{listIds=new Set(data.products);perishablesState.inventory??={vegetal:{},animal:{}};perishablesState.inventory[kind]=data.inventory;fillYears(data.years);query();periods();},error=>{status.textContent=error.message;});")
# Avisos from SQL Server (schema 25): sending, the inbox poll, shown/Entendido and the on/off switch use
# /api/notices instead of the cloud bridge, with SQL users as recipients. The automatic dynamics expiration
# notice (schema 30) uses /api/dynamic-notice-settings for its switch and its history by day, and prints its
# receipt here (the page has no parent frame to do it).
replace("function api(body,inbox=false){return new Promise((resolve,reject)=>{const channel=new MessageChannel(),timer=setTimeout(()=>{channel.port1.close();reject(Error('No se confirmó la operación. Reintente.'));},20000);channel.port1.onmessage=event=>{clearTimeout(timer);channel.port1.close();event.data.ok?resolve(event.data.data):reject(Error(event.data.data?.error||'No se pudo confirmar.'));};window.parent.postMessage({type:'pos365-notices',body,inbox},'*',[channel.port2]);});}",
 "function api(body,inbox=false){return fetch('/api/notices'+(inbox?'/inbox':''),body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'}).then(async r=>{const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'No se confirmó la operación (HTTP '+r.status+'). Reintente.');return data;},()=>{throw Error('No hay conexión para confirmar el aviso. Reintente.');});}")
replace('input.value=user.email;input.checked=checked.has(user.email);','input.value=user.id;input.checked=checked.has(user.id);')
replace(" function settings(body){return new Promise((resolve,reject)=>{const channel=new MessageChannel(),timer=setTimeout(()=>{channel.port1.close();reject(Error('Sin confirmación. Vuelva a abrir Dinámicas.'));},20000);channel.port1.onmessage=e=>{clearTimeout(timer);channel.port1.close();e.data.ok?resolve(e.data.data):reject(Error(e.data.data?.error||'No se pudo consultar el aviso.'));};window.parent.postMessage({type:'pos365-dynamic-notice-settings',body},'*',[channel.port2]);});}",
 " function settings(body){return fetch('/api/dynamic-notice-settings',body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'}).then(async r=>{const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'No se pudo consultar el aviso (HTTP '+r.status+').');return data;},()=>{throw Error('No hay conexión para confirmar el ajuste.');});}")
replace("function readExpiryHistory(day){return new Promise((resolve,reject)=>{const channel=new MessageChannel(),timer=setTimeout(()=>{channel.port1.close();reject(Error('La consulta tardó demasiado. Reintente.'));},20000);channel.port1.onmessage=e=>{clearTimeout(timer);channel.port1.close();e.data.ok?resolve(e.data.data):reject(Error(e.data.data?.error||'No se pudo consultar.'));};window.parent.postMessage({type:'pos365-dynamic-notice-history',day},'*',[channel.port2]);});}",
 "function readExpiryHistory(day){return fetch('/api/dynamic-notice-settings?'+new URLSearchParams({view:'day-list',day:String(day||'')}),{cache:'no-store'}).then(async r=>{const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'No se pudo consultar (HTTP '+r.status+').');return data;},()=>{throw Error('No se pudo consultar el historial. Revise la conexión y reintente.');});}"
 "window.sqlPrintExpiry=function({model,noticeId}){const reply=ok=>window.postMessage({type:'pos365-print-dynamic-notice-status',noticeId,ok},'*');if(!model||!/^\\d{4}-\\d{2}-\\d{2}$/.test(model.day)||!Array.isArray(model.products))return;const paper=document.createElement('iframe');paper.style.cssText='position:fixed;width:1px;height:1px;bottom:0;left:0;border:0';document.body.append(paper);try{const doc=paper.contentDocument;doc.open();doc.write('<!doctype html><html><head><title>Aviso de dinámicas</title></head><body></body></html>');doc.close();const style=doc.createElement('style');style.textContent='body{margin:0;background:#fff}'+expiryTicketStyles;doc.head.append(style);const receipt=doc.createElement('article');doc.body.append(receipt);renderExpiryTicket(doc,receipt,model,new Date(),true);paper.contentWindow.addEventListener('afterprint',()=>paper.remove(),{once:true});setTimeout(()=>{try{paper.contentWindow.focus();paper.contentWindow.print();reply(true);}catch{paper.remove();reply(false);}},200);}catch{paper.remove();reply(false);}};")
replace("function printHistoryDay(){if(!historyDayModel?.products.length)return;window.parent.postMessage({type:'pos365-print-dynamic-notice',",
 "function printHistoryDay(){if(!historyDayModel?.products.length)return;window.sqlPrintExpiry({type:'pos365-print-dynamic-notice',")
replace("if(model)window.parent.postMessage({type:'pos365-print-dynamic-notice',model,noticeId:current.id},'*');",
 "if(model)window.sqlPrintExpiry({type:'pos365-print-dynamic-notice',model,noticeId:current.id},'*');")
# Cierre de cajas from SQL Server (schema 29): the closing screen reads the SQL POS sales and returns and
# saves closings through /api/closings instead of the cloud bridge; the server checks the documents and
# calculates the totals. The report prints from the browser (80 mm ticket or letter).
replace("function api(body,id){return new Promise((resolve,reject)=>{const c=new MessageChannel(),timer=setTimeout(()=>{c.port1.close();reject(Error('No se confirmó la operación. Reintente.'));},45000);",
 r"""async function api(body,id){
 let r;
 try{r=await fetch('/api/closings'+(id?'?'+new URLSearchParams({id}):''),body?{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});}
 catch(e){throw Error('No se confirmó la operación. Reintente.');}
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Object.assign(Error(data.error||'No se pudo completar.'),{status:r.status});
 return data;
}
function closingCloudApi(body,id){return new Promise((resolve,reject)=>{const c=new MessageChannel(),timer=setTimeout(()=>{c.port1.close();reject(Error('No se confirmó la operación. Reintente.'));},45000);""")
replace("function print(model){window.parent.postMessage({type:'pos365-print-closing',model},'*');",
 r"""function sqlPrintClosing(model){
 const ticket=model.format==='ticket',frame=document.createElement('iframe');frame.style.cssText='position:fixed;width:0;height:0;border:0;right:0;bottom:0';document.body.append(frame);
 const d=frame.contentDocument;d.open();d.write('<!doctype html><html><head><meta charset="utf-8"><title>Cierre de cajas</title><style>body{font:12px Arial,sans-serif;margin:0;padding:4px;'+(ticket?'width:72mm':'')+'}h1{font-size:15px;text-align:center;margin:0 0 4px}p.t{text-align:center;margin:0 0 8px;font-weight:bold}h2{font-size:12px;border-bottom:1px solid #000;margin:10px 0 4px}div.r{display:flex;justify-content:space-between;gap:8px}@page{'+(ticket?'size:80mm auto;margin:4mm':'size:letter;margin:15mm')+'}</style></head><body></body></html>');d.close();
 const add=(tag,text,cls)=>{const e=d.createElement(tag);e.textContent=text;if(cls)e.className=cls;d.body.append(e);};
 add('h1',model.company);add('p',model.title,'t');
 for(const section of model.sections){add('h2',section.title);for(const [k,v] of section.rows){const row=d.createElement('div'),a=d.createElement('span'),b=d.createElement('span');row.className='r';a.textContent=k;b.textContent=v;row.append(a,b);d.body.append(row);}}
 add('p','Observaciones: '+(model.note||'Sin observaciones'));
 frame.contentWindow.focus();frame.contentWindow.print();setTimeout(()=>frame.remove(),60000);
}
function print(model){if(window.parent===window){try{sqlPrintClosing(model);status.textContent='Se solicitó impresión. El navegador puede mostrar su diálogo de impresión.';}catch(e){status.textContent='No se pudo abrir la impresión. El cierre está guardado; puede reimprimirlo desde el historial.';}return;}window.parent.postMessage({type:'pos365-print-closing',model},'*');""")
# Envío por WhatsApp from SQL Server (schema 31): the PDF copy downloads here (no parent frame) and the queue
# check every minute also runs on this page; the sender program of this PC sends the copies.
replace("if(action==='pdf'){window.parent.postMessage({type:'cedi-cash-export',filename:result.filename,mime:'application/pdf',content:result.pdf},'*');return;}",
 "if(action==='pdf'){if(window.parent!==window){window.parent.postMessage({type:'cedi-cash-export',filename:result.filename,mime:'application/pdf',content:result.pdf},'*');return;}const bytes=Uint8Array.from(atob(result.pdf),c=>c.charCodeAt(0)),url=URL.createObjectURL(new Blob([bytes],{type:'application/pdf'})),a=document.createElement('a');a.href=url;a.download=result.filename;document.body.append(a);a.click();a.remove();setTimeout(()=>URL.revokeObjectURL(url),1000);return;}")
# The key of the sender program of this PC is created by scripts\Instalar-WhatsApp.ps1; a new key here disconnects it.
replace("config?.configured?'Se reemplazará la clave anterior de conexión. Los documentos y el historial se conservan.'",
 "config?.configured?'Se reemplazará la clave anterior de conexión y el programa de envío de esta PC dejará de funcionar hasta que el técnico ejecute Instalar-WhatsApp.ps1 -NuevaClave. Los documentos y el historial se conservan.'")
replace("let pumping=false;const pump=async()=>{if(pumping||!navigator.onLine||window.parent===window)return;",
 "let pumping=false;const pump=async()=>{if(pumping||!navigator.onLine)return;")
# Artículos -> Especificaciones: the amount is the Peso of the article (POS365_Product.Weight, schema 32) and the
# unit is shown as it is written in the database (GR, KG, MG).
replace('<legend>Especificaciones</legend><div class="grid"><label>Volumen<input type="number" name="volumen" min="0" step="any" placeholder="Cantidad"></label><label>Unidad<select name="unidadVolumen"><option value="">Seleccionar</option><optgroup label="Peso"><option value="kg">kg</option><option value="g">g</option><option value="mg">mg</option></optgroup>',
 '<legend>Especificaciones</legend><div class="grid"><label>Peso<input type="number" name="volumen" min="0" step="any" placeholder="Cantidad"></label><label>Unidad<select name="unidadVolumen"><option value="">Seleccionar</option><optgroup label="Peso"><option value="kg">KG</option><option value="g">GR</option><option value="mg">MG</option></optgroup>')
# Artículos -> Clasificación: no "Buscar" button beside Categoría 1-4 (the list already shows every category);
# Propiedad artículo neither: its Nuevo valor list takes typed text, which covers every batch value.
replace("for(const select of [...categoryLevels.map(l=>form.elements['categoria'+l]),root.querySelector('[data-prop-batch-value]')]){",
 "for(const select of []){")
# Propiedad artículo: one search box (codes, name or supplier) instead of Código interno, Nombre, Código proveedor and
# Código de barras; the dropdown filters stay as they are. It takes the whole first row of the filters.
replace('<label>Código interno<input data-prop-filter="code" type="search"></label><label>Nombre<input data-prop-filter="name" type="search"></label><label>Código proveedor<input data-prop-filter="providerCode" type="search"></label><label>Código de barras<input data-prop-filter="barcode" type="search"></label>',
 '<label style="grid-column:1/-1">Buscar artículo<input data-prop-filter="q" type="search" placeholder="Código interno, código de barras, código proveedor, nombre o proveedor"></label>')
# Propiedad artículo: narrow frozen columns (Elegir 56 px, then Nombre right beside it; Nombre narrower on a phone),
# so the rest of the table is visible on small screens.
replace('#articulos-cedi .property-scroll th:first-child,#articulos-cedi .property-scroll td:first-child{position:sticky;left:0;z-index:3;background:var(--soft);min-width:130px}#articulos-cedi .property-scroll th:nth-child(3),#articulos-cedi .property-scroll td:nth-child(3){position:sticky;left:180px;z-index:3;background:var(--paper);min-width:240px}',
 '#articulos-cedi .property-scroll th:first-child,#articulos-cedi .property-scroll td:first-child{position:sticky;left:0;z-index:3;background:var(--soft);width:56px;min-width:56px;max-width:56px;box-sizing:border-box;text-align:center}#articulos-cedi .property-scroll td:first-child input[type=checkbox]{width:20px;height:20px;min-height:0;margin:0}#articulos-cedi .property-scroll th:nth-child(3),#articulos-cedi .property-scroll td:nth-child(3){position:sticky;left:56px;z-index:3;background:var(--paper);min-width:240px;max-width:320px;box-shadow:1px 0 0 var(--line)}#articulos-cedi .property-scroll th:first-child,#articulos-cedi .property-scroll th:nth-child(3){z-index:4}@media(max-width:700px){#articulos-cedi .property-scroll th:nth-child(3),#articulos-cedi .property-scroll td:nth-child(3){min-width:140px;max-width:150px;white-space:normal}}')
# Usuarios y permisos 1.97 -> Usuarios from SQL Server (schema 39): perfiles and the users (name, last name,
# profile, e-mail, phone, Usuario de acceso) load from /api/user-directory and each change sends the records
# that changed; the server answers with both lists. A clave is set by an administrator (/api/auth/users/{id}/password).
# Permisos saves the assignment of each profile or user in SQL too (as in 1.97 it only keeps it; nothing reads it yet).
replace("try{await persistPurchaseConfirmed(blockEmail);refresh();status.textContent='Cambio guardado.';return true;}",
 "try{const saved=await sqlDirectorySave(oldUsers,nextUsers,oldProfiles,nextProfiles);userDirectory=saved.users;profileDirectory=saved.profiles;refresh();status.textContent='Cambio guardado.';return true;}")
replace("function savePassword(userId,secret){","function savePassword(userId,secret){if(window.parent===window)return sqlDirectoryPassword(userId,secret);")
replace("password.placeholder='Nueva clave o vacío para conservar';",
 "password.placeholder='Nueva clave o vacío para conservar';fetch('/api/auth/me',{cache:'no-store'}).then(r=>r.ok?r.json():null).then(u=>{password.disabled=u?.admin!==true;}).catch(()=>{});")
replace("credentialNote.textContent='La cuenta máster puede crear o cambiar la clave. Mínimo 12 caracteres.';",
 "credentialNote.textContent='Un administrador puede crear o cambiar la clave. Mínimo 12 caracteres. Sin usuario de acceso y clave, la persona no puede entrar al sistema.';")
replace("refreshUserDirectory=refreshProfileDirectory=refresh;refresh();\n}","""refreshUserDirectory=refreshProfileDirectory=refresh;refresh();
}
async function sqlDirectoryRequest(body){
 let r;
 try{r=await fetch('/api/user-directory',body?{method:'POST',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'});}
 catch{throw Error('Sin conexión con el servidor. No se guardó el cambio.');}
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se pudo guardar en SQL Server (HTTP '+r.status+').');
 return data;
}
function sqlDirectorySave(oldUsers,nextUsers,oldProfiles,nextProfiles){
 const changed=(before,after)=>{const saved=new Map(before.map(r=>[r.id,JSON.stringify(r)]));return after.filter(r=>saved.get(r.id)!==JSON.stringify(r));};
 return sqlDirectoryRequest({users:changed(oldUsers,nextUsers),profiles:changed(oldProfiles,nextProfiles)});
}
async function sqlDirectoryPassword(userId,secret){
 let r;
 try{r=await fetch('/api/auth/users/'+encodeURIComponent(userId)+'/password',{method:'POST',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify({password:secret})});}
 catch{throw Error('Sin conexión con el servidor.');}
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'No se guardó la clave (HTTP '+r.status+').');
}
window.sqlDirectoryLoad=async()=>{
 try{const data=await sqlDirectoryRequest();profileDirectory=data.profiles;userDirectory=data.users;refreshProfileDirectory();refreshUserDirectory();window.dispatchEvent(new Event('pos365-directory-loaded'));}
 catch(e){console.warn('Usuarios y permisos',e);}
};""")
# Usuarios y permisos 1.97 -> Cajeros from SQL Server (schema 40): the list, Agregar caja and Guardar use
# /api/cashiers. A box login (CAJA01...) gets its box and name on Facturación POS as the cloud shell gave them.
replace("function cashierRequest(body){","""function sqlCashierRequest(body){
 return fetch('/api/cashiers',body?{method:'POST',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify(body)}:{cache:'no-store'})
  .then(async r=>{const data=await r.json().catch(()=>({}));if(!r.ok)throw Error(data.error||'No se confirmó la operación (HTTP '+r.status+').');return data;},
   ()=>{throw Error('Sin conexión con el servidor. Recargue la lista antes de repetir.');});
}
function cashierRequest(body){if(window.parent===window)return sqlCashierRequest(body);""")
replace("status.textContent='Solo la cuenta máster administra los cajeros. El ojo muestra únicamente la nueva clave que está escribiendo.';",
 "status.textContent='Solo un administrador administra los cajeros. El ojo muestra únicamente la nueva clave que está escribiendo.';")
# Facturación interna 1.97 in SQL Server (schema 41), part 1: the number of each invoice (00000001) or
# return (D00000001) comes from /api/internal-documents/number; Procesar sends the document to
# /api/internal-documents, which checks it as 1.97 did (amounts, payment, internal client, article codes,
# restricted products) and moves the stock of the warehouse. The articles come from SQL by code (Enter/Tab),
# in F2 · Buscar artículo and for Extraer compra; the Historial de movimientos of Artículos reads the documents.
replace("const lookupInvoiceScan=resolveArticleCodes,invoiceScanKey=articleRecordKey;","""const lookupInvoiceScan=resolveArticleCodes,invoiceScanKey=articleRecordKey;
 const sqlInternalFetched=new Set();let sqlPickerSeq=0,sqlPickerTimer=0;
 async function sqlInternalApi(path,options){
  let r;try{r=await fetch('/api/internal-documents'+path,{cache:'no-store',...options});}catch{throw Error('Sin conexión con el servidor. No se guardó nada.');}
  const d=await r.json().catch(()=>({}));
  if(!r.ok){const e=Error(d.error||'SQL Server no respondió (HTTP '+r.status+').');e.conflicts=d.conflicts;throw e;}
  return d;
 }
 async function sqlInternalProducts(params){const d=await sqlInternalApi('/products?'+new URLSearchParams(params));for(const p of d.items)savedTrialProducts.set(p.barcode||p.id,p);return d.items;}
 async function sqlInternalSave(data){
  try{await sqlInternalApi('',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(data)});}
  catch(error){if(Array.isArray(error.conflicts)&&error.conflicts.length)throw Error(error.message+' Líneas: '+error.conflicts.map(c=>c.item+' ('+c.code+' '+c.name+')').join(', '));throw error;}
  sqlInternalFetched.clear();
 }""")
replace("  window.parent.postMessage({type:'pos365-invoice-number',draft,documentKind:kind},new URL(document.baseURI).origin,[channel.port2]);",
 "  if(window.parent===window){sqlInternalApi('/number',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({draft,documentKind:kind})}).then(d=>finish((kind==='return'?/^D\\d{8}$/:/^\\d{8}$/).test(d.number)?d.number:null),()=>finish(null));return;}\n  window.parent.postMessage({type:'pos365-invoice-number',draft,documentKind:kind},new URL(document.baseURI).origin,[channel.port2]);")
replace("function prepare(){const f=dialog.querySelector('form');refreshBillingUser();",
 "function prepare(){const f=dialog.querySelector('form');if(window.parent===window&&!billingSession)fetch('/api/auth/me',{cache:'no-store'}).then(r=>r.ok?r.json():null).then(u=>{if(u?.username&&!billingSession){billingSession={email:String(u.username).toLowerCase(),name:u.displayName||u.username};refreshBillingUser();}}).catch(()=>{});refreshBillingUser();")
replace("try{await persistPurchaseConfirmed(undefined,undefined,undefined,data);}catch(error){",
 "try{if(window.parent===window)await sqlInternalSave(data);else await persistPurchaseConfirmed(undefined,undefined,undefined,data);}catch(error){")
replace("scanBody.addEventListener('keydown',event=>{\n  if(event.target.name!=='linea0'||","""scanBody.addEventListener('keydown',async event=>{
  if(window.parent!==window||event.sqlReplay||event.target.name!=='linea0'||!['Enter','Tab'].includes(event.key)||event.shiftKey)return;
  const input=event.target,code=input.value.trim();if(!code||sqlInternalFetched.has(code))return;
  event.preventDefault();event.stopImmediatePropagation();if(event.repeat)return;
  try{await sqlInternalProducts({code});sqlInternalFetched.add(code);}catch(error){invoiceStatus.textContent=error.message;return;}
  const replay=new KeyboardEvent('keydown',{key:event.key,bubbles:true,cancelable:true});replay.sqlReplay=true;input.dispatchEvent(replay);
 },true);
 scanBody.addEventListener('keydown',event=>{
  if(event.target.name!=='linea0'||""")
replace("function searchPicker(){renderPicker();}","""function searchPicker(){
  renderPicker();if(window.parent!==window)return;
  clearTimeout(sqlPickerTimer);const term=searchBox.value.trim(),seq=++sqlPickerSeq;if(term.length<2)return;
  sqlPickerTimer=setTimeout(async()=>{
   qPicker('[data-count]').textContent='Buscando en SQL Server…';
   try{const items=await sqlInternalProducts({q:term});if(seq!==sqlPickerSeq||!articlePicker.open)return;const known=new Set(available.map(p=>String(invoiceScanKey(p))));for(const p of items)if(!known.has(String(invoiceScanKey(p))))available.push(p);renderPicker();}
   catch(error){if(seq===sqlPickerSeq)qPicker('[data-count]').textContent=error.message;}
  },300);
 }""")
replace("dialog.querySelector('[data-ii-extract]').onclick=()=>{if(!requireInvoiceClient())return;extractPage=0;",
 "dialog.querySelector('[data-ii-extract]').onclick=async()=>{if(!requireInvoiceClient())return;if(window.parent===window)await window.sqlPurchasesLoad?.();extractPage=0;")
replace("function extractPurchase(purchase){if(!requireInvoiceClient())return;",
 "async function extractPurchase(purchase){if(!requireInvoiceClient())return;if(window.parent===window){const ids=[...new Set((purchase.lines||[]).map(l=>String(l.lotProductKey||'')).filter(k=>/^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(k)))];try{if(ids.length)await sqlInternalProducts({ids:ids.join(',')});}catch(error){eq('[data-status]').textContent=error.message;return;}}")
replace("if(!sharedPurchaseStorage||window.parent===window)return internalMovementRecords;",
 "if(window.parent===window){const r=await fetch('/api/internal-documents',{cache:'no-store'});const d=await r.json().catch(()=>({}));if(!r.ok||!Array.isArray(d.records))throw Error(d.error||'Historial interno no disponible.');internalMovementRecords=d.records;return internalMovementRecords;}\n if(!sharedPurchaseStorage)return internalMovementRecords;")
body_end=s.lower().rfind('</body>')
if body_end<0: raise RuntimeError('No se encontro el cierre real del documento POS.')
s=s[:body_end]+'''<script>
(()=>{
 const me=fetch('/api/auth/me',{cache:'no-store'}).then(r=>r.ok?r.json():null).catch(()=>null);
 const tell=()=>me.then(u=>{if(u?.kind==='cashier'&&/^(0[1-9]|[1-9][0-9])$/.test(u.box||''))window.postMessage({type:'pos365-billing-user',email:u.username,name:u.displayName||('CAJA'+u.box),kind:'cashier',box:u.box,userId:u.userId,master:false},'*');});
 window.addEventListener('message',e=>{if(e.source===window&&e.data?.type==='pos365-read-billing-user')tell();});
 tell();
})();
document.addEventListener('DOMContentLoaded',()=>{
 const shell=document.getElementById('articulos-cedi');
 const menu=shell?.querySelector(':scope>aside');
 if(!menu)return;
 const name=b=>b.getAttribute('aria-label')||b.textContent.trim();
 const allowed=new Set(['Inicio','Handheld','Facturación POS','Artículos','Propiedad artículo','Propiedad de artículo','Cargas XML','Compras','Código proveedor','Dinámicas','Diseños','Control de salidas','Contactos','Categorías','Bodegas','Lotes','Productos restringidos','Encuestas','Preguntas','Configuración','CXC','CXP','FMG','Dashboard POS','Riesgo de hurto','Análisis perecederos','Avisos','Notas Comercial Internos','Cierre de cajas','Envío por WhatsApp','Envío por correo','Cerrar sesión','Usuarios y permisos','Facturación interna']);
 const group=b=>b.getAttribute('aria-controls')==='article-menu-options';
 for(const b of menu.querySelectorAll('button')){
   if(group(b)){b.disabled=false;continue;}
   if(!allowed.has(name(b))){b.disabled=true;b.title='Pendiente de migración a SQL Server';}
 }
 for(const b of shell.querySelectorAll('[data-home-target]')){
   if(!allowed.has(b.dataset.homeTarget)){b.disabled=true;b.title='Pendiente de migración a SQL Server';}
 }
 const users=[...menu.querySelectorAll('button')].find(b=>name(b)==='Usuarios y permisos');
 const logout=[...menu.querySelectorAll('button')].find(b=>name(b)==='Cerrar sesión');
 if(users)users.disabled=true;
 if(logout){logout.disabled=false;logout.addEventListener('click',async e=>{e.preventDefault();e.stopImmediatePropagation();try{const r=await fetch('/api/auth/logout',{method:'POST',credentials:'same-origin'});if(!r.ok)throw Error('No se pudo cerrar la sesión');location.replace('/login');}catch(err){alert(err.message);}},true);}
 fetch('/api/auth/me',{cache:'no-store'}).then(r=>{if(!r.ok)throw Error('Sesión no disponible');return r.json();}).then(u=>{shell.dataset.businessName='POS365_DEV';shell.dataset.signedInUser=u.username||'';if(users)users.disabled=!u.admin;if(u.admin)window.sqlDirectoryLoad?.();}).catch(()=>{if(users)users.disabled=true;});
 const props=[...menu.querySelectorAll('button')].filter(b=>['Propiedad artículo','Propiedad de artículo'].includes(name(b))||['Propiedad artículo','Propiedad de artículo'].includes(b.textContent.trim()));
 for(const b of props){b.disabled=true;fetch('/api/auth/me',{cache:'no-store'}).then(r=>r.ok?r.json():null).then(u=>{b.disabled=!u?.admin;if(u?.admin)b.removeAttribute('title');}).catch(()=>{b.disabled=true;});}
 const btn=[...menu.querySelectorAll('button')].find(b=>name(b)==='Cargas XML');
 if(btn){btn.disabled=true;fetch('/api/auth/me',{cache:'no-store'}).then(r=>r.ok?r.json():null).then(u=>{btn.disabled=!u?.admin;}).catch(()=>{btn.disabled=true;});}
 const sqlModuleButtons=[...menu.querySelectorAll('button')].filter(b=>['Código proveedor','Dinámicas','Diseños','Control de salidas','CXP'].includes(name(b)));
 const sqlModuleShortcuts=[...shell.querySelectorAll('[data-home-target]')].filter(b=>['Código proveedor','Dinámicas','Diseños','Control de salidas','CXP','Compras','Cargas XML'].includes(b.dataset.homeTarget));
 for(const b of [...sqlModuleButtons,...sqlModuleShortcuts])b.disabled=true;
 fetch('/api/auth/me',{cache:'no-store'}).then(r=>r.ok?r.json():null).then(u=>{for(const b of [...sqlModuleButtons,...sqlModuleShortcuts]){b.disabled=!u?.admin;if(u?.admin)b.removeAttribute('title');}}).catch(()=>{});
 const purchaseBtn=[...menu.querySelectorAll('button')].find(b=>name(b)==='Compras');
 if(purchaseBtn){purchaseBtn.disabled=true;fetch('/api/auth/me',{cache:'no-store'}).then(r=>r.ok?r.json():null).then(u=>{purchaseBtn.disabled=!u?.admin;}).catch(()=>{purchaseBtn.disabled=true;});}
});
</script>'''+s[body_end:]
# Compras · Total XML and Diferencial beside Total factura, read only: the invoice total exactly as it came in
# the XML and Total XML − Total factura. Shown only when the purchase was loaded from an XML.
replace('<label>Total factura<input name="compraTotalFactura" readonly value="0.00"></label></div>',
 '<label>Total factura<input name="compraTotalFactura" readonly value="0.00"></label><label data-xml-total style="display:none">Total XML<input name="compraTotalXml" readonly tabindex="-1" value=""></label><label data-xml-total style="display:none">Diferencial<input name="compraDiferencial" readonly tabindex="-1" value=""></label></div>')
replace('function updatePurchaseChargeTotal(){',r"""function paintPurchaseXmlTotal(root,totals){
 const xmlField=root?.querySelector('[name=compraTotalXml]'),diffField=root?.querySelector('[name=compraDiferencial]');if(!xmlField||!diffField)return;
 const raw=totals?.total,xmlTotal=Number(raw),show=raw!=null&&String(raw).trim()!==''&&Number.isFinite(xmlTotal);
 for(const label of root.querySelectorAll('[data-xml-total]'))label.style.display=show?'':'none';
 if(!show){xmlField.value='';diffField.value='';diffField.style.color='';return;}
 const invoiceCents=Math.round(Number(root.querySelector('[name=compraTotalFactura]').value||0)*100),xmlCents=Math.round(xmlTotal*100),diff=xmlCents-invoiceCents;
 xmlField.value=(xmlCents/100).toFixed(2);diffField.value=(diff/100).toFixed(2);diffField.style.color=diff<0?'#c62828':diff>0?'#194632':'';
}
// The XML on screen, or the stored one while modifying a purchase (Modificación does not reload the XML).
function refreshPurchaseXmlTotal(){if(purchasesMain)paintPurchaseXmlTotal(purchasesMain,currentPurchaseXml?currentPurchaseXml.totals:purchaseModification?.record?.xmlDocument?.totals);}
// Every recalculation of the totals also refreshes Total XML and Diferencial.
function updatePurchaseChargeTotal(){updatePurchaseChargeTotalBase();refreshPurchaseXmlTotal();}
function updatePurchaseChargeTotalBase(){""")
# Consulta shows the stored purchase in its own copy of the screen.
replace("compraTotalFactura:Number(record.totalCents||0)/100,compraCargos:Number(record.otherChargesCents||0)/100})){put(name,value);}",
 "compraTotalFactura:Number(record.totalCents||0)/100,compraCargos:Number(record.otherChargesCents||0)/100})){put(name,value);}paintPurchaseXmlTotal(view,record.xmlDocument?.totals);")
replace('refreshXmlImportStatus=()=>{billing.disabled=','refreshXmlImportStatus=()=>{refreshPurchaseXmlTotal();billing.disabled=')
# Compras · an article marked Servicio (FMG, FMV, D, NC…) may go with a negative quantity in a purchase; the server
# checks the same rule and keeps the purchase total from going negative.
replace("if(!Number.isFinite(qty) || qty*direction<=0){throw new Error('L",
 "const serviceLine=!returning&&qty<0&&(product.details?.general||[]).some(f=>f[0]==='tipo'&&f[1]==='Servicio'&&f[2]===true);\nif(!Number.isFinite(qty) || qty===0 || (qty*direction<0&&!serviceLine)){throw new Error('L")
# …and such a line carries its subtotal, discount, IVA and total in negative, so its amounts are checked with that sign.
replace("!totals.every(k=>Number.isSafeInteger(result[k]) && result[k]*direction>=0)){throw new Error('L",
 "!totals.every(k=>Number.isSafeInteger(result[k]) && result[k]*(serviceLine?-1:direction)>=0)){throw new Error('L")
# Compras · a code typed on a line matches whatever its letter case ("d" finds D, "fmg" finds FMG), like the SQL search.
replace("if([product.code,product.barcode,...(product.codes || [])].includes(code)){return true;}",
 "const wanted=String(code).toLocaleUpperCase('es');if([product.code,product.barcode,...(product.codes || [])].some(c=>String(c??'').toLocaleUpperCase('es')===wanted)){return true;}")
replace("return providerCode===code && (!supplier","return providerCode.toLocaleUpperCase('es')===wanted && (!supplier")
# Compras · the Pedido field is shown as Marchamo (the saved field keeps its name compraPedido). On wide
# screens Vía and Marchamo share their four columns 42/58, so the longer word keeps a usable box.
replace('<label>Pedido<input name="compraPedido">','<label>Marchamo<input name="compraPedido">')
replace("['Pedido','compraPedido']","['Marchamo','compraPedido']")
# The note "Al procesar se actualiza la existencia…" moves to the bottom row, between the operation choices
# and the buttons, so F6 · Historial de movimientos sits right after F5.
replace('<small>Al procesar se actualiza la existencia de la bodega seleccionada.</small></div>',
 '</div><style>@media(min-width:1400px){#articulos-cedi .purchase-view>fieldset .purchase-fields>label:has([name=compraVia]){grid-column:13/17!important;width:calc(42% - 3px);justify-self:start}#articulos-cedi .purchase-view>fieldset .purchase-fields>label:has([name=compraPedido]){grid-column:13/17!important;width:calc(58% - 3px);justify-self:end}}#articulos-cedi .purchase-footer>small{font-size:11px;flex:1;text-align:center;min-width:200px}</style>')
replace('Exclusión</label></div><div class="actions"><button type="button" class="primary" data-purchase-process>',
 'Exclusión</label></div><small>Al procesar se actualiza la existencia de la bodega seleccionada.</small><div class="actions"><button type="button" class="primary" data-purchase-process>')
# Compras · Plantilla: the Excel the Plantilla button downloads (A Código as text, B Cantidad, C Costo S/IVA,
# D Costo C/IVA, E Descuento %, F Precio 1, and a short guide in H). Fixed dates, so the file only changes with its content.
def write_purchase_excel_template(path):
 import zipfile
 from xml.sax.saxutils import escape
 main='http://schemas.openxmlformats.org/spreadsheetml/2006/main';rel='http://schemas.openxmlformats.org/officeDocument/2006/relationships';pkg='http://schemas.openxmlformats.org/package/2006/relationships'
 head='<?xml version="1.0" encoding="UTF-8" standalone="yes"?>'
 cell=lambda ref,text,style=0:'<c r="'+ref+'" t="inlineStr"'+(' s="'+str(style)+'"' if style else '')+'><is><t>'+escape(text)+'</t></is></c>'
 titles=['Código','Cantidad','Costo S/IVA','Costo C/IVA','Descuento %','Precio 1']
 notes=['Cómo llenar la plantilla:','A Código y B Cantidad son obligatorios.','Llene solo un costo por fila: C Costo S/IVA o D Costo C/IVA.','E Descuento % y F Precio 1 son opcionales.','También sirve un Excel sin títulos con las columnas en este mismo orden.']
 rows='<row r="1">'+''.join(cell('ABCDEF'[i]+'1',t,1) for i,t in enumerate(titles))+cell('H1',notes[0],1)+'</row>'
 rows+=''.join('<row r="'+str(i+1)+'">'+cell('H'+str(i+1),n)+'</row>' for i,n in enumerate(notes) if i)
 parts={
  '[Content_Types].xml':head+'<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>',
  '_rels/.rels':head+'<Relationships xmlns="'+pkg+'"><Relationship Id="rId1" Type="'+rel+'/officeDocument" Target="xl/workbook.xml"/></Relationships>',
  'xl/workbook.xml':head+'<workbook xmlns="'+main+'" xmlns:r="'+rel+'"><sheets><sheet name="Compra" sheetId="1" r:id="rId1"/></sheets></workbook>',
  'xl/_rels/workbook.xml.rels':head+'<Relationships xmlns="'+pkg+'"><Relationship Id="rId1" Type="'+rel+'/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="'+rel+'/styles" Target="styles.xml"/></Relationships>',
  'xl/styles.xml':head+'<styleSheet xmlns="'+main+'"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="3"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1"/><xf numFmtId="49" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>',
  'xl/worksheets/sheet1.xml':head+'<worksheet xmlns="'+main+'"><sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><cols><col min="1" max="1" width="20" style="2" customWidth="1"/><col min="2" max="6" width="14" customWidth="1"/><col min="8" max="8" width="66" customWidth="1"/></cols><sheetData>'+rows+'</sheetData></worksheet>',
 }
 path.parent.mkdir(parents=True,exist_ok=True)
 with zipfile.ZipFile(path,'w',zipfile.ZIP_DEFLATED) as z:
  for name,text in parts.items():
   info=zipfile.ZipInfo(name,(2026,1,1,0,0,0));info.compress_type=zipfile.ZIP_DEFLATED
   z.writestr(info,text.encode('utf-8'))
if args.verify_main:
 out=root/'src/POS365.Local/wwwroot/pos-original.html'
 print('Validacion de anclajes SQL contra origin/main completada; no se modifico',out)
else:
 # Schema 45: the mail accounts are Gmail or Hotmail / Outlook.
 for old,new in [('Para Gmail, ingrese la contraseña de aplicación y pruebe la conexión. Guardar configuración conserva la conexión hasta que seleccione Quitar.','Gmail: escriba la contraseña de aplicación y pruebe la conexión. Hotmail / Outlook: pulse Conectar con Microsoft y escriba el código en la página de Microsoft. Puede guardar varias cuentas, Gmail y Hotmail juntas; cada una queda guardada hasta que seleccione Quitar.'),
                 ('Envío de documentos por Gmail','Envío de documentos por correo (Gmail o Hotmail)'),
                 ('Guarde una cuenta Gmail en Cuentas y selecciónela aquí.','Guarde una cuenta de correo (Gmail o Hotmail) en Cuentas y selecciónela aquí.'),
                 ('Enviar documento por Gmail','Enviar documento por correo'),
                 ('El envío por Gmail no respondió','El envío por correo no respondió'),
                 ('revise primero Enviados en Gmail','revise primero Enviados en su correo'),
                 ('Aceptado por Gmail no confirma lectura','Aceptado por el correo no confirma lectura'),
                 ("sent:'Aceptado por Gmail'","sent:'Aceptado por el correo'"),
                 ('Enviar por Gmail al procesar','Enviar por correo al procesar'),
                 # One tidy line: the check beside its words, "Cuenta" beside its list, all centered with the buttons.
                 ('<div class="actions" style="display:flex;gap:8px;flex-wrap:wrap;align-items:center"><label><input type="checkbox" data-mail-enabled> Habilitar envío</label><label>Cuenta<select data-mail-account></select></label>',
                  '<style>.document-mail-settings .mail-settings-row{display:flex;gap:8px 14px;flex-wrap:wrap;align-items:center}.document-mail-settings .mail-settings-row>label{display:inline-flex!important;flex-direction:row!important;align-items:center;gap:6px;margin:0!important;white-space:nowrap}.document-mail-settings .mail-settings-row>label>input[type=checkbox]{margin:0;width:auto}.document-mail-settings .mail-settings-row>label>select{width:auto!important;min-width:320px!important;max-width:100%}</style>'
                  '<div class="actions mail-settings-row"><label><input type="checkbox" data-mail-enabled>Habilitar envío</label><label>Cuenta<select data-mail-account></select></label>')]:
  assert old in s,old
  s=s.replace(old,new)
 # Compras · Código: any code of the article selects it, and the code as typed (or the code of the XML line, or the
 # code of the Excel row) is what the line shows and keeps as enteredCode for Consulta, Modificación and the PDF report.
 # When the purchase is processed the server keeps that code with the article (Código proveedor when it has none, never
 # a bar code; Código de barras or Otros códigos for the XML ones) and the message lists what it saved.
 for old,new in [("code:product.code || product.barcode,barcode:product.barcode,name:product.name",
                  "enteredCode:String(xmlSource?.providerCode||code||'').trim().slice(0,100),code:product.code || product.barcode,barcode:product.barcode,name:product.name"),
                 ("'Código':line.barcode||line.code,'Nombre':line.name","'Código':line.enteredCode||line.barcode||line.code,'Nombre':line.name"),
                 ("['Código',line.barcode||line.code]","['Código',line.enteredCode||line.barcode||line.code]"),
                 ("field('Código').value=row.dataset.xmlMatch!==undefined&&product?.code?product.code:source.providerCode;",
                  "field('Código').value=source.providerCode||(row.dataset.xmlMatch!==undefined&&product?.code?product.code:'');"),
                 ("const row=addPurchaseRow();row.querySelector('[aria-label=\"Código\"]').value=product.barcode||product.code;fillPurchaseProduct(row,false,product);row.dataset.quantitySource='units';",
                  "const row=addPurchaseRow();row.querySelector('[aria-label=\"Código\"]').value=String(source.code||product.barcode||product.code);fillPurchaseProduct(row,false,product);row.dataset.quantitySource='units';"),
                 ("' Códigos del XML: '","' Códigos: '")]:
  assert s.count(old)==1,(s.count(old),old[:80])
  s=s.replace(old,new)
 # Cargas XML · Buscar: emisor, receptor (name or cédula), consecutivo or clave; Enter or the Buscar button filters
 # the SQL list, and "Con fechas" also keeps only the documents whose Fecha is between the two dates. Limpiar
 # shows the most recent ones again.
 for old,new in [('<input type="file" accept=".xml,application/xml,text/xml" multiple hidden data-inbox-file></div>',
                  '<input type="file" accept=".xml,application/xml,text/xml" multiple hidden data-inbox-file></div>'
                  '<form class="xml-inbox-search" data-inbox-search style="display:flex;align-items:end;gap:10px;flex-wrap:wrap;margin-top:10px">'
                  '<label style="flex:1 1 320px;min-width:220px">Buscar<input type="search" data-inbox-q maxlength="100" placeholder="Emisor, receptor, cédula, consecutivo o clave" style="width:100%;box-sizing:border-box"></label>'
                  '<label style="display:inline-flex;align-items:center;gap:6px;white-space:nowrap"><input type="checkbox" data-inbox-use-dates checked>Con fechas</label>'
                  '<button type="submit">Buscar</button><button type="button" data-inbox-clear>Limpiar</button></form>'),
                  ("main.querySelector('[data-inbox-summary]').textContent=rows.length+' comprobantes SQL (máximo 500)';",
   "main.querySelector('[data-inbox-summary]').textContent=searching?(rows.length===0?'Sin comprobantes con esa búsqueda.':rows.length+(rows.length===1?' comprobante encontrado':' comprobantes encontrados')+(rows.length>=500?' (se muestran 500; afine la búsqueda).':'.')):rows.length+' comprobantes SQL (máximo 500)';"),
                 ("async function refreshSql(){try{rows=await api('/api/purchases/inbox/');page=0;renderSql();}catch(e){status.textContent=e.message;}}",
                  "const searchForm=main.querySelector('[data-inbox-search]'),searchText=main.querySelector('[data-inbox-q]'),searchDates=main.querySelector('[data-inbox-use-dates]');let searching=false;\n"
                  "function inboxQuery(){if(!searching)return '';const q=new URLSearchParams();const t=searchText.value.trim();if(t)q.set('q',t);if(searchDates.checked){if(from.value)q.set('from',from.value);if(to.value)q.set('to',to.value);}const text=q.toString();return text?'?'+text:'';}\n"
                  "async function refreshSql(){try{rows=await api('/api/purchases/inbox/'+inboxQuery());page=0;renderSql();}catch(e){status.textContent=e.message;}}\n"
                  "searchForm.onsubmit=e=>{e.preventDefault();if(searchDates.checked&&from.value&&to.value&&from.value>to.value){status.textContent='La fecha inicial no puede ser posterior a la final.';return;}searching=Boolean(searchText.value.trim())||searchDates.checked;refreshSql();};\n"
                  "main.querySelector('[data-inbox-clear]').onclick=()=>{searchText.value='';searching=false;refreshSql();searchText.focus();};")]:
  assert s.count(old)==1,(s.count(old),old[:80])
  s=s.replace(old,new)
 # Schema 56: a new article from a purchase XML gets no invented Código interno (the server saves it empty too);
 # the code of the XML stays as its Código proveedor and the person assigns the internal code in Artículos.
 for old,new in [("let next=Math.max(0,...xmlCatalogProducts().map(p=>/^\d+$/.test(p.code)?Number(p.code):0))+1;const code=String(next).padStart(5,'0'),id=",
                  "const code='',id="),
                 ("codes:[code,...(line.commercial||[]).filter(c=>c.code!==line.providerCode).map(c=>c.code)]",
                  "codes:(line.commercial||[]).filter(c=>c.code!==line.providerCode).map(c=>c.code)")]:
  assert s.count(old)==1,(s.count(old),old)
  s=s.replace(old,new)
 # Some suppliers (MOLINOS DE COSTA RICA) write amounts without the zero before the point (.165, .00), which the XML
 # decimal type of Hacienda allows; read them as 0.165 instead of refusing the XML as "Importe XML inválido".
 for old,new in [("function xmlFixed(value){if(/^-\d/.test(String(value)))return -xmlFixed(String(value).slice(1));const text=String(value??'0').trim();if(text.length>40||!/^\d+(?:\.\d+)?$/.test(text)){throw new Error('Importe XML inválido.');}",
                  "function xmlFixed(value){if(/^-[\d.]/.test(String(value)))return -xmlFixed(String(value).slice(1));let text=String(value??'0').trim();if(/^\.\d/.test(text))text='0'+text;if(/^\d+\.$/.test(text))text=text.slice(0,-1);if(text.length>40||!/^\d+(?:\.\d+)?$/.test(text)){throw new Error('Importe XML inválido.');}")]:
  assert s.count(old)==1,(s.count(old),old)
  s=s.replace(old,new)
 # Suppliers and manufacturers show only their name in every list and filter, never the consecutive of Contactos
 # (00001 · ...). The code is still typed in "Proveedor · Código" and kept in Contactos.
 for old,new in [("return c?c.code+' · '+c.name:id||'Sin asignar'","return c?c.name:id||'Sin asignar'"),
                 ("contact?(nameOnly?contact.name:contact.code+' · '+contact.name):","contact?contact.name:"),
                 ("manufacturerSearch.add(new Option(c.code+' · '+c.name,c.id))","manufacturerSearch.add(new Option(c.name,c.id))"),
                 ("supplier:contact?contact.code+' · '+contact.name:","supplier:contact?contact.name:"),
                 ("supplier:contact?[contact.code,contact.name].filter(Boolean).join(' · '):","supplier:contact?contact.name||contact.code:"),
                 ("select.append(new Option(supplier.code+' · '+supplier.name,id))","select.append(new Option(supplier.name,id))"),
                 ("manufacturer.add(new Option(c.code+' · '+c.name,c.id))","manufacturer.add(new Option(c.name,c.id))"),
                 ("manufacturer.add(new Option(c?c.code+' · '+c.name:manufacturerValue","manufacturer.add(new Option(c?c.name:manufacturerValue"),
                 ("option.textContent=contact.code+' · '+contact.name;articleSupplier","option.textContent=contact.name;articleSupplier"),
                 ("option.textContent=contact.code+' · '+contact.name;supplierSelect","option.textContent=contact.name;supplierSelect"),
                 ("input.add(new Option(c?c.code+' · '+c.name:String(value)","input.add(new Option(c?c.name:String(value)")]:
  assert s.count(old)==1,(s.count(old),old)
  s=s.replace(old,new)
 # Reenviar al correo in Consultar of Control de salidas, CXP and CXC (Compras and Devoluciones already have it in
 # place of Procesar): the mail panel in its own window, with the correos of Administración → Envío por correo for that
 # kind of document already written (CXC: the client's Correo). Nothing is sent until Enviar is pressed there.
 # Beside it, Imprimir with Vista previa (remembered in this browser): the same PDF, shown first in a window with
 # Imprimir when Vista previa is marked, or sent straight to the print window when it is not.
 for old,new in [("function documentMailPanel(parent,descriptor,address='',automatic=false){",
                  """async function documentPrint(descriptor,title,preview,group){
 const button=group?.querySelector('[data-doc-print]'),status=group?.querySelector('[data-doc-print-status]');if(button?.disabled)return;
 if(button)button.disabled=true;if(status)status.textContent='Preparando PDF…';
 try{
  const result=await documentServiceRequest('pos365-document-mail',{action:'pdf',...descriptor});
  const bytes=Uint8Array.from(atob(result.pdf),c=>c.charCodeAt(0)),url=URL.createObjectURL(new Blob([bytes],{type:'application/pdf'}));
  const printFrame=frame=>{try{frame.contentWindow.focus();frame.contentWindow.print();}catch{window.open(url,'_blank');}};
  if(preview){
   let d=document.getElementById('pos365-print-preview');
   if(!d){d=document.createElement('dialog');d.id='pos365-print-preview';d.className='cabys-dialog';d.style.cssText='width:min(900px,96vw);max-width:96vw;height:92vh;max-height:92vh;padding:12px;box-sizing:border-box;flex-direction:column;gap:8px';d.setAttribute('aria-labelledby','pos365-print-preview-title');
    d.innerHTML='<header style="display:flex;justify-content:space-between;align-items:center;gap:8px"><h3 id="pos365-print-preview-title" style="margin:0">Vista previa</h3><div style="display:flex;gap:6px"><button type="button" class="primary" data-preview-print>Imprimir</button><button type="button" data-preview-close>Cerrar</button></div></header><p data-preview-title style="margin:0;font-weight:600"></p><iframe data-preview-frame title="Vista previa del documento" style="flex:1;min-height:0;width:100%;border:1px solid #ccd8d0;border-radius:6px;background:#fff"></iframe>';
    d.querySelector('[data-preview-close]').onclick=()=>d.close();d.querySelector('[data-preview-print]').onclick=()=>printFrame(d.querySelector('[data-preview-frame]'));
    d.addEventListener('close',()=>{d.style.display='';const frame=d.querySelector('[data-preview-frame]'),old=frame.src;frame.src='about:blank';if(old.startsWith('blob:'))setTimeout(()=>URL.revokeObjectURL(old),1000);});
    (document.getElementById('articulos-cedi')||document.body).append(d);}
   d.querySelector('[data-preview-title]').textContent=title;d.querySelector('[data-preview-frame]').src=url;
   if(!d.open)d.showModal();d.style.display='flex';d.querySelector('[data-preview-print]').focus();if(status)status.textContent='';
  }else{
   const paper=document.createElement('iframe');paper.title='Impresión';paper.style.cssText='position:fixed;right:0;bottom:0;width:1px;height:1px;border:0;opacity:0';
   paper.onload=()=>setTimeout(()=>printFrame(paper),500);paper.src=url;document.body.append(paper);
   setTimeout(()=>{paper.remove();URL.revokeObjectURL(url);},600000);if(status)status.textContent='';
  }
 }catch(error){if(status)status.textContent=error.message||'No se pudo preparar el PDF.';}
 finally{if(button)button.disabled=false;}
}
function documentPrintControls(anchor,current){
 const box=document.createElement('span');box.dataset.docPrintGroup='';box.style.cssText='display:inline-flex;align-items:center;gap:6px;flex-wrap:wrap';
 box.innerHTML='<button type="button" data-doc-print>Imprimir</button><label style="display:inline-flex;flex-direction:row;align-items:center;gap:4px;margin:0;font-weight:normal;white-space:nowrap"><input type="checkbox" data-doc-print-preview style="width:auto;min-height:0;margin:0;display:inline-block">Vista previa</label><span data-doc-print-status role="status" style="font-size:12px"></span>';
 const check=box.querySelector('[data-doc-print-preview]');try{check.checked=localStorage.getItem('pos365.printPreview')==='1';}catch{}
 check.onchange=()=>{try{localStorage.setItem('pos365.printPreview',check.checked?'1':'0');}catch{}};
 box.querySelector('[data-doc-print]').onclick=()=>{const c=current();if(c)documentPrint(c.descriptor,c.title,check.checked,box);};
 anchor.after(box);return box;
}
async function documentMailResend(descriptor,title,address=''){
 let d=document.getElementById('pos365-mail-resend');
 if(!d){d=document.createElement('dialog');d.id='pos365-mail-resend';d.className='cabys-dialog';d.style.cssText='max-width:min(560px,94vw);width:560px';d.setAttribute('aria-labelledby','pos365-mail-resend-title');
  d.innerHTML='<header style="display:flex;justify-content:space-between;align-items:center;gap:8px"><h3 id="pos365-mail-resend-title" style="margin:0">Reenviar al correo</h3><button type="button" data-mail-resend-close>Cerrar</button></header><p data-mail-resend-detail style="margin:10px 0 0;font-weight:600"></p><div data-mail-resend-body></div>';
  d.querySelector('[data-mail-resend-close]').onclick=()=>d.close();(document.getElementById('articulos-cedi')||document.body).append(d);}
 d.querySelector('[data-mail-resend-detail]').textContent=title;const body=d.querySelector('[data-mail-resend-body]');body.replaceChildren();
 if(!String(address||'').trim()){try{const r=await fetch('/api/document-mail?suggest='+encodeURIComponent(descriptor.kind),{cache:'no-store'});if(r.ok)address=(await r.json()).address||'';}catch{}}
 const panel=documentMailPanel(body,descriptor,address||'',false);panel.box.style.borderTop='0';
 panel.box.querySelector('[data-mail-status]').textContent=address?'Revise los correos y pulse Enviar / consultar estado.':'Escriba el correo del destinatario y pulse Enviar / consultar estado.';
 if(!d.open)d.showModal();panel.box.querySelector('[data-mail-to]').focus();
}
function documentMailPanel(parent,descriptor,address='',automatic=false){"""),
                 ("installCashOutExports(panel);\n",
                  """installCashOutExports(panel);
// On a phone the form and Últimas 20 salidas go one under the other at their full height and the page scrolls; the
// fixed heights of the desktop layout made the form spill over the list.
if(!document.getElementById('pos365-cash-phone')){const st=document.createElement('style');st.id='pos365-cash-phone';st.textContent='@media (max-width:620px){#articulos-cedi #cedi-cash-out-preview{height:auto!important;max-height:none!important;overflow:visible!important}#articulos-cedi #cedi-cash-out-preview .cash-workspace{display:flex!important;flex-direction:column!important;flex:none!important;min-height:0!important;gap:16px!important}#articulos-cedi #cedi-cash-out-preview .cash-form{max-height:none!important;height:auto!important;overflow:visible!important;flex:none!important}#articulos-cedi #cedi-cash-out-preview .cash-recent{height:auto!important;overflow:visible!important;flex:none!important}#articulos-cedi #cedi-cash-out-preview .cash-recent-scroll{flex:none!important;max-height:none!important;overflow:visible!important}#articulos-cedi #cedi-cash-out-preview .cash-actions{flex-wrap:wrap!important}#articulos-cedi #cedi-cash-out-preview .cash-recent thead{display:none}#articulos-cedi #cedi-cash-out-preview .cash-recent table,#articulos-cedi #cedi-cash-out-preview .cash-recent tbody{display:block}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr[data-cash-recent-id]{display:grid;grid-template-columns:minmax(0,1fr) auto;gap:2px 12px;padding-top:10px}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr[data-cash-recent-id] td{display:block;padding:0 4px;overflow-wrap:normal;word-break:normal}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr[data-cash-recent-id] td:nth-child(1){grid-area:1/1;font-weight:600}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr[data-cash-recent-id] td:nth-child(5){grid-area:1/2;font-weight:600;text-align:right;white-space:nowrap}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr[data-cash-recent-id] td:nth-child(2){grid-area:2/1/3/3}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr[data-cash-recent-id] td:nth-child(4){grid-area:3/1;color:var(--cash-muted)}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr[data-cash-recent-id] td:nth-child(6){grid-area:3/2;text-align:right;color:var(--cash-muted)}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr[data-cash-recent-id] td:nth-child(3){grid-area:4/1/5/3;color:var(--cash-muted);overflow-wrap:anywhere}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr[data-cash-recent-id] td:nth-child(3)::before{content:"Documento: "}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr.cash-recent-detail{display:block}#articulos-cedi #cedi-cash-out-preview .cash-recent tbody tr.cash-recent-detail td{display:block}}';document.head.append(st);}
{const clear=panel.querySelector('[data-cash-clear]'),resend=document.createElement('button');resend.type='button';resend.textContent='Reenviar al correo';resend.hidden=true;resend.dataset.cashResend='';clear.after(resend);
 const current=()=>{const seq=panel.querySelector('[data-cash-sequence]').value.trim();return panel.querySelector('[name=cash-operation][value=consultar]').checked&&seq?cashOutEntries.find(r=>r.sequence===seq):null;};
 const print=documentPrintControls(resend,()=>{const r=current();return r&&{descriptor:{kind:'cash-out',id:r.sequence},title:'Salida '+r.sequence+' · '+(r.contactName||'')};});
 const sync=()=>{resend.hidden=print.hidden=!current();};sync();for(const type of ['change','input'])panel.addEventListener(type,sync);panel.addEventListener('click',()=>setTimeout(sync,0));
 resend.onclick=()=>{const r=current();if(r)documentMailResend({kind:'cash-out',id:r.sequence},'Salida '+r.sequence+' · '+(r.contactName||''));};}
"""),
                 ("recordSelect.onchange=()=>loadRecord(recordSelect.value);",
                  """recordSelect.onchange=()=>loadRecord(recordSelect.value);
{const reset=root.querySelector('[data-reset]'),resend=document.createElement('button');resend.type='button';resend.className='cursor-interaction';resend.textContent='Reenviar al correo';resend.hidden=true;resend.dataset.cxpResend='';reset.after(resend);
 const current=()=>mode==='consult'&&editingId?payments.find(p=>p.id===editingId):null;
 const print=documentPrintControls(resend,()=>{const p=current();return p&&{descriptor:{kind:'cxp-payment',id:p.id},title:'Pago CXP '+p.id+' · '+providerName(p.supplier)};});
 const sync=()=>{resend.hidden=print.hidden=!current();};sync();root.addEventListener('change',sync);root.addEventListener('click',()=>setTimeout(sync,0));
 resend.onclick=()=>{const p=current();if(p)documentMailResend({kind:'cxp-payment',id:p.id},'Pago CXP '+p.id+' · '+providerName(p.supplier));};}
"""),
                 (" q('[data-rx-preview]').onclick=()=>{if(chosen)preview(chosen);};",
                  """ q('[data-rx-preview]').onclick=()=>{if(chosen)preview(chosen);};
 {const clear=q('[data-rx-clear]'),resend=document.createElement('button');resend.type='button';resend.textContent='Reenviar al correo';resend.hidden=true;resend.dataset.rxResend='';clear.after(resend);
  const print=documentPrintControls(resend,()=>mode==='consulta'&&chosen?{descriptor:{kind:'cxc-receipt',id:chosen.id,version:chosen.version},title:'Recibo '+chosen.id+' · '+(chosen.clientName||'')}:null);
  const sync=()=>{resend.hidden=print.hidden=!(mode==='consulta'&&chosen);};sync();form.addEventListener('change',sync);main.addEventListener('click',()=>setTimeout(sync,0));
  resend.onclick=()=>{if(mode==='consulta'&&chosen)documentMailResend({kind:'cxc-receipt',id:chosen.id,version:chosen.version},'Recibo '+chosen.id+' · '+(chosen.clientName||''),chosen.email||'');};}""")]:
  assert s.count(old)==1,(s.count(old),old[:80])
  s=s.replace(old,new)
 # Compras · Bonif.: free units the supplier gives with a line. They enter stock with Cantidad and lower Costo S/IVA and
 # Costo C/IVA (line amounts / (Cantidad + Bonif.)); Subtotal, IVA and Total línea stay as the invoice charges them.
 # Saved as "bonus" in the line of the purchase or order (no new SQL column); the server adds it to the stock quantity.
 for old,new in [
  ('<col style="width:85px"><col style="width:70px"><col style="width:75px"><col style="width:90px">',
   '<col style="width:85px"><col style="width:70px"><col style="width:75px"><col style="width:90px"><col style="width:75px">'),
  ('<th>Cajas</th><th>Cantidad</th>',
   '<th>Cajas</th><th>Cantidad</th><th data-tooltip="Unidades de regalo del proveedor: entran al inventario con la cantidad y bajan el costo; el total de la línea no cambia">Bonif.</th>'),
  ("['Cantidad','number',false],","['Cantidad','number',false],['Bonif.','number',false],"),
  ("if(label==='Cantidad'){input.addEventListener('keydown',event=>{if(event.key==='Enter'){event.preventDefault();syncPurchaseQuantities(row,'units');const cost=row.querySelector('[aria-label=\"Costo C/IVA\"]');cost.focus();cost.select();}});}",
   # Enter in the grid moves down the same column (tbody handler); Bonif. only recalculates the line as it is typed.
   "if(label==='Cantidad'){input.addEventListener('keydown',event=>{if(event.key==='Enter'){event.preventDefault();syncPurchaseQuantities(row,'units');const cost=row.querySelector('[aria-label=\"Costo C/IVA\"]');cost.focus();cost.select();}});"
   "const bonusInput=row.querySelector('[aria-label=\"Bonif.\"]');bonusInput.setAttribute('data-tooltip','Bonif.: unidades de regalo. Entran al inventario y bajan el costo; el total de la línea no cambia');"
   "bonusInput.addEventListener('input',()=>updatePurchaseSubtotal(row));"
   # With Bonif., the cost cells show the lowered cost; while one is being edited it shows the invoice cost (per paid
   # unit), which is what is typed there, and leaving it shows the lowered cost again.
   "for(const label of ['Costo C/IVA','Costo S/IVA']){const editor=row.querySelector('[aria-label=\"'+label+'\"]');"
   "editor.addEventListener('focus',()=>{const q=Number(purchaseInputValue(row,'Cantidad')),b=Number(purchaseInputRaw(bonusInput))||0;if(purchaseDocumentKind==='return'||!(b>0)||!(q>0))return;const amount=Number(purchaseInputValue(row,label==='Costo C/IVA'?'Total línea':'Subtotal'));if(purchaseInputValue(row,'Total línea')===''||!Number.isFinite(amount))return;formatPurchaseNumber(editor,amount/q);editor.select();});"
   "editor.addEventListener('blur',()=>{if(Number(purchaseInputRaw(bonusInput))>0)updatePurchaseSubtotal(row);});}}"),
  ("const displayed=purchaseNetAmounts(result,quantity);",
   "const bonusInput=row.querySelector('[aria-label=\"Bonif.\"]');if(bonusInput){if(purchaseDocumentKind==='return'){if(!bonusInput.readOnly){bonusInput.readOnly=true;bonusInput.dataset.bonusLocked='1';}bonusInput.value='';}else if(bonusInput.dataset.bonusLocked){bonusInput.readOnly=false;delete bonusInput.dataset.bonusLocked;}}"
   "const units=Number(quantity)+(purchaseDocumentKind==='return'||!bonusInput?0:Math.max(0,Number(purchaseInputRaw(bonusInput))||0));"
   "const displayed=purchaseNetAmounts(result,units);"),
  ("const taxed=Number(quantity)!==0&&result?.totalCents!==null&&result?.totalCents!==undefined?(result.raw?Number(xmlFixed(result.raw.total))/1000000:result.totalCents/100)/quantity:null;",
   "const taxed=Number(units)!==0&&result?.totalCents!==null&&result?.totalCents!==undefined?(result.raw?Number(xmlFixed(result.raw.total))/1000000:result.totalCents/100)/units:null;"),
  ("updatePurchaseSubtotal(row);const qty=Number(amount('Cantidad'));const cost=amount('Precio lista s/IVA');",
   "updatePurchaseSubtotal(row);const qty=Number(amount('Cantidad'));const cost=amount('Precio lista s/IVA');"
   "const bonusRaw=returning?'':String(amount('Bonif.')).trim(),bonus=bonusRaw===''?0:Number(bonusRaw);"
   "if(!Number.isFinite(bonus)||bonus<0||bonus>1000000000)throw new Error('Línea '+item+': revisá la bonificación (Bonif.).');"
   "if(bonus>0&&!(qty>0))throw new Error('Línea '+item+': la bonificación (Bonif.) solo se usa con cantidad mayor que cero.');const units=qty+bonus;"),
  ("...result,netSubtotalCents:purchaseNetAmounts(result,qty).subtotalCents,unitNetCost:purchaseNetAmounts(result,qty).unitCost});",
   "...result,netSubtotalCents:purchaseNetAmounts(result,units).subtotalCents,unitNetCost:purchaseNetAmounts(result,units).unitCost,...(bonus>0?{bonus}:{})});"),
  ("const displayed=purchaseNetAmounts(result,line.quantity);if(line.netSubtotalCents",
   "if(line.bonus!==undefined&&(typeof line.bonus!=='number'||!Number.isFinite(line.bonus)||line.bonus<0)){fail('Una línea del historial de compras no es válida.');}"
   "const displayed=purchaseNetAmounts(result,purchaseLineUnits(line));if(line.netSubtotalCents"),
  ("'Cantidad':line.quantity,","'Cantidad':line.quantity,'Bonif.':line.bonus||'',"),
  ("'Costo C/IVA':line.quantity?Number(line.totalCents||0)/100/line.quantity:0",
   "'Costo C/IVA':purchaseLineUnits(line)?Number(line.totalCents||0)/100/purchaseLineUnits(line):0"),
  ("['Cantidad',String(line.quantity)],","['Cantidad',String(line.quantity)],['Bonif.',line.bonus?String(line.bonus):''],"),
  ("line.quantity,type==='Compra'?purchaseNetAmounts(line,line.quantity).unitCost:line.cost",
   "type==='Compra'?purchaseLineUnits(line):line.quantity,type==='Compra'?purchaseNetAmounts(line,purchaseLineUnits(line)).unitCost:line.cost"),
  ("[num(item.quantity)],[money(Math.round(purchaseNetAmounts(item,item.quantity).unitCost*100))],[money(Math.round(item.totalCents/item.quantity))],",
   "[num(item.quantity)],[money(Math.round(purchaseNetAmounts(item,purchaseLineUnits(item)).unitCost*100))],[money(Math.round(item.totalCents/purchaseLineUnits(item)))],"),
  ("'   |   Cajas: '+num(item.boxes)+","'   |   Cajas: '+num(item.boxes)+(item.bonus?'   |   Bonif.: '+num(item.bonus):'')+"),
  ("group.quantity+=line.quantity;group.net+=line.raw?Number(xmlFixed(line.raw.net)+xmlFixed(line.raw.oc))/1000000:purchaseNetAmounts(line,line.quantity).subtotalCents/100",
   "group.quantity+=purchaseLineUnits(line);group.net+=line.raw?Number(xmlFixed(line.raw.net)+xmlFixed(line.raw.oc))/1000000:purchaseNetAmounts(line,purchaseLineUnits(line)).subtotalCents/100"),
  ("isPurchaseReturn(purchase)?-line.quantity:line.quantity,{invoice:","isPurchaseReturn(purchase)?-line.quantity:purchaseLineUnits(line),{invoice:"),
  ("item.quantity+=factor*line.quantity;","item.quantity+=factor*purchaseLineUnits(line);"),
  ("function purchaseNetAmounts(result,quantity){",
   "// Units a purchase line puts in stock: Cantidad plus Bonif. (free units; only purchases have it).\nfunction purchaseLineUnits(line){return Number(line?.quantity||0)+Number(line?.bonus||0);}\nfunction purchaseNetAmounts(result,quantity){"),
 ]:
  assert s.count(old)==1,(s.count(old),old[:80])
  s=s.replace(old,new)
 out=root/'src/POS365.Local/wwwroot/pos-original.html';out.write_text(s,encoding='utf-8')
 write_purchase_excel_template(root/'src/POS365.Local/wwwroot/plantillas/Plantilla-compras-POS365.xlsx')
print('POS original conectado a consulta SQL:',out)
