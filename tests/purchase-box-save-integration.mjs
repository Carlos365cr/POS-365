import fs from 'node:fs';import assert from 'node:assert/strict';import vm from 'node:vm';
process.on('uncaughtException',e=>{console.error(e.name+': '+e.message);process.exit(1);});
const jsdomSource=fs.readFileSync('/Users/carlosxu/Documents/Codex/2026-11-09/realtime-voice-chat-2/work/jsdom.bundle.mjs','utf8').replace('_updateTheImageData(){','_updateTheImageData(){return;');const {JSDOM,VirtualConsole}=await import('data:text/javascript;base64,'+Buffer.from(jsdomSource).toString('base64'));
const errors=[],vc=new VirtualConsole();vc.on('jsdomError',e=>{if(e.type!=='not implemented'&&e.message!=='Could not parse CSS stylesheet')errors.push(e.detail?.stack||e.message);});const dom=new JSDOM(fs.readFileSync('work/cedi-current-inner.html','utf8'),{url:'https://pos.test',runScripts:'outside-only',pretendToBeVisual:true,virtualConsole:vc}),w=dom.window;
w.MessageChannel=MessageChannel;w.structuredClone=structuredClone;w.TextEncoder=TextEncoder;w.TextDecoder=TextDecoder;w.openai={setWidgetState:async()=>{}};w.matchMedia=()=>({matches:false,addEventListener(){},removeEventListener(){}});w.ResizeObserver=class{observe(){}disconnect(){}};w.Blob=Blob;w.Response=Response;w.DecompressionStream=DecompressionStream;w.CompressionStream=CompressionStream;w.lucide={createIcons(){}};w.confirm=()=>true;w.HTMLDialogElement.prototype.showModal=function(){this.open=true;};w.HTMLDialogElement.prototype.close=function(){this.open=false;this.dispatchEvent(new w.Event('close'));};
const settle=()=>new Promise(r=>setTimeout(r,30));let script=[...w.document.scripts].find(s=>s.textContent.includes('function saveTrialArticle(event)')).textContent;
script=script.replace('installInternalInvoiceModule();',`installInternalInvoiceModule();window.__realSave=persistPurchaseConfirmed;window.__setShared=()=>{sharedPurchaseStorage=true;};window.__box={cashOrigin(){captureContactsState=()=>({records:[{id:'supplier1',code:'S1',name:'Proveedor de prueba',cedula:'3101000123',status:'saved',active:true,supplier:true,fields:[]}]});refreshContactLinks();const menu=[...root.querySelectorAll('aside .menu-item')].find(b=>b.textContent==='Control de salidas');menu.click();const cash=root.querySelector('.cash-out-view');cash.querySelector('[data-cash-name]').focus();cash.querySelector('[data-lookup=name] [role=option]').click();cash.querySelector('[data-cash-purchases]').click();},seed(product){savedTrialProducts.clear();savedTrialProducts.set(product.barcode,product);xmlPendingArticles=[];trialCompletedSales=[];purchasesMain.hidden=false;purchaseModification=null;purchaseExclusion=null;purchasesMain.querySelector('[name="compraOperacion"]').checked=true;const row=purchasesMain.querySelector('.purchase-table tbody tr');row.dataset.articleKey=articleRecordKey(product);row.querySelector('[aria-label="Código"]').value=product.barcode;row.querySelector('[aria-label="Cant. x CJ"]').value='12';row.querySelector('[aria-label="Cantidad"]').value='48';row.dataset.quantitySource='units';return row;},xml(product){currentPurchaseXml={billingUnit:'unit',mapping:[product.id],rows:[{providerCode:'SUP1',name:product.name,quantity:48,cost:10,taxRate:0,gross:'480',discount:'0',net:'480',tax:'0',total:'480',originalOC:'0'}]};xmlPendingArticles=[product];savedTrialProducts.clear();const row=purchasesMain.querySelector('.purchase-table tbody tr');row.dataset.xmlIndex='0';delete row.dataset.articleKey;populateXmlPurchaseRow(row);return row;},mode(value){purchaseModification=value;},articles(fn){openArticlesFromPurchases=fn;},check(fn){checkPurchaseBoxStock=fn;},save(fn){persistPurchaseConfirmed=fn;}};`);
import {DatabaseSync} from 'node:sqlite';import {gzipSync} from 'node:zlib';
const source=fs.readFileSync('cloudflare/_worker.js','utf8').replace('import { connect } from "cloudflare:sockets";','const connect=()=>{};').replace('await verify(cookie(request,sessionCookie))',"({email:'carlosxu@dcasa-cr.com'})");
const worker=(await import('data:text/javascript;base64,'+Buffer.from(source).toString('base64'))).default,sql=new DatabaseSync(':memory:');let race=null;
const db={prepare(query){let args=[];return {query,bind(...a){args=a;return this;},async first(){return sql.prepare(query).get(...args)||null;},async all(){return {results:sql.prepare(query).all(...args)};},async run(){return {meta:sql.prepare(query).run(...args)};}};},async batch(items){if(race&&items.some(x=>x.query.startsWith('UPDATE cedi_head'))){race();race=null;}sql.exec('BEGIN');try{const results=[];for(const x of items)results.push(await x.run());sql.exec('COMMIT');return results;}catch(e){sql.exec('ROLLBACK');throw e;}}};
sql.exec('CREATE TABLE cedi_head(id INTEGER PRIMARY KEY,revision TEXT,parts INTEGER,author TEXT);CREATE TABLE cedi_parts(revision TEXT,part INTEGER,payload TEXT,PRIMARY KEY(revision,part));');
const product={id:'p1',barcode:'001',code:'A01',name:'Producto',details:{general:[['caja','12',null],['categoria1','X',null]]}};
const initial=()=>({products:[structuredClone(product)],sales:[],purchases:[{lines:[{barcode:'001'}]}]});let serial=0;
function seed(snapshot){sql.exec('DELETE FROM cedi_head;DELETE FROM cedi_parts;');const rev='base-'+(++serial);sql.prepare('INSERT INTO cedi_head VALUES(1,?,1,?)').run(rev,'qa');sql.prepare('INSERT INTO cedi_parts VALUES(?,0,?)').run(rev,gzipSync(JSON.stringify(snapshot)).toString('base64'));return rev;}
const request=(path,body)=>worker.fetch(new Request('https://test.local'+path,{method:'POST',headers:{Origin:'https://test.local','Content-Type':'application/json'},body:JSON.stringify(body)}),{DB:db});
async function save(snapshot,base,op={key:'p1',before:12,value:24}){const id=crypto.randomUUID(),payload=gzipSync(JSON.stringify(snapshot)).toString('base64');assert.equal((await request('/api/save',{base,id,count:1,changes:[{part:0,payload}]})).status,200);return request('/api/save',{base,id,count:1,finish:true,changes:1,boxSizeOp:op});}
const changed=()=>{const s=initial();s.products[0].details.general[0][1]='24';return s;};

