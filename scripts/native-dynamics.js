// Main dynamics: SQL catalog adapter; no browser snapshot writes.
const sqlDynamicsProducts=new Map();
let sqlDynamicsLoading=false,sqlDynamicsSaving=false;
async function sqlModulesRequest(url,options={}){
 const r=await fetch(url,{cache:'no-store',...options});const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'Error SQL HTTP '+r.status);return data;
}
// extra: '&scope=dynamics' brings only the products that have a dynamic (Dinámicas); none, the whole catalog.
async function sqlModulesRead(extra=''){
 const products=[];
 for(let page=1;;page++){
  const data=await sqlModulesRequest('/api/catalog/modules?page='+page+'&size=2000'+extra);
  products.push(...data.items.map(p=>({...p,details:{general:p.general,prices:p.prices,promotions:p.promotions||{}}})));
  if(!data.hasMore)return products;
  if(page===100000)throw Error('El catálogo excede el límite de consulta.');
 }
}
// A dynamic switched off (here or in Artículos › Precios) keeps its discount or combo and its dates.
// This finds it whether it is on or off, so Dinámicas can list it as Desactivada and turn it back on.
function storedPromotion(product){
 const on=getSalePromotion(product);if(on)return {promotion:on,enabled:true};
 for(const type of ['scanner','scale']){
  const p=getSalePromotion({...product,details:{...product.details,promotions:{scannerEnabled:type==='scanner',scaleEnabled:type==='scale'}}});
  if(p && (p.start || p.end))return {promotion:p,enabled:false};
 }
 return null;
}
// Tells the other screens (Artículos) that this product changed, so they re-read it from SQL.
function announceProductChange(id){document.dispatchEvent(new CustomEvent('pos365:product-changed',{detail:{id,source:'dinamicas'}}));}
async function sqlPromotionState(product,type,enabled){
 const result=await sqlModulesRequest('/api/catalog/modules/'+encodeURIComponent(product.id)+'/promotion/state',{
  method:'PUT',headers:{'Content-Type':'application/json'},body:JSON.stringify({version:product.version,type,enabled})});
 return {...product,version:result.version,details:{...product.details,prices:result.prices,promotions:result.promotions}};
}
// Saving turns the dynamic on (a new dynamic, or new dates). keepOff: a dynamic the user switched off
// stays off when only its discount or combo changes; only the switch or new dates turn it back on.
async function sqlDynamicSave(product,{keepOff=false}={}){
 if(sqlDynamicsSaving)throw Error('Hay una dinámica guardándose.');
 const stored=storedPromotion(product);if(!stored)throw Error('Dinámica incompleta.');
 const p=stored.promotion;
 sqlDynamicsSaving=true;
 try{
  const result=await sqlModulesRequest('/api/catalog/modules/'+encodeURIComponent(product.id)+'/promotion',{
   method:'PUT',headers:{'Content-Type':'application/json'},
   body:JSON.stringify({version:product.version,type:p.type,start:p.start,end:p.end,discount:p.discount??null,units:p.units??null,unitPrice:p.unitPrice??null})});
  let saved={...product,version:result.version,details:{...product.details,prices:result.prices,promotions:result.promotions}};
  if(keepOff && !stored.enabled)saved=await sqlPromotionState(saved,p.type,false);
  announceProductChange(saved.id);
  return saved;
 }finally{sqlDynamicsSaving=false;}
}
async function sqlDynamicSwitch(product,type,enabled){
 if(sqlDynamicsSaving)throw Error('Hay una dinámica guardándose.');
 sqlDynamicsSaving=true;
 try{const saved=await sqlPromotionState(product,type,enabled);announceProductChange(saved.id);return saved;}
 finally{sqlDynamicsSaving=false;}
}
// Same filters as the original getDynamicsRows, plus the dynamics that are switched off.
function sqlDynamicsRows(products,filters,today){
 const rows=[];
 const normalize=value=>String(value ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLocaleLowerCase('es').trim();
 const names=normalize(filters.name).split(/\s+/).filter(Boolean);
 const code=normalize(filters.code);
 for(const product of products){
  if(filters.category3 && normalize(getProductCategory3(product))!==normalize(filters.category3))continue;
  if(names.length && !names.every(word=>normalize(product.name).includes(word)))continue;
  if(code && ![product.code,product.barcode,...(product.codes || [])].some(value=>normalize(value).includes(code)))continue;
  const stored=storedPromotion(product);if(!stored)continue;
  const promotion=stored.promotion;
  const dates=promotionState(true,promotion.start,promotion.end,today);
  const state=stored.enabled?dates:'off';
  if(filters.status && filters.status!=='all' && state!==filters.status)continue;
  if((filters.from || filters.to) && (!promotion.start || !promotion.end || promotion.end<promotion.start))continue;
  if(filters.from && promotion.end<filters.from)continue;
  if(filters.to && promotion.start>filters.to)continue;
  rows.push({product,promotion,state,dates,enabled:stored.enabled});
 }
 return rows.sort((a,b)=>(a.promotion.start || '').localeCompare(b.promotion.start || '') || String(a.product.code || a.product.barcode).localeCompare(String(b.product.code || b.product.barcode)));
}
async function sqlRefreshDynamics(){
 if(sqlDynamicsLoading)return;
 sqlDynamicsLoading=true;const add=dynamicsMain.querySelector('[data-dynamics-add]');if(add)add.disabled=true;
 dynamicsMain.querySelector('[data-dynamics-count]').textContent='Consultando dinámicas en SQL…';
 // Clear the previous list so an old state (e.g. before a change in Artículos) is never shown as current.
 dynamicsMain.querySelector('tbody').replaceChildren();
 try{
  const products=await sqlModulesRead('&scope=dynamics');sqlDynamicsProducts.clear();
  for(const p of products)sqlDynamicsProducts.set(p.id,p);renderDynamics();
 }catch(e){sqlDynamicsProducts.clear();renderDynamics();dynamicsMain.querySelector('[data-dynamics-count]').textContent=e.message;}
 finally{sqlDynamicsLoading=false;if(add)add.disabled=false;}
}
const dynamicsMenu=document.createElement('button');
dynamicsMenu.type='button';
dynamicsMenu.className='menu-item cursor-interaction';
dynamicsMenu.textContent='Dinámicas';
configurationMenu.before(dynamicsMenu);
const dynamicsMain=document.createElement('main');
dynamicsMain.hidden=true;
dynamicsMain.innerHTML='<h2>Dinámicas</h2><form class="dynamics-filters"><label>Buscar por nombre<input type="search" name="nombre" placeholder="Nombre del producto"></label><label>Buscar por código<input type="search" name="codigo" placeholder="Interno, barras o adicional"></label><label>Desde<input type="date" name="desde"></label><label>Hasta<input type="date" name="hasta"></label><label>Estado<select name="estado"><option value="all">Todos</option><option value="active">Vigente</option><option value="expired">Finalizado</option><option value="scheduled">Programado</option><option value="off">Desactivado</option></select></label><label>Categoría 3<select name="categoria3"><option value="">Todas</option></select></label><button type="submit">Buscar</button></form><small>Se muestran las promociones cuya vigencia coincide con el rango de fechas.</small><p data-dynamics-count aria-live="polite"></p><div class="dynamics-table-wrap"><table class="dynamics-table"><thead><tr><th scope="col">Código</th><th scope="col">Producto</th><th scope="col" data-tooltip="Precio 1 del artículo">Precio actual</th><th scope="col">Dinámica</th><th scope="col">Promoción</th><th scope="col">Inicio</th><th scope="col">Finalización</th><th scope="col">Estado</th><th scope="col">Fechas</th><th scope="col">Modificar dinámica</th></tr></thead><tbody></tbody></table></div><p data-dynamics-message aria-live="polite"></p>';
root.append(dynamicsMain);
const dynamicsFilters=dynamicsMain.querySelector('form');
const dynamicsDateDialog=document.createElement('dialog');
dynamicsDateDialog.className='cabys-dialog';
dynamicsDateDialog.setAttribute('aria-labelledby','dynamics-date-title');
dynamicsDateDialog.innerHTML='<header><h3 id="dynamics-date-title">Modificar fechas</h3><button type="button" data-cancel>Cancelar</button></header><p data-product></p><form><div class="grid"><label>Fecha de inicio<input type="date" name="inicio" required></label><label>Fecha de finalización<input type="date" name="fin" required></label></div><p role="alert" data-error></p><footer><button type="submit" class="primary">Guardar fechas</button></footer></form>';
dynamicsMain.append(dynamicsDateDialog);
const sqlDynamicNote=document.createElement('p');sqlDynamicNote.textContent='Las dinámicas se guardan en SQL y se aplican en Facturación POS (Precio 1). Avisos de vencimiento pendientes.';dynamicsMain.querySelector('h2').after(sqlDynamicNote);
let editingDynamic=null;
// The end date cannot be before the start, here and in Artículos › Precios: the calendar starts at the start date,
// and an earlier date typed by hand is moved to the start date.
function keepEndAfterStart(form){
 const start=form.elements.inicio,end=form.elements.fin;
 const sync=()=>{end.min=start.value||'';if(start.value&&end.value&&end.value<start.value)end.value=start.value;};
 start.addEventListener('change',sync);end.addEventListener('change',sync);
}
function openDynamicsDates(item){
editingDynamic={id:item.product.id,type:item.promotion.type};
dynamicsDateDialog.querySelector('[data-product]').textContent=(item.product.code || item.product.barcode)+' · '+item.product.name;
const fields=dynamicsDateDialog.querySelector('form').elements;
fields.inicio.value=item.promotion.start;fields.fin.value=item.promotion.end;fields.fin.min=item.promotion.start||'';
dynamicsDateDialog.querySelector('[data-error]').textContent='';
dynamicsDateDialog.showModal();fields.inicio.focus();
}
dynamicsDateDialog.querySelector('[data-cancel]').onclick=()=>dynamicsDateDialog.close();
keepEndAfterStart(dynamicsDateDialog.querySelector('form'));
dynamicsDateDialog.addEventListener('close',()=>{editingDynamic=null;});
dynamicsDateDialog.querySelector('form').onsubmit=async event=>{
event.preventDefault();
if(!editingDynamic){return;}
const product=sqlDynamicsProducts.get(editingDynamic.id);
const fields=dynamicsDateDialog.querySelector('form').elements;
try{
if(!product){throw new Error('El artículo ya no existe.');}
const updated=await sqlDynamicSave(withPromotionDates(product,editingDynamic.type,fields.inicio.value,fields.fin.value));
sqlDynamicsProducts.set(updated.id,updated);renderDynamics();
dynamicsDateDialog.close();
dynamicsMain.querySelector('[data-dynamics-message]').textContent='Fechas actualizadas para '+updated.name+'. La dinámica quedó activada.';
}catch(error){dynamicsDateDialog.querySelector('[data-error]').textContent=error.message;}
};
const dynamicsTermsDialog=document.createElement('dialog');
dynamicsTermsDialog.className='cabys-dialog';
dynamicsTermsDialog.setAttribute('aria-labelledby','dynamics-terms-title');
dynamicsTermsDialog.innerHTML='<header><h3 id="dynamics-terms-title">Modificar dinámica</h3><button type="button" data-cancel>Cancelar</button></header><p data-product></p><form novalidate><fieldset><legend data-kind></legend><div class="grid"><label>Precio actual · Precio 1<input name="actual" readonly></label><label data-scanner>Descuento (%)<input name="descuento" type="number" min="0" max="100" step="0.01"></label><label data-scale>Unid. por combo<input name="cantidad" type="number" min="1" step="1"></label><label data-scale>Precio por unidad<input name="precio" type="number" min="0" step="0.01"></label><label data-scanner>Precio final<input name="final" readonly></label><label data-scale>Precio del combo<input name="combo" readonly></label><label data-scale>Descuento por unidad (%)<input name="ahorro" readonly></label></div></fieldset><div class="grid" data-scale style="margin-top:10px"><label>Cantidad a probar<input name="prueba" type="number" min="1" step="1" value="3"></label><label>Total de la prueba<input name="totalPrueba" readonly></label></div><p data-dates></p><p role="alert" data-error></p><footer><button type="submit" class="primary">Guardar dinámica</button></footer></form>';
dynamicsMain.append(dynamicsTermsDialog);
let editingTerms=null;
function updateDynamicsTermsPreview(){
if(!editingTerms){return;}
const product=sqlDynamicsProducts.get(editingTerms.id);
if(!product){return;}
const fields=dynamicsTermsDialog.querySelector('form').elements;
for(const name of ['final','combo','ahorro','totalPrueba']){fields[name].value='—';}
try{
const updated=withPromotionTerms(product,editingTerms.type,{units:fields.cantidad.value,unitPrice:fields.precio.value,discount:fields.descuento.value});
const promotion=storedPromotion(updated).promotion;
const hasPrice=typeof product.price==='number' && product.price>0;
if(promotion.type==='scanner'){
fields.final.value=hasPrice?formatPosProductMoney(posPromotionPrice(product.price,promotion.discount,product.currency),product.currency):'Sin precio';
}else{
fields.combo.value=formatPosProductMoney(promotion.units*promotion.unitPrice,product.currency);
fields.ahorro.value=hasPrice?(Math.max(0,(1-promotion.unitPrice/product.price)*100)).toFixed(2)+'%':'—';
const units=Number(fields.prueba.value);
if(hasPrice && Number.isInteger(units) && units>0){fields.totalPrueba.value=formatPosProductMoney(calculateScaleTotal(units,promotion.units,promotion.unitPrice,product.price),product.currency);}
}
}catch(error){}
}
function openDynamicsTerms(item){
editingTerms={id:item.product.id,type:item.promotion.type,enabled:item.enabled};
dynamicsTermsDialog.querySelector('[data-product]').textContent=(item.product.code || item.product.barcode)+' · '+item.product.name;
dynamicsTermsDialog.querySelector('[data-kind]').textContent=item.promotion.type==='scanner'?'Venta escáner':'Venta escala';
dynamicsTermsDialog.querySelectorAll('[data-scanner]').forEach(node=>{node.hidden=item.promotion.type!=='scanner';});
dynamicsTermsDialog.querySelectorAll('[data-scale]').forEach(node=>{node.hidden=item.promotion.type!=='scale';});
const fields=dynamicsTermsDialog.querySelector('form').elements;
fields.actual.value=item.product.price>0?formatPosProductMoney(item.product.price,item.product.currency):'Sin precio';
fields.descuento.value=item.promotion.discount ?? '';
fields.cantidad.value=item.promotion.units ?? '';
fields.precio.value=item.promotion.unitPrice ?? '';
fields.prueba.value=item.promotion.units || 3;
dynamicsTermsDialog.querySelector('[data-dates]').textContent='Vigencia: '+(item.promotion.start || '—')+' al '+(item.promotion.end || '—');
dynamicsTermsDialog.querySelector('[data-error]').textContent='';
updateDynamicsTermsPreview();dynamicsTermsDialog.showModal();
fields[item.promotion.type==='scanner'?'descuento':'cantidad'].focus();
}
dynamicsTermsDialog.querySelector('form').addEventListener('input',updateDynamicsTermsPreview);
dynamicsTermsDialog.querySelector('[data-cancel]').onclick=()=>dynamicsTermsDialog.close();
dynamicsTermsDialog.addEventListener('close',()=>{editingTerms=null;});
dynamicsTermsDialog.querySelector('form').onsubmit=async event=>{
event.preventDefault();if(!editingTerms){return;}
const fields=dynamicsTermsDialog.querySelector('form').elements;
try{
const product=sqlDynamicsProducts.get(editingTerms.id);
if(!product){throw new Error('El artículo ya no existe.');}
const updated=await sqlDynamicSave(withPromotionTerms(product,editingTerms.type,{units:fields.cantidad.value,unitPrice:fields.precio.value,discount:fields.descuento.value}),{keepOff:editingTerms.enabled===false});
sqlDynamicsProducts.set(updated.id,updated);renderDynamics();
dynamicsTermsDialog.close();dynamicsMain.querySelector('[data-dynamics-message]').textContent='Dinámica actualizada para '+updated.name+'.';
}catch(error){dynamicsTermsDialog.querySelector('[data-error]').textContent=error.message;}
};
function installDynamicsAddModule(){
// Explicit local actions work inside the sandbox without native form submission.
function bindForm(target){
target.noValidate=true;
const button=target.querySelector('button[type="submit"]');
if(button){button.type='button';button.onclick=event=>target.onsubmit(event);}
target.addEventListener('keydown',event=>{if(event.key==='Enter' && !event.isComposing && event.target.tagName==='INPUT'){event.preventDefault();event.stopPropagation();if(!event.repeat){target.onsubmit(event);}}});
}
for(const target of [dynamicsFilters,dynamicsDateDialog.querySelector('form'),dynamicsTermsDialog.querySelector('form')]){bindForm(target);}
const add=document.createElement('button');add.type='button';add.className='primary';add.textContent='Agregar producto';add.dataset.dynamicsAdd='';dynamicsMain.querySelector('h2').after(add);
add.style.margin='8px 0';
const dialog=document.createElement('dialog');dialog.className='cabys-dialog';dialog.setAttribute('aria-labelledby','dynamics-add-title');
dialog.innerHTML='<header><h3 id="dynamics-add-title">Agregar producto a una dinámica</h3><button type="button" data-cancel>Cancelar</button></header><form novalidate><div style="display:flex;gap:8px;align-items:end"><label style="flex:1">Buscar producto<input type="search" name="busqueda" placeholder="Cualquier código o nombre"></label><button type="button" data-pick>Buscar</button></div><small data-matches aria-live="polite"></small><label>Producto<input name="productoNombre" readonly placeholder="Buscá y seleccioná un producto"></label><input type="hidden" name="producto"><p data-note></p><div class="grid"><label>Precio actual · Precio 1<input name="actual" readonly></label><label>Tipo de dinámica<select name="tipo"><option value="scanner">Venta escáner</option><option value="scale">Venta escala</option></select></label><label data-scanner>Descuento (%)<input name="descuento" inputmode="decimal" type="number" min="0" max="100" step="0.01"></label><label data-scale>Unid. por combo<input name="unidades" type="number" min="1" step="1"></label><label data-scale>Precio por unidad<input name="precio" type="number" min="0" step="0.01"></label><label data-scanner>Precio final<input name="final" readonly></label><label data-scale>Precio del combo<input name="combo" readonly></label><label>Fecha de inicio<input type="date" name="inicio"></label><label>Fecha de finalización<input type="date" name="fin"></label></div><p data-state role="status"></p><p data-error role="alert"></p><footer><button type="submit" class="primary">Guardar dinámica</button></footer></form>';
dynamicsMain.append(dialog);
const target=dialog.querySelector('form');const fields=target.elements;
// Search in SQL (only the dynamics are loaded on this screen): a code typed or scanned in full (internal,
// barcode, extra code or supplier reference) is chosen at once and shown in Producto; a name opens a medium
// picker window listing the matching products. The chosen product is then read in full from SQL.
let searchSequence=0,searchTimer=0,chosenSequence=0;
const fullProduct=p=>({...p,details:{general:p.general,prices:p.prices,promotions:p.promotions||{}}});
async function loadProduct(id){
const cached=sqlDynamicsProducts.get(id);if(cached){return cached;}
const data=await sqlModulesRequest('/api/catalog/modules?id='+encodeURIComponent(id));
if(!data.items?.length){throw new Error('El artículo ya no existe.');}
const product=fullProduct(data.items[0]);sqlDynamicsProducts.set(product.id,product);return product;
}
async function findProducts(text){
const query=String(text ?? '').trim();
if(!query){return {query,exact:[],matches:[],found:0,more:false};}
const data=await sqlModulesRequest('/api/catalog/products?'+new URLSearchParams({q:query,page:'1'}));
const items=data.items || [];
return {query,exact:items.filter(item=>item.exact),matches:items,found:items.length,more:data.hasMore===true};
}
async function setProduct(item){
const sequence=++chosenSequence;
fields.producto.value='';fields.productoNombre.value=item?(item.code || item.barcode)+' · '+item.name:'';
if(!item){preview();return null;}
try{
const product=await loadProduct(item.id);if(sequence!==chosenSequence){return null;}
fields.producto.value=product.id;preview();return product;
}catch(error){if(sequence===chosenSequence){dialog.querySelector('[data-matches]').textContent=error.message;preview();}return null;}
}
async function chooseProduct(item){
const product=await setProduct(item);if(!product){return;}
dialog.querySelector('[data-matches]').textContent='';
fields[fields.tipo.value==='scanner'?'descuento':'unidades'].focus();
}
async function search(){
const sequence=++searchSequence;const message=dialog.querySelector('[data-matches]');
if(!fields.busqueda.value.trim()){setProduct(null);message.textContent='Escribí el código o parte del nombre.';return;}
message.textContent='Buscando en SQL…';
let result;
try{result=await findProducts(fields.busqueda.value);}catch(error){if(sequence===searchSequence){message.textContent=error.message;}return;}
if(sequence!==searchSequence){return;}
const {exact,matches,found,more}=result;
// A code typed or scanned in full wins over products whose names merely contain it.
if(exact.length===1){await setProduct(exact[0]);message.textContent='Código encontrado.';return;}
if(!exact.length && found===1){await setProduct(matches[0]);message.textContent='1 producto encontrado.';return;}
setProduct(null);
message.textContent=!found?'No se encontró ningún producto con ese código o nombre.':
 (exact.length>1?exact.length+' productos tienen ese mismo código':(more?'Más de '+found:found)+' productos parecidos')+'. Presioná Enter o Buscar para elegir uno.';
}
const picker=document.createElement('dialog');picker.className='cabys-dialog';picker.setAttribute('aria-labelledby','dynamics-pick-title');picker.style.width='min(640px,92vw)';
picker.innerHTML='<header><h3 id="dynamics-pick-title">Seleccionar producto</h3><button type="button" data-cancel>Cancelar</button></header><label>Buscar por nombre o código<input type="search" data-pick-query placeholder="Nombre o código"></label><small data-pick-count aria-live="polite"></small><div data-pick-list role="listbox" aria-label="Productos parecidos" style="max-height:min(360px,55vh);overflow:auto;border:1px solid var(--line,#d9dee3);border-radius:6px;margin-top:6px"></div>';
dynamicsMain.append(picker);
const pickQuery=picker.querySelector('[data-pick-query]'),pickList=picker.querySelector('[data-pick-list]');
let pickSequence=0,pickTimer=0;
async function renderPicker(){
const sequence=++pickSequence;const count=picker.querySelector('[data-pick-count]');
if(!pickQuery.value.trim()){pickList.replaceChildren();count.textContent='Escribí el nombre o parte del código.';return;}
count.textContent='Buscando en SQL…';
let result;
try{result=await findProducts(pickQuery.value);}catch(error){if(sequence===pickSequence){pickList.replaceChildren();count.textContent=error.message;}return;}
if(sequence!==pickSequence){return;}
const {exact,matches,more}=result;const shown=exact.length?exact:matches;const total=shown.length;
pickList.replaceChildren();
count.textContent=!total?'No hay productos parecidos.':
 total+(total===1?' producto':' productos')+(more && !exact.length?'; se muestran los primeros '+total+'. Escribí más para refinar.':'');
for(const product of shown){
const item=document.createElement('button');item.type='button';item.setAttribute('role','option');
item.style.cssText='display:flex;justify-content:space-between;align-items:center;gap:10px;width:100%;min-height:0;margin:0;padding:7px 10px;border:0;border-bottom:1px solid var(--line,#eef0f2);border-radius:0;background:none;color:inherit;text-align:left;font:inherit;cursor:pointer';
const label=document.createElement('span');const name=document.createElement('strong');name.textContent=product.name;
const code=document.createElement('small');code.style.cssText='display:block;color:#55606b';code.textContent=product.code || product.barcode;label.append(name,code);
const price=document.createElement('span');price.style.whiteSpace='nowrap';price.textContent=typeof product.price==='number'?formatPosProductMoney(product.price,product.currency):'Sin precio';
item.append(label,price);item.onclick=()=>{picker.close();chooseProduct(product);};pickList.append(item);
}
}
async function openPicker(){
pickQuery.value=fields.busqueda.value.trim();picker.showModal();pickQuery.focus();await renderPicker();
const first=pickList.querySelector('button');if(pickQuery.value && first && picker.open){first.focus();}
}
function preview(){
const product=sqlDynamicsProducts.get(fields.producto.value);const scanner=fields.tipo.value==='scanner';
dialog.querySelectorAll('[data-scanner]').forEach(element=>{element.hidden=!scanner;});dialog.querySelectorAll('[data-scale]').forEach(element=>{element.hidden=scanner;});
fields.actual.value=product && product.price!==null?formatPosProductMoney(product.price,product.currency):'Sin precio';
fields.final.value='';fields.combo.value='';
dialog.querySelector('[data-note]').textContent=product && storedPromotion(product)?'Este artículo ya tiene una dinámica. Guardar reemplazará sus condiciones; solo una puede estar habilitada.':'';
if(product){
const discount=Number(fields.descuento.value),units=Number(fields.unidades.value),price=Number(fields.precio.value);
if(scanner && product.price!==null && fields.descuento.value!=='' && Number.isFinite(discount) && discount>=0 && discount<=100){fields.final.value=formatPosProductMoney(posPromotionPrice(product.price,discount,product.currency),product.currency);}
if(!scanner && Number.isInteger(units) && units>0 && fields.precio.value!=='' && Number.isFinite(price) && price>=0){fields.combo.value=formatPosProductMoney(units*price,product.currency);}
}
const state=promotionState(true,fields.inicio.value,fields.fin.value);dialog.querySelector('[data-state]').textContent=state==='active'?'Vigente · Activada':'Desactivada · '+(promotionMessages[state] || 'Revisá las fechas.');
}
add.onclick=()=>{
target.reset();fields.inicio.value=costaRicaDay();fields.fin.value=costaRicaDay();fields.unidades.value='2';fields.descuento.value='';dialog.querySelector('[data-error]').textContent='';search();dialog.showModal();fields.busqueda.focus();
};
fields.busqueda.addEventListener('input',()=>{clearTimeout(searchTimer);searchTimer=setTimeout(search,300);});target.addEventListener('input',preview);target.addEventListener('change',preview);
// Handled on the field itself so the form-level Enter (which saves) never sees it: Enter, or a
// scanner's trailing Enter, takes an exact code at once; otherwise it opens the picker window.
fields.busqueda.addEventListener('keydown',async event=>{
if(event.key!=='Enter' || event.isComposing){return;}
event.preventDefault();event.stopPropagation();clearTimeout(searchTimer);await search();
const product=sqlDynamicsProducts.get(fields.producto.value);
if(product){chooseProduct(product);}else if(fields.busqueda.value.trim()){openPicker();}
});
dialog.querySelector('[data-pick]').onclick=openPicker;
pickQuery.addEventListener('input',()=>{clearTimeout(pickTimer);pickTimer=setTimeout(renderPicker,300);});
pickQuery.addEventListener('keydown',event=>{
if(event.key==='Enter' && !event.isComposing){event.preventDefault();event.stopPropagation();const items=pickList.querySelectorAll('button');if(items.length===1){items[0].click();}else{items[0]?.focus();}}
else if(event.key==='ArrowDown'){event.preventDefault();pickList.querySelector('button')?.focus();}
});
pickList.addEventListener('keydown',event=>{
const items=[...pickList.querySelectorAll('button')];const index=items.indexOf(document.activeElement);
if(event.key==='ArrowDown'){event.preventDefault();items[Math.min(index+1,items.length-1)]?.focus();}
else if(event.key==='ArrowUp'){event.preventDefault();(index<=0?pickQuery:items[index-1]).focus();}
});
picker.querySelector('[data-cancel]').onclick=()=>picker.close();
dialog.querySelector('[data-cancel]').onclick=()=>dialog.close();
target.onsubmit=async event=>{
event.preventDefault();dialog.querySelector('[data-error]').textContent='';
try{
const product=sqlDynamicsProducts.get(fields.producto.value);if(!product){throw new Error('Seleccioná un producto guardado.');}
const type=fields.tipo.value;if(!['scanner','scale'].includes(type)){throw new Error('Seleccioná un tipo de dinámica.');}
let updated=withPromotionDates(product,type,fields.inicio.value,fields.fin.value);
updated=withPromotionTerms(updated,type,{discount:fields.descuento.value,units:fields.unidades.value,unitPrice:fields.precio.value});
updated={...updated,details:{...updated.details,promotions:{scannerEnabled:type==='scanner',scaleEnabled:type==='scale'}}};
updated=await sqlDynamicSave(updated);
sqlDynamicsProducts.set(updated.id,updated);renderDynamics();dialog.close();
dynamicsMain.querySelector('[data-dynamics-message]').textContent='Dinámica guardada y activada para '+updated.name+'. Se aplica en Facturación POS dentro de sus fechas.';
}catch(error){dialog.querySelector('[data-error]').textContent=error.message;}
};
keepEndAfterStart(target);
bindForm(target);
}

function renderDynamics(){
const categorySelect=dynamicsFilters.elements.categoria3;
const selectedCategory=categorySelect.value;
const categories=Array.from(new Set(Array.from(sqlDynamicsProducts.values()).map(getProductCategory3))).sort((a,b)=>a.localeCompare(b,'es'));
categorySelect.replaceChildren();
const allCategories=document.createElement('option');allCategories.value='';allCategories.textContent='Todas';categorySelect.append(allCategories);
for(const category of categories){const option=document.createElement('option');option.value=category;option.textContent=category;categorySelect.append(option);}
categorySelect.value=categories.includes(selectedCategory)?selectedCategory:'';
const from=dynamicsFilters.elements.desde.value;
const to=dynamicsFilters.elements.hasta.value;
const body=dynamicsMain.querySelector('tbody');body.replaceChildren();
if(from && to && from>to){dynamicsMain.querySelector('[data-dynamics-count]').textContent='La fecha Hasta debe ser igual o posterior a Desde.';return;}
const rows=sqlDynamicsRows(Array.from(sqlDynamicsProducts.values()),{from,to,status:dynamicsFilters.elements.estado.value,name:dynamicsFilters.elements.nombre.value,code:dynamicsFilters.elements.codigo.value,category3:dynamicsFilters.elements.categoria3.value},costaRicaDay());
const date=value=>value?value.split('-').reverse().join('/'):'—';
const labels={active:'Vigente',expired:'Finalizado',scheduled:'Programado',incomplete:'Sin fechas',invalid:'Fechas inválidas'};
for(const item of rows){
const row=document.createElement('tr');
const condition=item.promotion.type==='scanner'?item.promotion.discount.toLocaleString('es-CR',{maximumFractionDigits:2})+'% de descuento':item.promotion.units+' por '+formatPosProductMoney(item.promotion.units*item.promotion.unitPrice,item.product.currency);
const currentPrice=typeof item.product.price==='number' && item.product.price>0?formatPosProductMoney(item.product.price,item.product.currency):'Sin precio';
for(const value of [item.product.code || item.product.barcode,item.product.name,currentPrice,item.promotion.type==='scanner'?'Venta escáner':'Venta escala',condition,date(item.promotion.start),date(item.promotion.end),item.enabled?(labels[item.dates] || item.dates):'Desactivada'+(item.dates==='active'?' (vigente)':'')]){const cell=document.createElement('td');cell.textContent=value;row.append(cell);}
row.lastElementChild.dataset.state=item.state;
// Same Activada/Desactivada switch as Artículos › Precios. Switched off, the dynamic does not apply
// even within its dates, until it is switched on again or its dates are changed.
const toggle=document.createElement('button');toggle.type='button';toggle.className='status-switch cursor-interaction';toggle.setAttribute('role','switch');
toggle.setAttribute('aria-checked',String(item.enabled));toggle.setAttribute('aria-label',(item.enabled?'Desactivar':'Activar')+' dinámica de '+item.product.name);
toggle.style.cssText='display:flex;margin-top:4px';
toggle.innerHTML='<span class="switch-track" aria-hidden="true"></span><span class="switch-label"></span>';toggle.querySelector('.switch-label').textContent=item.enabled?'Activada':'Desactivada';
toggle.onclick=async()=>{
 const message=dynamicsMain.querySelector('[data-dynamics-message]');
 if(!item.enabled&&item.dates==='invalid'){message.textContent='La fecha de finalización de '+item.product.name+' es anterior al inicio. Use Modificar fechas para corregirla; al guardar queda activada.';return;}
 toggle.disabled=true;
 try{
  const updated=await sqlDynamicSwitch(item.product,item.promotion.type,!item.enabled);
  sqlDynamicsProducts.set(updated.id,updated);renderDynamics();
  message.textContent='Dinámica '+(item.enabled?'desactivada':'activada')+' para '+updated.name+'.'+(item.enabled?' No se aplica en caja aunque esté vigente.':'');
 }catch(error){
  toggle.disabled=false;message.textContent=error.message;
  if(/cambió/i.test(error.message))sqlRefreshDynamics();
 }
};
row.lastElementChild.append(toggle);
const actions=document.createElement('td');const edit=document.createElement('button');edit.type='button';edit.textContent='Modificar fechas';edit.onclick=()=>openDynamicsDates(item);actions.append(edit);row.append(actions);
const terms=document.createElement('td');const modify=document.createElement('button');modify.type='button';modify.textContent='Modificar dinámica';modify.onclick=()=>openDynamicsTerms(item);terms.append(modify);row.append(terms);
body.append(row);
}
dynamicsMain.querySelector('[data-dynamics-count]').textContent=rows.length+' '+(rows.length===1?'producto encontrado.':'productos encontrados.');
if(!rows.length){const row=document.createElement('tr');const cell=document.createElement('td');cell.colSpan=10;cell.textContent='No hay dinámicas que coincidan con los filtros.';row.append(cell);body.append(row);}
}
dynamicsFilters.onsubmit=event=>{event.preventDefault();renderDynamics();};
dynamicsFilters.addEventListener('change',renderDynamics);
dynamicsFilters.addEventListener('input',event=>{if(event.target.type==='search'){renderDynamics();}});
refreshDynamics=()=>{if(!dynamicsMain.hidden){renderDynamics();}};
dynamicsMenu.onclick=()=>{
showConfiguration(false);
for(const view of Array.from(root.children).filter(view=>view.tagName==='MAIN'))view.hidden=view!==dynamicsMain;
for(const b of menu.querySelectorAll('.menu-item')){b.classList.remove('selected');b.removeAttribute('aria-current');}
dynamicsMain.hidden=false;dynamicsMenu.classList.add('selected');dynamicsMenu.setAttribute('aria-current','page');
sqlRefreshDynamics();
};
