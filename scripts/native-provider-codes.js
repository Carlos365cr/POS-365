function installTwinCodesModule(){
// Código proveedor: a Código proveedor may repeat only with a different supplier (each supplier keeps its own
// codes, and Artículos asks for the supplier before saving one). "Con repetición", the default, lists the
// codes used by two or more articles of different suppliers; "Sin repetición" lists the rest.
const button=document.createElement('button');button.type='button';button.className='menu-item cursor-interaction';button.textContent='Código proveedor';articleMenu.after(button);
const main=document.createElement('main');main.className='twin-codes-view';main.hidden=true;
main.innerHTML='<header><h2>Código proveedor</h2><p data-twin-count role="status"></p></header><div class="twin-code-filters">'+
 '<label>Tipo de códigos<select data-twin-filter="kind"><option value="repeated" selected>Con repetición</option><option value="single">Sin repetición</option></select></label>'+
 '<label>Buscar<input type="search" data-twin-filter="q" placeholder="Nombre del artículo o cualquier código"></label>'+
 '<label>Proveedor<select data-twin-filter="supplier"><option value="">Todos</option></select></label>'+
 '<label>Fabricante<select data-twin-filter="manufacturer"><option value="">Todos</option></select></label></div>'+
 '<div class="twin-codes-table-wrap"><table><colgroup><col style="width:14%"><col style="width:18%"><col style="width:14%"><col style="width:12%"><col style="width:17%"><col style="width:25%"></colgroup><thead><tr><th>Código proveedor</th><th>Proveedor</th><th>Fabricante</th><th>Código interno</th><th>Código de barras</th><th>Artículo</th></tr></thead><tbody></tbody></table></div>';
const style=document.createElement('style');style.textContent='#articulos-cedi .twin-codes-view:not([hidden]){display:flex;flex-direction:column;min-height:0;overflow:hidden;padding:12px}#articulos-cedi .twin-codes-view header{margin-bottom:12px}#articulos-cedi .twin-codes-view h2{font-size:20px;margin:0}#articulos-cedi .twin-codes-view p{font-size:12px;color:var(--ink);margin:4px 0 0}#articulos-cedi .twin-codes-table-wrap{flex:1;min-height:0;overflow:auto}#articulos-cedi .twin-codes-view table{width:100%;border-collapse:collapse;table-layout:fixed;font-size:12px}#articulos-cedi .twin-codes-view th{position:sticky;top:0;z-index:1;background:var(--soft);text-align:left;font-weight:500;padding:9px 7px;overflow-wrap:anywhere}#articulos-cedi .twin-codes-view td{padding:10px 7px;border-bottom:1px solid var(--line);overflow-wrap:anywhere;vertical-align:top}#articulos-cedi .twin-codes-view tr.twin-group-start td{border-top:2px solid var(--line)}#articulos-cedi .twin-code-filters{display:grid;grid-template-columns:minmax(0,.8fr) minmax(0,1.6fr) minmax(0,1fr) minmax(0,1fr);gap:10px;margin-bottom:12px;align-items:end}#articulos-cedi .twin-code-filters label{font-size:12px;min-width:0}#articulos-cedi .twin-code-filters input,#articulos-cedi .twin-code-filters select{width:100%;max-width:none;min-width:0;font-size:12px;padding:6px 8px;box-sizing:border-box}@media(max-width:640px){#articulos-cedi .twin-code-filters{grid-template-columns:1fr}}';root.append(style,main);
const q=s=>main.querySelector(s),count=q('[data-twin-count]');
const plain=v=>String(v??'').normalize('NFD').replace(/[̀-ͯ]/g,'').toLocaleLowerCase('es').trim();
const none=v=>!v||v==='Sin asignar';
let twinRows=[],twinParties=new Map(),twinLoading=false,twinLoaded=false;
const party=id=>{if(none(id))return '';const c=twinParties.get(id);return c?(c.code?c.code+' · ':'')+c.name:id;};
async function refreshTwin(){
 if(twinLoading)return;twinLoading=true;if(!twinLoaded)count.textContent='Consultando SQL…';
 try{
  const get=path=>fetch('/api/catalog/'+path,{cache:'no-store'}).then(async r=>{const d=await r.json().catch(()=>({}));if(!r.ok)throw Error(d.error||'HTTP '+r.status);return d.items||[];});
  const [items,parties]=await Promise.all([get('provider-codes'),get('suppliers').catch(()=>[])]);
  twinParties=new Map(parties.map(c=>[c.id,c]));
  // A code repeats when articles of two or more different suppliers use it (case and spaces ignored).
  const bySupplier=new Map();
  for(const p of items){const key=p.reference.toLocaleUpperCase('es');(bySupplier.get(key)||bySupplier.set(key,new Set()).get(key)).add(none(p.supplier)?'':p.supplier);}
  twinRows=items.map(p=>{const key=p.reference.toLocaleUpperCase('es');return {...p,key,repeated:bySupplier.get(key).size>1,supplierLabel:party(p.supplier)||'Sin asignar',manufacturerLabel:party(p.manufacturer),
   text:plain([p.name,p.code,p.barcode,p.reference,...p.codes].join(' '))};});
  twinLoaded=true;options();render();
 }catch(e){if(!twinLoaded){twinRows=[];render();}count.textContent='No se pudo consultar: '+e.message;}
 finally{twinLoading=false;}
}
function options(){
 for(const [name,field,flag] of [['supplier','supplier','supplier'],['manufacturer','manufacturer','manufacturer']]){
  const select=q('[data-twin-filter='+name+']'),old=select.value,ids=new Set();
  for(const [id,c] of twinParties)if(c[flag])ids.add(id);
  for(const r of twinRows)if(!none(r[field]))ids.add(r[field]);
  select.replaceChildren(new Option('Todos',''),new Option('Sin asignar','__none__'),...[...ids].map(id=>[id,party(id)]).sort((a,b)=>a[1].localeCompare(b[1],'es',{sensitivity:'base'})).map(([id,label])=>new Option(label,id)));
  if([...select.options].some(o=>o.value===old))select.value=old;
  window.sqlEnhanceCombo?.(select);
 }
}
function render(){
 const f=Object.fromEntries([...main.querySelectorAll('[data-twin-filter]')].map(el=>[el.dataset.twinFilter,el.value]));
 const words=plain(f.q).split(/\s+/).filter(Boolean),repeated=f.kind!=='single';
 const match=(value,want)=>!want||(want==='__none__'?none(value):value===want);
 const ofKind=twinRows.filter(r=>r.repeated===repeated);
 const rows=ofKind.filter(r=>match(r.supplier,f.supplier)&&match(r.manufacturer,f.manufacturer)&&words.every(w=>r.text.includes(w)));
 const body=q('tbody');body.replaceChildren();
 let previous=null;
 for(const data of rows.slice(0,2000)){
  const row=document.createElement('tr');if(repeated&&previous!==null&&data.key!==previous)row.className='twin-group-start';previous=data.key;
  for(const value of [data.reference,data.supplierLabel,data.manufacturerLabel,data.code,data.barcode,data.name]){const cell=document.createElement('td');cell.textContent=value;row.append(cell);}
  body.append(row);
 }
 if(!rows.length){const row=document.createElement('tr'),cell=document.createElement('td');cell.colSpan=6;
  cell.textContent=!twinLoaded?'':ofKind.length?'No hay artículos que coincidan con los filtros.':repeated?'No hay códigos proveedor repetidos con proveedores diferentes.':'No hay códigos proveedor sin repetición.';row.append(cell);body.append(row);}
 if(twinLoaded){
  const codes=new Set(rows.map(r=>r.key)).size;
  count.textContent=(repeated?codes+' códigos repetidos en '+rows.length+' artículos':rows.length+' artículos con código sin repetición')+(rows.length>2000?' (se muestran los primeros 2000; use los filtros)':'')+'.';
 }
}
for(const el of main.querySelectorAll('[data-twin-filter]'))el.addEventListener(el.tagName==='SELECT'?'change':'input',render);
q('[data-twin-filter=q]').addEventListener('keydown',event=>{if(event.key==='Enter')event.preventDefault();});
// Leaving for any other menu item (also the ones added after this module) hides this view and its highlight.
menu.addEventListener('click',event=>{const other=event.target.closest?.('.menu-item');if(!other||other===button)return;main.hidden=true;button.classList.remove('selected');button.removeAttribute('aria-current');},true);
button.onclick=()=>{showConfiguration(false);Array.from(root.children).filter(view=>view.tagName==='MAIN').forEach(view=>{view.hidden=view!==main;});menu.querySelectorAll('.menu-item').forEach(item=>{item.classList.remove('selected');item.removeAttribute('aria-current');});main.hidden=false;button.classList.add('selected');button.setAttribute('aria-current','page');refreshTwin();};
}