let lostConfirmation=false,rejectUpload=false,saveRequests=0,committedId,problem;const confirmations=[];
const bridgeSource=fs.readFileSync('cloudflare/bridge.js','utf8');
const listeners=[];const host={postMessage(data,origin,ports){
 if(data.type==='pos365-article-box-check'){
  request('/api/article-box-eligibility',{key:data.key,identity:data.identity}).then(r=>r.json()).then(result=>{ports[0].postMessage(result);ports[0].close();}).catch(e=>{problem=e;ports[0].close();});return;
 }
 if(data.type==='cedi-trial-state-save')for(const handler of listeners)handler({source:frame.contentWindow,data});
}};
const frame={inert:false,contentWindow:{postMessage(data){if(data.type==='cedi-trial-state-saved')confirmations.push(data);w.dispatchEvent(new w.MessageEvent('message',{source:host,data}));}}};
const bridgeContext={console,Blob,Response,DecompressionStream,CompressionStream,AbortController,URL,URLSearchParams,crypto,atob,btoa,Uint8Array,
 setTimeout,clearTimeout,setInterval(){},location:{replace(){},reload(){}},document:{hidden:false,getElementById:()=>frame,addEventListener(){},createElement(tag){const el=w.document.createElement(tag);return el;},body:w.document.body},
 window:{addEventListener(type,fn){if(type==='message')listeners.push(fn);}},
 fetch:async(path,options={})=>{
  if(path==='/api/session-access')return Response.json({master:true,email:'carlosxu@dcasa-cr.com'});
  const body=options.body?JSON.parse(options.body):null;
  if(path==='/api/save'){
   saveRequests++;
   if(rejectUpload)return new Response('<html>Bad request</html>',{status:400});
   if(lostConfirmation&&body.finish){if(!committedId){const result=await request(path,body);assert.equal(result.status,200);committedId=body.id;}else assert.equal(body.id,committedId);return new Response('<html>Upstream unavailable</html>',{status:503});}
  }
  return worker.fetch(new Request('https://test.local'+path,{...options,headers:{Origin:'https://test.local','Content-Type':'application/json'}}),{DB:db});
 }
};
vm.createContext(bridgeContext);vm.runInContext(bridgeSource.slice(0,bridgeSource.indexOf("window.addEventListener('message', event=>{")),bridgeContext);
const readSaved=async()=>{const rows=sql.prepare('SELECT payload FROM cedi_parts WHERE revision=(SELECT revision FROM cedi_head) ORDER BY part').all();return JSON.parse((await import('node:zlib')).gunzipSync(Buffer.from(rows.map(r=>r.payload).join(''),'base64')).toString());};
const waitFor=async(fn)=>{for(let i=0;i<300&&!fn()&&!problem;i++)await settle();if(problem)throw problem;assert(fn(),'Operation did not finish: '+JSON.stringify({dialog:w.document.querySelector('.purchase-box-editor')?.textContent,status:w.document.querySelector('[data-purchase-status]')?.textContent,confirmations,saveRequests}));};
try{
 w.eval(script);await settle();Object.defineProperty(w,'parent',{value:host});w.__setShared();
 seed({products:[],xmlPendingArticles:[],sales:[],archive:'Preserve XML archive'});await vm.runInContext('loadShared()',bridgeContext);
 const api=w.__box,p={id:'xml-new',xmlOriginId:'xml-new',code:'00084',barcode:'',name:'Café XML de prueba',details:{general:[['caja','12',null]],costs:[],prices:[]}};
 api.cashOrigin();await settle();await vm.runInContext('queue',bridgeContext);api.seed(p);const row=api.xml(p),main=w.document.querySelector('.purchase-view');
 assert.equal(main.querySelector('[name=compraCredito]').value,'Contado');assert.equal(main.querySelector('[name=compraCredito]').disabled,true);assert.equal(main.querySelector('[name=compraProveedor]').value,'supplier1');
 const cell=row.querySelector('[aria-label="Cant. x CJ"]');
 const open=async()=>{cell.focus();cell.dispatchEvent(new w.KeyboardEvent('keydown',{key:'F8',bubbles:true,cancelable:true}));await waitFor(()=>{const d=w.document.querySelector('.purchase-box-editor');return d&&!d.querySelector('[data-accept]').disabled;});return w.document.querySelector('.purchase-box-editor');};
 let dialog=await open();assert.equal(dialog.querySelector('[data-quantity]').selectionStart,0);assert.equal(dialog.querySelector('[data-quantity]').selectionEnd,2);
 dialog.querySelector('[data-quantity]').value='24';dialog.querySelector('[data-accept]').click();await waitFor(()=>!dialog.isConnected);
 let saved=await readSaved();assert.equal(saved.xmlPendingArticles[0].details.general.find(f=>f[0]==='caja')[1],'24');assert.equal(saved.purchases.length,0);assert.equal(saved.cashOutEntries.length,0);assert.equal(w.document.activeElement,cell);assert.equal(Number(row.querySelector('[aria-label="Cantidad"]').value),48);assert.equal(Number(row.querySelector('[aria-label="Cajas"]').value),2);assert.equal(confirmations.at(-1).ok,true);assert.equal(frame.inert,false);
 // Commit succeeds but all POST acknowledgements are lost: confirm the exact head, without another document or forced reload.
 lostConfirmation=true;dialog=await open();dialog.querySelector('[data-quantity]').value='16';dialog.querySelector('[data-accept]').click();await waitFor(()=>!dialog.isConnected);
 saved=await readSaved();assert.equal(saved.xmlPendingArticles[0].details.general.find(f=>f[0]==='caja')[1],'16');assert.equal(saved.purchases.length,0);assert.equal(saved.cashOutEntries.length,0);assert.equal(confirmations.at(-1).ok,true);assert.equal(frame.inert,false);assert.equal(Number(row.querySelector('[aria-label="Cantidad"]').value),48);assert.equal(Number(row.querySelector('[aria-label="Cajas"]').value),3);
 // A definite rejection is never reported as saved; preserve the row and include the actual HTTP status.
 lostConfirmation=false;rejectUpload=true;dialog=await open();dialog.querySelector('[data-quantity]').value='48';dialog.querySelector('[data-accept]').click();await waitFor(()=>/HTTP 400/.test(dialog.textContent));
 assert.equal(confirmations.at(-1).ok,false);assert.equal((await readSaved()).xmlPendingArticles[0].details.general.find(f=>f[0]==='caja')[1],'16');assert.equal(Number(cell.value),16);assert.equal(Number(row.querySelector('[aria-label="Cantidad"]').value),48);assert.equal(dialog.querySelector('[data-back]').disabled,false);assert.equal(frame.inert,true);
 assert.deepEqual(errors,[]);assert(saveRequests>=5);console.log('PASS: F8 XML from Control de salidas through real bridge and SQLite worker; selected quantity, confirmed return, preserved XML units, lost acknowledgements recovered, rejected writes rolled back; no purchase/payment created.');
}finally{w.close();sql.close();}
