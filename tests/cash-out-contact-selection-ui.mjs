import fs from 'node:fs';
import assert from 'node:assert/strict';

const jsdomSource=fs.readFileSync('/Users/carlosxu/Documents/Codex/2026-11-09/realtime-voice-chat-2/work/jsdom.bundle.mjs','utf8').replace('_updateTheImageData(){','_updateTheImageData(){return;');
const {JSDOM,VirtualConsole}=await import('data:text/javascript;base64,'+Buffer.from(jsdomSource).toString('base64'));
const file=process.argv[2]||'work/cedi-current-inner.html';
process.on('uncaughtException',e=>{console.error(e.name+': '+e.message);process.exit(1);});
const errors=[],vc=new VirtualConsole();
vc.on('jsdomError',error=>{if(error.type!=='not implemented'&&error.message!=='Could not parse CSS stylesheet')errors.push(error.detail?.message||error.message);});
const dom=new JSDOM(fs.readFileSync(file,'utf8'),{url:'https://pos.test',runScripts:'outside-only',pretendToBeVisual:true,virtualConsole:vc}),w=dom.window;
Object.assign(w,{MessageChannel,structuredClone,TextEncoder,TextDecoder,Blob,Response,DecompressionStream,CompressionStream,openai:{setWidgetState:async()=>{}},matchMedia:()=>({matches:false,addEventListener(){},removeEventListener(){}}),ResizeObserver:class{observe(){}disconnect(){}},lucide:{createIcons(){}},confirm:()=>true});
w.postMessage=()=>{};
w.HTMLDialogElement.prototype.showModal=function(){this.open=true;};
w.HTMLDialogElement.prototype.close=function(){this.open=false;this.dispatchEvent(new w.Event('close'));};
const settle=()=>new Promise(resolve=>setTimeout(resolve,0));
const suppliers=[{id:'supplier-a',code:'A',name:'Alimentos Alfa',cedula:'3101000001',status:'saved',active:true,supplier:true,fields:[]},{id:'supplier-b',code:'B',name:'Distribuidora Belén',cedula:'3101000002',status:'saved',active:true,supplier:true,fields:[]}];
let script=[...w.document.scripts].find(s=>s.textContent.includes('function saveTrialArticle(event)')).textContent;
script=script.replace('installInternalInvoiceModule();',`installInternalInvoiceModule();window.__cashTest={seed(records){captureContactsState=()=>({records});cashOutContacts=records.map(c=>({id:c.id,name:c.name,cedula:c.cedula}));cashOutEntries=[];trialPurchases=[];savedCxpState=null;},entries:()=>cashOutEntries,save(){persistPurchaseConfirmed=async()=>{};},xlsx:buildCashOutXlsx,bind:bindCashOutForm};`);
const key=(field,value)=>field.dispatchEvent(new w.KeyboardEvent('keydown',{key:value,bubbles:true,cancelable:true}));
try{
 w.eval(script);await settle();w.__cashTest.seed(suppliers);
 const root=w.document.querySelector('#articulos-cedi');
 const menu=[...root.querySelectorAll('aside .menu-item')].find(item=>item.textContent==='Control de salidas');
 menu.click();const panel=root.querySelector('#cedi-cash-out-preview');
 const name=panel.querySelector('[data-cash-name]'),id=panel.querySelector('[data-cash-id]'),type=panel.querySelector('[data-cash-rubro]');
 const clear=()=>{panel.querySelector('[data-cash-clear]').click();};
 const expectSelected=(supplier,next)=>{
  assert.equal(name.value,supplier.name);assert.equal(id.value,supplier.cedula);assert.equal(panel.dataset.contactId,supplier.id);
  assert.equal(w.document.activeElement,next);
  for(const field of [name,id])assert.equal(field.getAttribute('aria-expanded'),'false','selection should close both contact lists');
  assert.equal(panel.querySelector('[data-cash-reference]').value,'BORRADOR-1','selection must preserve the exit draft');
  const cxp=panel.querySelector('[data-cash-cxp]');if(cxp)assert.equal(cxp.disabled,false,'the confirmed supplier must remain linked to CXP');
 };
 const keepDraft=()=>{panel.querySelector('[data-cash-reference]').value='BORRADOR-1';};
 // Browsing the unfiltered list must not require typing a query before Enter.
 for(const field of [name,id]){
  clear();keepDraft();field.focus();assert.equal(field.value,'');
  key(field,'ArrowDown');key(field,'ArrowUp');key(field,'ArrowDown');key(field,'Enter');
  expectSelected(suppliers[1],field===name?id:type);await settle();
 }
 // A mouse press must preserve input focus until click, including browsers that do not focus buttons.
 for(const kind of ['name','id']){
  clear();keepDraft();const field=kind==='name'?name:id;field.focus();
  const option=panel.querySelector('[data-results="'+kind+'"] [data-list]').children[1];
  const down=new w.MouseEvent('mousedown',{button:0,bubbles:true,cancelable:true});option.dispatchEvent(down);
  if(!down.defaultPrevented)field.blur(); // Native mouse focus behavior when buttons do not receive focus.
  await settle();assert.equal(panel.querySelector('[data-results="'+kind+'"]').hidden,false);
  option.dispatchEvent(new w.MouseEvent('mouseup',{button:0,bubbles:true}));option.click();
  expectSelected(suppliers[1],kind==='name'?id:type);await settle();
 }
 // Filtered name and cédula with separators resolve to the same central contact.
 for(const [field,query] of [[name,'belen'],[id,'3-101-000002']]){
  clear();keepDraft();field.focus();field.value=query;field.dispatchEvent(new w.Event('input',{bubbles:true}));key(field,'Enter');
  expectSelected(suppliers[1],field===name?id:type);await settle();
 }
 // Closing the list then Enter advances without silently changing the contact.
 name.focus();key(name,'Escape');key(name,'Enter');assert.equal(name.value,suppliers[1].name);assert.equal(id.value,suppliers[1].cedula);
 // Editing either side clears both the old association and its complementary value.
 id.focus();id.value='999';id.dispatchEvent(new w.Event('input',{bubbles:true}));
 assert.equal(name.value,'');assert.equal(panel.dataset.contactId,undefined);
 const cxp=panel.querySelector('[data-cash-cxp]');if(cxp)assert.equal(cxp.disabled,true,'editing the cédula must not reuse the previous supplier');
 key(id,'Enter');assert.equal(id.value,'999','manual unmatched contact data remains available');
 // Rubros: mouse and keyboard use the same fixed catalog and persist through edit/history.
 clear();type.focus();type.value='';type.dispatchEvent(new w.Event('input',{bubbles:true}));key(type,'ArrowDown');key(type,'Enter');assert.equal(type.value,'Pagos de facturas crédito');assert.equal(w.document.activeElement,panel.querySelector('[data-cash-type]'));
 type.focus();const general=[...panel.querySelectorAll('[data-cash-rubro-results] button')].find(b=>b.textContent==='Pagos general');general.click();assert.equal(type.value,'Pagos general');type.value='inventado';type.dispatchEvent(new w.Event('input',{bubbles:true}));key(type,'Enter');assert.equal(panel.querySelectorAll('[data-cash-rubro-results] button').length,0);assert.equal(type.value,'inventado');
 clear();name.value='Contacto manual';panel.querySelector('[data-cash-reference]').value='RUBRO-TEST';panel.querySelector('[data-cash-amount]').value='12.34';type.value='Pagos de facturas contado';w.__cashTest.save();panel.querySelector('[data-cash-save]').click();await settle();assert.equal(w.__cashTest.entries().length,1,panel.querySelector('[data-cash-status]').textContent);assert.equal(w.__cashTest.entries()[0].rubro,'Pagos de facturas contado');
 panel.querySelector('[name=cash-operation][value=modificar]').click();panel.querySelector('[data-cash-record-dialog] tbody button').click();assert.equal(type.value,'Pagos de facturas contado');type.value='Pagos general';panel.querySelector('[data-cash-save]').click();await settle();assert.equal(w.__cashTest.entries()[0].rubro,'Pagos general');assert.equal(w.__cashTest.entries()[0].history[0].rubro,'Pagos de facturas contado');
 const {default:Zip}=await import('/Users/carlosxu/.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/jszip/lib/index.js');w.JSZip=Zip;w.Uint8Array=Uint8Array;w.ArrayBuffer=ArrayBuffer;const workbook=await Zip.loadAsync(await w.__cashTest.xlsx(w.__cashTest.entries(),'paymentDate','2026-01-01','2026-12-31'));assert.match(await workbook.file('xl/worksheets/sheet1.xml').async('string'),/Pagos general/);assert.match(await workbook.file('xl/worksheets/sheet3.xml').async('string'),/Pagos de facturas contado/);
 assert.deepEqual(errors,[]);
 console.log('PASS cash contact name/cédula, blank-query arrows+Enter, mouse focus/click, accent and formatted-ID search, draft preservation, association invalidation and manual entry: '+file);
}finally{w.close();}
