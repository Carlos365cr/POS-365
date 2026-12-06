
let sqlNativeCurrent=null,sqlNativeBusy=false;
// The original form resets its inputs on No procesar; clear the SQL editing token too.
for(const target of [form,costsForm,priceForm])
 target.addEventListener('reset',()=>{sqlNativeCurrent=null;});
// Categoría 1–4: with nothing assigned they always show "Sin asignar" (after Procesar, No procesar or
// loading an article), never a blank list or the first option, which Procesar would then save.
// A category stored in SQL that is not in the list is added to it, so loading never loses it.
const sqlCategoryNames=['categoria1','categoria2','categoria3','categoria4'];
function sqlUnassignedOption(select){
 let option=[...select.options].find(o=>o.value.trim().toLocaleLowerCase('es')==='sin asignar');
 if(!option){option=new Option('Sin asignar','Sin asignar');select.add(option);}
 return option;
}
let sqlCategoryGeneration=0;
function applyCategoryDefaults(values={}){
 sqlCategoryGeneration++;
 for(const name of sqlCategoryNames){
  const select=form.elements[name];if(!select||select.tagName!=='SELECT')continue;
  const unassigned=sqlUnassignedOption(select);unassigned.defaultSelected=true;
  const value=String(values[name]??'').trim();
  if(value && value.toLocaleLowerCase('es')!=='sin asignar'){
   if(![...select.options].some(o=>o.value===value))select.add(new Option(value,value));
   select.value=value;
  }else select.value=unassigned.value;
 }
}
// The reset event fires before the fields reset, so the defaults run just after it. Loading an
// article resets the form internally and then applies its own categories; the generation check keeps
// this late default from overwriting them.
form.addEventListener('reset',()=>{const generation=sqlCategoryGeneration;setTimeout(()=>{if(generation===sqlCategoryGeneration)applyCategoryDefaults();},0);});
applyCategoryDefaults();
// Cantidad por paquete is not used: hidden, keeping its value 1 for the saved record.
{const paquete=form.elements.paquete,label=paquete?.closest('label');if(paquete&&!paquete.value)paquete.value='1';if(label)label.hidden=true;}
// Especificaciones › Unidad: g, mg, ml and und already exist; "Hojas" reads "hoja" like the other
// units. The stored value stays 'hojas', so articles that already use it are unchanged.
{const sheet=form.elements.unidadVolumen?.querySelector('option[value="hojas"]');if(sheet)sheet.textContent='hoja';}
for(const option of form.querySelectorAll('input[name="articuloOperacion"]'))
 option.addEventListener('change',()=>{if(option.checked&&option.value==='inclusion')sqlNativeCurrent=null;});
const sqlCatalogUrl='/api/catalog/';
async function sqlArticleRequest(url,options={}){
 const r=await fetch(url,{cache:'no-store',...options});
 const data=await r.json().catch(()=>({}));
 if(!r.ok)throw Error(data.error||'Error SQL HTTP '+r.status);
 return data;
}
function sqlArticleStatus(text,error=false){
 message.textContent=text;
 message.style.color=error?'#a32222':'#23633f';
}
// Tax configuration lives in the original Prices tab, not in a parallel toolbar.
const nativeTaxLabel=document.createElement('label');
nativeTaxLabel.textContent='Tarifa IVA SQL (%) · desarrollo';
const nativeTaxInput=document.createElement('input');
nativeTaxInput.type='number';nativeTaxInput.name='sqlTaxRate';nativeTaxInput.min='0';
nativeTaxInput.max='100';nativeTaxInput.step='0.0001';nativeTaxInput.placeholder='Sin configurar';
nativeTaxLabel.append(nativeTaxInput);
priceForm.querySelector('.price-settings')?.prepend(nativeTaxLabel);
function sqlArticleRates(){
 const tax=priceForm.elements.sqlTaxRate;
 if(tax && tax.value.trim()){
  const n=Number(tax.value);
  if(!Number.isFinite(n)||n<0||n>100)throw Error('Tarifa IVA no valida.');
  return n;
 }
 // If no explicit rate was supplied, retain the existing SQL tax-rate selection.
 return null;
}
function sqlOriginalPriceRows(){
 const list=[];
 for(let index=0;index<100;index++){
  const input=priceForm.elements['lista'+index+'_precio'];
  if(!input)continue;
  const currencyField=priceForm.elements['lista'+index+'_moneda'];
  const amount=input.value.trim()===''?null:Number(input.value);
  if(amount!==null&&(!Number.isFinite(amount)||amount<0||
     Math.round(amount*10000)/10000!==amount))
     throw Error('Precio invalido en lista '+index);
  const currency=currencyField?.value||'Colón';
  list.push({listNumber:index,amount,currency});
 }
 if(!list.some(x=>x.listNumber===0))throw Error('No se encontro precio de lista 0 en la pestaña Precios.');
 return list;
}
function sqlOriginalExtraCodes(){
 return Array.from(root.querySelectorAll('#art-codigos input'))
   .map(el=>el.value.trim()).filter(Boolean);
}
function sqlArticlePayload(){
 const id=sqlNativeCurrent?.product?.id||crypto.randomUUID();
 const barcode=form.elements.barras.value.trim();
 const code=form.elements.codigo.value.trim()||barcode;
 const name=form.elements.nombre.value.trim();
 const cabys=cabysCode.value.trim();
 if(!code||!barcode||!name)throw Error('Complete código interno, código de barras y nombre.');
 if(cabys&&!/^\d{13}$/.test(cabys))throw Error('CABYS debe contener 13 dígitos.');
 if(form.elements.referencia.value.trim()&&(!form.elements.proveedor.value||
      form.elements.proveedor.value==='Sin asignar'))
   throw Error('Seleccioná un proveedor porque ingresaste un Código proveedor.');
 // The Código proveedor is not saved again as a Código de barras adicional of the same article.
 const supplierCode=form.elements.referencia.value.trim();
 const codes=[code,barcode,form.elements.sku?.value.trim(),
    ...sqlOriginalExtraCodes().filter(value=>!supplierCode||value.trim()!==supplierCode)].filter(Boolean);
 for(const [on,label,start,end] of [[scannerCheckbox.checked,'Venta escáner','scannerInicio','scannerFin'],[scaleEnabled,'Venta escala','escalaInicio','escalaFin']]){
   const from=priceForm.elements[start]?.value||'',to=priceForm.elements[end]?.value||'';
   if(on&&from&&to&&to<from){priceForm.elements[end].focus();throw Error(label+': la fecha de finalización debe ser igual o posterior a la fecha de inicio.');}
   // A finished dynamic is switched off by itself the next day, so it is not saved switched on.
   if(on&&to&&to<costaRicaDay()){priceForm.elements[end].focus();throw Error(label+': la fecha de finalización ya pasó. Ponga una fecha de hoy en adelante o desactive la dinámica.');}
 }
 const prices=sqlOriginalPriceRows();
 const product={id,code,barcode,name,cabys,
   includesVAT:priceForm.elements.incluyeIVA.checked,
   codes:[...new Set(codes)],prices,
   version:sqlNativeCurrent?.product?.version??null,source:null};
 const other={
   promotions:{scannerEnabled:scannerCheckbox.checked,scaleEnabled},
   pendingGainIndices:Array.from(pendingGainEdits),
   photo:articlePhoto||null,photoSuspended:articlePhotoSuspended===true
 };
 return {product,general:captureTrialForm(form),costs:captureTrialForm(costsForm),
         prices:captureTrialForm(priceForm),other,taxRate:sqlArticleRates()};
}
// Proveedor list: the original fills it from Contactos (not in SQL yet), so the SQL suppliers
// registered by Compras are added as options with the same value (SupplierId).
let sqlSuppliers=[];
function sqlFillSuppliers(preferred){
 const select=form.elements.proveedor;if(!select)return;
 const current=preferred||select.value;
 for(const s of sqlSuppliers){
  // Suppliers of Contactos (the same list as Propiedad artículo); an inactive one only when the article has it.
  if(s.supplier===false||(s.active===false&&s.id!==current))continue;
  // Only the supplier's name is shown; its internal key stays as the option value.
  const text=s.name||s.id;
  const existing=Array.from(select.options).find(o=>o.value===s.id);
  if(existing){existing.textContent=text;continue;}
  select.add(new Option(text,s.id));
 }
 if(current)select.value=current;
 if(!select.value)select.value='Sin asignar';
}
async function sqlLoadSuppliers(){
 try{const data=await sqlArticleRequest(sqlCatalogUrl+'suppliers');sqlSuppliers=data.items||[];sqlFillSuppliers();}
 catch(error){console.warn('Proveedores SQL',error);}
}
form.elements.proveedor?.addEventListener('focus',()=>sqlFillSuppliers());
form.elements.proveedor?.addEventListener('mousedown',()=>sqlFillSuppliers());
sqlLoadSuppliers();
// Every code of the article in SQL (POS365_ProductIdentifier) that is not already in Código interno,
// Código de barras, SKU or a code box goes into the next empty "Código de barras adicional" box
// (adding boxes when needed), so the article shows all its codes and keeps them when saved.
function sqlShowExtraCodes(codes){
 const boxes=()=>Array.from(root.querySelectorAll('#art-codigos input'));
 // The Código proveedor already has its own box: it is not shown again as an additional barcode.
 const shown=new Set([form.elements.codigo.value,form.elements.barras.value,form.elements.sku?.value,form.elements.referencia?.value,
   ...boxes().map(input=>input.value)].map(value=>String(value??'').trim()).filter(Boolean));
 for(const raw of codes){
  const code=String(raw??'').trim();
  if(!code||shown.has(code))continue;
  let input=boxes().find(box=>!box.value.trim());
  if(!input){
   if(boxes().length>=28)break;
   root.querySelector('#art-agregar').click();
   input=boxes().find(box=>!box.value.trim());
   if(!input)break;
  }
  input.value=code;shown.add(code);
 }
}
async function sqlArticleLoad(id){
 const data=await sqlArticleRequest(sqlCatalogUrl+'native/'+id);
 if(!data.product)throw Error('Articulo SQL no encontrado.');
 const t=await sqlArticleRequest(sqlCatalogUrl+'products/'+id+'/tax');
 const p=data.product;
 const oldStyle={code:p.code,barcode:p.barcode,name:p.name,cabys:p.cabys,
     currency:p.prices.find(v=>v.listNumber===0)?.currency||'Colón',
     price:p.prices.find(v=>v.listNumber===0)?.amount??null,
     codes:p.codes,details:{
       general:data.general||[],costs:data.costs||[],prices:data.prices||[],
       promotions:data.other?.promotions||{},
       pendingGainIndices:data.other?.pendingGainIndices||[]},
     photo:data.other?.photo||null,photoSuspended:data.other?.photoSuspended===true};
 // Existing native renderer populates all three tabs and their dependent controls.
 loadTrialProduct(oldStyle);
 sqlArticleStock=null;sqlArticleStockPaint();
 sqlArticleRequest(sqlCatalogUrl+'stock/'+id).then(d=>{if(sqlNativeCurrent===data){sqlArticleStock=d.stock||{};sqlArticleStockPaint();}}).catch(()=>{});
 sqlShowExtraCodes(p.codes||[]);
 applyCategoryDefaults(Object.fromEntries((data.general||[]).filter(f=>sqlCategoryNames.includes(f[0])).map(f=>[f[0],f[1]])));
 // The saved Proveedor may not be an option yet when the article is drawn (it shows "Sin asignar"): select it again.
 sqlFillSuppliers(String((data.general||[]).find(f=>f[0]==='proveedor')?.[1]||'').trim());
 sqlNativeCurrent=data;
 if(priceForm.elements.sqlTaxRate)
   priceForm.elements.sqlTaxRate.value=t.rate??'';
 // Searched with Exclusión selected: it stays selected, ready to exclude this article.
 if(getArticleOperation()==='exclusion'){
  sqlArticleStatus('Artículo '+p.code+' cargado. Pulse Procesar para excluirlo.');
  return;
 }
 setArticleOperation('modificacion');
 sqlArticleStatus('Artículo '+p.code+' cargado desde SQL. Edite y pulse Procesar.');
}
async function searchSqlArticle(){
 if(sqlNativeBusy)return;
 sqlNativeBusy=true;
 try{
  const query=root.querySelector('#art-buscar').value.trim()||
    form.elements.barras.value.trim();
  if(!query)throw Error('Escriba código o nombre para buscar en SQL.');
  const result=await sqlArticleRequest(sqlCatalogUrl+'products?'+new URLSearchParams({q:query,page:'1'}));
  if(!result.items.length){sqlArticleStatus('No hay coincidencias en POS365_DEV.',true);return;}
  // A code typed or scanned in full (internal, barcode, extra code or supplier reference) loads at
  // once, even if other names also contain it; anything else opens the selection window.
  const exact=result.items.filter(item=>item.exact);
  const item=exact.length===1?exact[0]:result.items.length===1?result.items[0]:null;
  if(item){await sqlArticleLoad(item.id);return;}
  sqlArticleStatus('');
  openSqlArticlePicker(query,result);
 }catch(error){sqlArticleStatus(error.message,true)}
 finally{sqlNativeBusy=false;}
}
// Medium window listing the articles whose name or code matches, to pick the one to load.
const sqlArticlePicker=document.createElement('dialog');
sqlArticlePicker.className='cabys-dialog';
sqlArticlePicker.setAttribute('aria-labelledby','sql-article-pick-title');
sqlArticlePicker.style.width='min(680px,92vw)';
sqlArticlePicker.innerHTML='<header><h3 id="sql-article-pick-title">Seleccionar artículo</h3><button type="button" data-cancel>Cancelar</button></header>'+
 '<label>Buscar por nombre o código<input type="search" data-pick-query placeholder="Nombre o código" autocomplete="off"></label>'+
 '<small data-pick-count aria-live="polite"></small>'+
 '<div data-pick-list role="listbox" aria-label="Artículos encontrados" style="max-height:min(380px,55vh);overflow:auto;border:1px solid var(--line,#d9dee3);border-radius:6px;margin-top:6px"></div>';
root.append(sqlArticlePicker);
let openSqlArticlePicker;
{
 const pickQuery=sqlArticlePicker.querySelector('[data-pick-query]');
 const pickList=sqlArticlePicker.querySelector('[data-pick-list]');
 const pickCount=sqlArticlePicker.querySelector('[data-pick-count]');
 let pickTimer=null,pickGeneration=0;
 const money=(amount,currency)=>amount==null?'Sin precio':
   (/d[oó]lar|usd/i.test(currency||'')?'$':'₡')+Number(amount).toLocaleString('es-CR',{minimumFractionDigits:2,maximumFractionDigits:2});
 function renderSqlArticlePicker(result){
  pickList.replaceChildren();
  pickCount.textContent=!result.items.length?'No hay artículos con ese nombre o código.':
   result.items.length+(result.items.length===1?' artículo':' artículos')+
   (result.hasMore?'; se muestran los primeros '+result.items.length+'. Escriba más para refinar.':'. Seleccione uno.');
  for(const product of result.items){
   const option=document.createElement('button');option.type='button';option.setAttribute('role','option');
   option.style.cssText='display:flex;justify-content:space-between;align-items:center;gap:10px;width:100%;min-height:0;margin:0;padding:7px 10px;border:0;border-bottom:1px solid var(--line,#eef0f2);border-radius:0;background:none;color:inherit;text-align:left;font:inherit;cursor:pointer';
   const label=document.createElement('span');
   const name=document.createElement('strong');name.textContent=product.name;
   const codes=document.createElement('small');codes.style.cssText='display:block;color:#55606b';
   codes.textContent=[product.code,product.barcode&&product.barcode!==product.code?product.barcode:''].filter(Boolean).join(' · ');
   label.append(name,codes);
   const price=document.createElement('span');price.style.whiteSpace='nowrap';price.textContent=money(product.price,product.currency);
   option.append(label,price);
   option.onclick=async()=>{
    sqlArticlePicker.close();
    try{await sqlArticleLoad(product.id);}catch(error){sqlArticleStatus(error.message,true);}
   };
   pickList.append(option);
  }
 }
 async function refreshSqlArticlePicker(){
  const sequence=++pickGeneration;const q=pickQuery.value.trim();
  if(!q){pickList.replaceChildren();pickCount.textContent='Escriba el nombre o parte del código.';return;}
  pickCount.textContent='Buscando…';
  try{
   const result=await sqlArticleRequest(sqlCatalogUrl+'products?'+new URLSearchParams({q,page:'1'}));
   if(sequence===pickGeneration)renderSqlArticlePicker(result);
  }catch(error){if(sequence===pickGeneration)pickCount.textContent='Error SQL: '+error.message;}
 }
 openSqlArticlePicker=(query,result)=>{
  pickQuery.value=query;renderSqlArticlePicker(result);
  if(!sqlArticlePicker.open)sqlArticlePicker.showModal();
  (pickList.querySelector('button')||pickQuery).focus();
 };
 pickQuery.addEventListener('input',()=>{clearTimeout(pickTimer);pickTimer=setTimeout(refreshSqlArticlePicker,200);});
 pickQuery.addEventListener('keydown',event=>{
  if(event.key==='Enter'&&!event.isComposing){
   event.preventDefault();event.stopPropagation();
   const options=pickList.querySelectorAll('button');
   if(options.length===1)options[0].click();else options[0]?.focus();
  }else if(event.key==='ArrowDown'){event.preventDefault();pickList.querySelector('button')?.focus();}
 });
 pickList.addEventListener('keydown',event=>{
  const options=[...pickList.querySelectorAll('button')];const index=options.indexOf(document.activeElement);
  if(event.key==='ArrowDown'){event.preventDefault();options[Math.min(index+1,options.length-1)]?.focus();}
  else if(event.key==='ArrowUp'){event.preventDefault();(index<=0?pickQuery:options[index-1]).focus();}
 });
 sqlArticlePicker.querySelector('[data-cancel]').onclick=()=>sqlArticlePicker.close();
}
async function saveSqlArticle(event){
 event.preventDefault();
 event.stopPropagation();
 if(sqlNativeBusy)return;
 sqlNativeBusy=true;
 try{
  const mode=getArticleOperation();
  if(mode==='consulta')throw Error('Modo Consulta: use Buscar artículo.');
  // Exclusión: only an article with no stock (the server checks it). It leaves every screen, its full
  // record stays in SQL, and including it again later creates a new article.
  if(mode==='exclusion'){
   if(!sqlNativeCurrent)throw Error('Primero busque el artículo que desea excluir.');
   const current=sqlNativeCurrent.product;
   if(!await pos365Confirm('¿Excluir el artículo '+current.code+' · '+current.name+'? Se quitará del sistema y no aparecerá en ninguna pantalla. Si después lo vuelve a incluir, se crea como un artículo nuevo.'))return;
   const result=await sqlArticleRequest(sqlCatalogUrl+'native/'+current.id+'/delete',{
     method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({version:current.version})});
   document.dispatchEvent(new CustomEvent('pos365:product-changed',{detail:{id:current.id,source:'articulos',deleted:true}}));
   clearTrialArticle();
   applyCategoryDefaults();
   sqlNativeCurrent=null;
   setArticleOperation('exclusion');
   root.querySelector('#art-buscar').value='';
   focusArticleSearch();
   sqlArticleStatus('Artículo '+result.code+' excluido. Ya no aparece en el sistema; su información queda guardada en SQL.');
   return;
  }
  if(mode==='modificacion'&&!sqlNativeCurrent)
    throw Error('Primero busque el artículo en SQL para obtener su versión de edición.');
  if(mode==='inclusion'&&sqlNativeCurrent)
    throw Error('Hay un artículo cargado. Seleccione Inclusión o busque el artículo a modificar.');
  if(articlePhotoBusy)throw Error('Espere a que finalice la imagen.');
  const payload=sqlArticlePayload();
  if(!await pos365Confirm((mode==='modificacion'?'Modificar':'Crear')+
    ' '+payload.product.code+' en POS365_DEV con TODOS los campos de General, Costos y Precios?'))return;
  const result=await sqlArticleRequest(sqlCatalogUrl+'native/'+payload.product.id,{
    method:'PUT',headers:{'Content-Type':'application/json'},
    body:JSON.stringify(payload)
  });
  if(!result.extendedSaved)throw Error('El servidor no confirmó todos los campos.');
  document.dispatchEvent(new CustomEvent('pos365:product-changed',{detail:{id:result.product.id,source:'articulos'}}));
  // Ready for the next article: empty form on the General tab, cursor in Buscar artículo, and the
  // same operation (Inclusión or Modificación) still selected. clearTrialArticle() resets to Inclusión.
  clearTrialArticle();
  applyCategoryDefaults();
  sqlNativeCurrent=null;
  if(mode!=='inclusion')setArticleOperation(mode);
  root.querySelector('#art-buscar').value='';
  focusArticleSearch();
  sqlArticleStatus('Artículo '+result.product.code+' guardado correctamente en SQL Server. Puede buscarlo en facturación.');
  // Opened from Compras (F5 or the barcode Aviso): go back to the same line, linked to this article.
  window.sqlArticleSavedFromPurchase?.(result.product.id);
 }catch(error){sqlArticleStatus('No se guardó: '+error.message,true);}
 finally{sqlNativeBusy=false;}
}

// A dynamic switched on/off or edited in Dinámicas changes this article's Precios tab and version:
// re-read it if it is the one loaded here, so the switch shows the same state and Procesar
// does not fail with an outdated version.
document.addEventListener('pos365:product-changed',async event=>{
 const {id,source}=event.detail||{};
 if(source==='articulos'||!id||sqlNativeCurrent?.product?.id!==id)return;
 try{await sqlArticleLoad(id);sqlArticleStatus('Artículo actualizado con el cambio hecho en Dinámicas.');}
 catch(error){sqlArticleStatus('Vuelva a buscar el artículo: cambió en Dinámicas. '+error.message,true);}
});

// Venta escáner / Venta escala switch of an article loaded from SQL: like the switch of Dinámicas, it is saved at
// once (vigente or not), so both screens always show the same. A dynamic that was never saved (no discount or combo
// and dates in SQL yet) is only switched on here, and Procesar saves it with its data.
function sqlStoredPromotionReady(type){
 const fields=sqlNativeCurrent?.prices||[];const value=name=>String(fields.find(f=>f[0]===name)?.[1]??'').trim();
 const prefix=type==='scanner'?'scanner':'escala';const start=value(prefix+'Inicio'),end=value(prefix+'Fin');
 return Boolean(start&&end&&end>=start&&end>=costaRicaDay()&&(type==='scanner'?value('scannerDescuento'):value('escalaPrecio')));
}
let sqlSwitchBefore=null,sqlSwitchBusy=false;
for(const [button,type] of [[scannerSwitch,'scanner'],[scaleSwitch,'scale']]){
 // Before the switch's own click handler: remember both switches, to put them back if SQL refuses.
 button.addEventListener('click',()=>{sqlSwitchBefore={scanner:scannerCheckbox.checked,scale:scaleEnabled};},true);
 button.addEventListener('click',async()=>{
  const before=sqlSwitchBefore;sqlSwitchBefore=null;
  const enabled=type==='scanner'?scannerCheckbox.checked:scaleEnabled;
  const label=type==='scanner'?'Venta escáner':'Venta escala';
  if(!before||(type==='scanner'?before.scanner:before.scale)===enabled)return;
  if(!sqlNativeCurrent||getArticleOperation()!=='modificacion')return;
  const stored=sqlNativeCurrent.other?.promotions||{};
  const storedOn=type==='scanner'?stored.scannerEnabled===true:stored.scaleEnabled===true;
  if(enabled&&!sqlStoredPromotionReady(type)){sqlArticleStatus(label+' activada. Revise '+(type==='scanner'?'el descuento':'el combo')+' y ponga fechas de hoy en adelante; luego presione Procesar para guardarla.');return;}
  if(!enabled&&!storedOn)return;
  if(sqlSwitchBusy||sqlNativeBusy){restore();sqlArticleStatus('Espere: se está guardando otro cambio.',true);return;}
  function restore(){scannerCheckbox.checked=before.scanner;scaleEnabled=before.scale;updateScanner();updateScale();}
  sqlSwitchBusy=true;button.disabled=true;
  try{
   const id=sqlNativeCurrent.product.id;
   const result=await sqlArticleRequest(sqlCatalogUrl+'modules/'+encodeURIComponent(id)+'/promotion/state',{
     method:'PUT',headers:{'Content-Type':'application/json'},body:JSON.stringify({version:sqlNativeCurrent.product.version,type,enabled})});
   // Same article, new version: Procesar keeps working with the rest of the edits.
   sqlNativeCurrent.product.version=result.version;sqlNativeCurrent.prices=result.prices;
   sqlNativeCurrent.other={...(sqlNativeCurrent.other||{}),promotions:result.promotions};
   document.dispatchEvent(new CustomEvent('pos365:product-changed',{detail:{id,source:'articulos'}}));
   sqlArticleStatus(label+(enabled?' activada':' desactivada')+' y guardada. Dinámicas muestra lo mismo.');
  }catch(error){restore();sqlArticleStatus('No se cambió '+label+': '+error.message,true);}
  finally{sqlSwitchBusy=false;button.disabled=false;}
 });
}

// The original Buscar artículo window (Consulta) reads SQL directly: see build-local-pos.py.

// Mantenimiento de artículos -> F2 in Buscar artículo (Consulta, Modificación or Exclusión): a medium
// window that searches SQL by name or any code, 20 articles per page with Anterior/Siguiente.
{
 const f2=document.createElement('dialog');
 f2.className='cabys-dialog';f2.setAttribute('aria-labelledby','sql-f2-title');
 f2.style.cssText='width:min(920px,94vw);max-width:94vw';
 f2.innerHTML='<header><h3 id="sql-f2-title">Buscar artículo · F2</h3><button type="button" data-close>Cerrar</button></header>'+
  '<label>Nombre, código interno, código proveedor o código de barras<input type="search" data-f2-query autocomplete="off"></label>'+
  '<div style="max-height:min(560px,62vh);overflow:auto;margin-top:8px"><table data-f2-table style="width:100%"><thead><tr><th>Código de barras</th><th>Código proveedor</th><th data-f2-supplier hidden>Proveedor</th><th>Nombre</th><th style="text-align:right">Precio 1</th><th style="text-align:right">Costo con IVA</th><th>Acción</th></tr></thead><tbody></tbody></table></div>'+
  '<footer style="display:flex;justify-content:space-between;align-items:center;gap:10px;margin-top:8px"><small data-f2-page aria-live="polite"></small><div class="actions"><button type="button" data-f2-history aria-keyshortcuts="F6">F6 · Historial de movimientos</button><button type="button" data-f2-prev>Anterior</button><button type="button" data-f2-next>Siguiente</button></div></footer>';
 const f2Style=document.createElement('style');
 f2Style.textContent='[aria-labelledby="sql-f2-title"] tbody tr{cursor:pointer}[aria-labelledby="sql-f2-title"] tbody tr[data-selected="true"]{background:var(--soft,#e8f1ec);outline:2px solid #23633f;outline-offset:-2px}[aria-labelledby="sql-f2-title"] td{padding:6px 8px}'+
  // The column titles stay in view while the list scrolls.
  '[aria-labelledby="sql-f2-title"] thead th{position:sticky;top:0;z-index:2;background:light-dark(#f1f4f0,#26332b);box-shadow:inset 0 -1px light-dark(#d5ddd6,#4d6655)}';
 root.append(f2Style,f2);
 const f2Query=f2.querySelector('[data-f2-query]'),f2Body=f2.querySelector('tbody'),f2Page=f2.querySelector('[data-f2-page]');
 const f2Prev=f2.querySelector('[data-f2-prev]'),f2Next=f2.querySelector('[data-f2-next]');
 let f2Supplier=false;
 let f2Items=[],f2Index=0,f2PageNumber=1,f2Total=0,f2Generation=0,f2Timer=null,f2Loading=false;
 const f2Pages=()=>Math.max(1,Math.ceil(f2Total/20));
 const f2Money=(amount,currency)=>amount==null||!Number.isFinite(Number(amount))?'—':
  (/d[oó]lar|usd/i.test(currency||'')?'$':'₡')+Number(amount).toLocaleString('es-CR',{minimumFractionDigits:2,maximumFractionDigits:2});
 function f2TaxedCost(item){
  let basis='reposicion';try{if(costBasis?.value==='promedio')basis='promedio';}catch{}
  const raw=item.costs?.[basis];if(raw==null||String(raw).trim()==='')return null;
  const cost=Number(raw);if(!Number.isFinite(cost))return null;
  let tax=null;try{tax=cabysCatalog?.get(item.cabys)?.[2];}catch{}
  const rate=tax==='Exento'?0:typeof tax==='number'?tax:null;
  return rate===null?null:cost*(1+rate);
 }
 function f2SupplierLabel(item){
  if(item.supplierName)return item.supplierName;
  try{return purchaseSupplierLabel({details:{general:[['proveedor',item.supplier||'',null]]}});}catch{return item.supplier||'Sin asignar';}
 }
 function f2Render(){
  f2Body.replaceChildren();
  f2Items.forEach((item,index)=>{
   const row=f2Body.insertRow();row.dataset.selected=String(index===f2Index);
   const values=[[item.barcode||'—'],[item.supplierCode||'—'],...(f2Supplier?[[f2SupplierLabel(item)]]:[]),[item.name],[f2Money(item.price,item.currency),true],[f2Money(f2TaxedCost(item),'Colón'),true]];
   for(const [value,right] of values){
    const cell=row.insertCell();cell.textContent=value;if(right){cell.style.textAlign='right';cell.style.whiteSpace='nowrap';}
   }
   const action=row.insertCell(),choose=document.createElement('button');choose.type='button';choose.textContent='Seleccionar';choose.setAttribute('aria-label','Seleccionar '+item.name);
   choose.onclick=event=>{event.stopPropagation();f2Index=index;f2Choose();};action.append(choose);
   row.onclick=()=>{f2Index=index;f2Render();f2Query.focus();};
   row.ondblclick=()=>{f2Index=index;f2Choose();};
  });
  if(!f2Items.length){const cell=f2Body.insertRow().insertCell();cell.colSpan=f2Supplier?7:6;cell.textContent=f2Loading?'Buscando…':'No hay artículos con ese nombre o código.';}
  f2Page.textContent=f2Total?f2Total+(f2Total===1?' artículo':' artículos')+' · Página '+f2PageNumber+' de '+f2Pages():'';
  f2Prev.disabled=f2Loading||f2PageNumber<=1;f2Next.disabled=f2Loading||f2PageNumber>=f2Pages();
  f2Body.querySelector('tr[data-selected="true"]')?.scrollIntoView({block:'nearest'});
 }
 async function f2Search(page=1){
  const generation=++f2Generation;f2Loading=true;f2Render();
  try{
   const result=await sqlArticleRequest(sqlCatalogUrl+'products/lookup?'+new URLSearchParams({q:f2Query.value.trim(),page:String(page)}));
   if(generation!==f2Generation)return;
   f2Items=result.items||[];f2Total=result.total||0;f2PageNumber=page;f2Index=0;
  }catch(error){if(generation!==f2Generation)return;f2Items=[];f2Total=0;f2Page.textContent='Error SQL: '+error.message;}
  finally{if(generation===f2Generation){f2Loading=false;f2Render();}}
 }
 // Loads an article chosen in a search window and keeps Consulta, Modificación or Exclusión selected.
 window.sqlArticleLoadKeepingMode=async(item,mode)=>{
  if(!item||sqlNativeBusy)return;
  sqlNativeBusy=true;
  try{await sqlArticleLoad(item.id);if(mode!=='inclusion'&&mode!=='modificacion')setArticleOperation(mode);root.querySelector('#art-buscar').value=item.barcode||item.code;}
  catch(error){sqlArticleStatus(error.message,true);}
  finally{sqlNativeBusy=false;}
 };
 // Compras F5: the article of the line opens in Modificación; a new article (not in SQL yet) opens a clean
 // Inclusión. The line's code is left in Buscar artículo. Regresar goes back to Compras without saving.
 window.sqlArticleOpenFromPurchase=async({id,code})=>{
  const search=root.querySelector('#art-buscar');
  if(id)await window.sqlArticleLoadKeepingMode({id,code},'modificacion');
  else{clearTrialArticle({preserveWarehouses:true,clearLocation:true});sqlNativeCurrent=null;setArticleOperation('inclusion');}
  if(search){search.value=code||'';search.focus();search.select();}
 };
 async function f2Choose(){
  const item=f2Items[f2Index];if(!item||sqlNativeBusy)return;
  const mode=getArticleOperation();f2.close();
  await window.sqlArticleLoadKeepingMode(item,mode);
 }
 // Consulta also shows the Proveedor column (its Buscar artículo window opens here too).
 function f2Open(){
  f2Supplier=getArticleOperation()==='consulta';f2.querySelector('[data-f2-supplier]').hidden=!f2Supplier;f2.style.width=f2Supplier?'min(1080px,96vw)':'min(920px,94vw)';
  f2Query.value=root.querySelector('#art-buscar').value.trim();
  if(!f2.open)f2.showModal();
  f2Query.focus();f2Query.select();f2Search(1);
 }
 f2Query.addEventListener('input',()=>{clearTimeout(f2Timer);f2Timer=setTimeout(()=>f2Search(1),250);});
 f2.addEventListener('keydown',event=>{
  if(event.key==='ArrowDown'||event.key==='ArrowUp'){event.preventDefault();if(!f2Items.length)return;f2Index=Math.max(0,Math.min(f2Items.length-1,f2Index+(event.key==='ArrowDown'?1:-1)));f2Render();}
  else if(event.key==='Enter'&&!event.isComposing&&event.target.tagName!=='BUTTON'){event.preventDefault();event.stopPropagation();clearTimeout(f2Timer);if(f2Loading)return;f2Choose();}
  else if(event.key==='PageDown'){event.preventDefault();if(!f2Next.disabled)f2Search(f2PageNumber+1);}
  else if(event.key==='PageUp'){event.preventDefault();if(!f2Prev.disabled)f2Search(f2PageNumber-1);}
  else if(['F5','F8'].includes(event.key)){event.stopPropagation();}
 });
 f2Prev.onclick=()=>{if(f2PageNumber>1)f2Search(f2PageNumber-1);};
 f2Next.onclick=()=>{if(f2PageNumber<f2Pages())f2Search(f2PageNumber+1);};
 f2.querySelector('[data-close]').onclick=()=>f2.close();
 f2.querySelector('[data-f2-history]').onclick=()=>window.sqlShowMovements?.();
 // Historial de movimientos (F6): the line marked here, or the article loaded from SQL on the screen.
 window.sqlArticleF2Dialog=f2;
 window.sqlArticleF2Open=f2Open;
 window.sqlArticleF2Product=()=>{const item=f2Items[f2Index];return item?{id:item.id,code:item.code,barcode:item.barcode,name:item.name,cabys:item.cabys,price:item.price,currency:item.currency,details:{general:[['referencia',item.supplierCode||'',null],['proveedor',item.supplier||'',null],['fabricante',item.manufacturer||'',null]]}}:null;};
 window.sqlArticleLoadedProduct=()=>{const p=sqlNativeCurrent?.product;return p?{id:p.id,code:p.code,barcode:p.barcode,name:p.name,cabys:p.cabys,codes:p.codes,details:{general:sqlNativeCurrent.general||[]}}:undefined;};
 f2.addEventListener('close',()=>{clearTimeout(f2Timer);f2Generation++;setTimeout(focusArticleCode);});
 root.querySelector('#art-buscar').addEventListener('keydown',event=>{
  if(event.key!=='F2'||event.altKey||event.ctrlKey||event.metaKey||event.shiftKey)return;
  if(getArticleOperation()==='inclusion')return;
  event.preventDefault();event.stopImmediatePropagation();
  if(!event.repeat)f2Open();
 });
}

// Mantenimiento de artículos -> Clasificación: Categoría 1-4, Proveedor and Fabricante open their list as before
// and also accept typed text that filters the options (accents and case ignored, every word must appear).
// The original <select> stays in the form, hidden, so loading, saving and Consulta locking work unchanged.
{
 const comboNames=['categoria1','categoria2','categoria3','categoria4','proveedor','fabricante'];
 const combos=new Map();
 const comboStyle=document.createElement('style');
 comboStyle.textContent='.sql-combo{position:relative;display:block;width:100%;min-width:0}'+
  '.sql-combo>input{padding-right:30px!important}'+
  '.sql-combo>button{position:absolute;right:1px;top:1px;bottom:1px;width:28px;border:0;background:transparent;color:inherit;cursor:pointer;padding:0;min-height:0;font-size:12px}'+
  '.sql-combo>button:disabled{cursor:default;opacity:.5}'+
  '.sql-combo [role=listbox]{position:absolute;left:0;right:0;top:calc(100% + 2px);z-index:60;max-height:280px;overflow:auto;background:var(--paper,#fff);border:1px solid var(--line,#ccd);border-radius:6px;box-shadow:0 6px 18px #0002}'+
  '.sql-combo [role=option]{padding:7px 10px;cursor:pointer;white-space:nowrap;overflow:hidden;text-overflow:ellipsis}'+
  '.sql-combo [role=option][aria-selected=true]{background:#23633f;color:#fff}'+
  '.sql-combo [data-empty]{padding:7px 10px;color:#6b7280}';
 root.append(comboStyle);
 const plain=value=>String(value??'').normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLocaleLowerCase('es').trim();
 function enhance(select){
  const wrap=document.createElement('span');wrap.className='sql-combo';
  const input=document.createElement('input');input.type='text';input.autocomplete='off';input.spellcheck=false;
  input.setAttribute('role','combobox');input.setAttribute('aria-expanded','false');input.setAttribute('aria-autocomplete','list');
  input.placeholder='Escriba para filtrar';
  const toggle=document.createElement('button');toggle.type='button';toggle.tabIndex=-1;toggle.textContent='▾';toggle.setAttribute('aria-label','Mostrar la lista');
  const list=document.createElement('div');list.setAttribute('role','listbox');list.hidden=true;
  wrap.append(input,toggle,list);
  select.after(wrap);select.hidden=true;select.tabIndex=-1;
  let shown=[],active=0,typed=false,lastValue=null;
  const text=()=>select.selectedOptions[0]?.textContent??'';
  function show(){input.value=text();lastValue=select.value;typed=false;}
  function close(){list.hidden=true;input.setAttribute('aria-expanded','false');}
  function paint(){
   list.replaceChildren();
   shown.slice(0,400).forEach((option,index)=>{
    const item=document.createElement('div');item.setAttribute('role','option');item.textContent=option.textContent;item.title=option.textContent;
    item.setAttribute('aria-selected',String(index===active));
    item.onmousedown=event=>{event.preventDefault();choose(option);};
    list.append(item);
   });
   if(!shown.length){const empty=document.createElement('div');empty.dataset.empty='';empty.textContent='Sin coincidencias';list.append(empty);}
   list.children[active]?.scrollIntoView?.({block:'nearest'});
  }
  function open(filter){
   if(select.disabled)return;
   const words=plain(filter).split(/\s+/).filter(Boolean);
   shown=[...select.options].filter(option=>!option.disabled&&words.every(word=>plain(option.textContent).includes(word)));
   active=Math.max(0,filter?0:shown.findIndex(option=>option.value===select.value));
   list.hidden=false;input.setAttribute('aria-expanded','true');paint();
  }
  function choose(option){
   if(!option)return;
   const changed=select.value!==option.value;
   select.value=option.value;show();close();
   if(changed){select.dispatchEvent(new Event('input',{bubbles:true}));select.dispatchEvent(new Event('change',{bubbles:true}));}
  }
  input.addEventListener('focus',()=>{select.dispatchEvent(new Event('focus'));select.dispatchEvent(new Event('mousedown'));setTimeout(()=>{if(document.activeElement===input){input.select();open('');}});});
  input.addEventListener('input',()=>{typed=true;open(input.value);});
  input.addEventListener('keydown',event=>{
   if(event.key==='ArrowDown'||event.key==='ArrowUp'){
    event.preventDefault();if(list.hidden){open(typed?input.value:'');return;}
    active=Math.max(0,Math.min(shown.length-1,active+(event.key==='ArrowDown'?1:-1)));paint();
   }else if(event.key==='Enter'){
    if(!list.hidden){event.preventDefault();event.stopPropagation();choose(shown[active]);}
   }else if(event.key==='Escape'){
    if(!list.hidden){event.preventDefault();event.stopPropagation();show();close();}
   }else if(event.key==='Tab'){
    if(!list.hidden&&typed&&shown[active])choose(shown[active]);else{show();close();}
   }
  });
  input.addEventListener('blur',()=>setTimeout(()=>{if(document.activeElement!==input){show();close();}},120));
  toggle.onmousedown=event=>{event.preventDefault();if(select.disabled)return;if(list.hidden){input.focus();open('');}else close();};
  const sync=()=>{
   input.disabled=select.disabled;toggle.disabled=select.disabled;
   if(document.activeElement!==input&&(select.value!==lastValue||input.value!==text()))show();
  };
  new MutationObserver(sync).observe(select,{attributes:true,attributeFilter:['disabled'],childList:true,subtree:true,characterData:true});
  select.addEventListener('change',()=>{if(document.activeElement!==input)show();});
  show();sync();
  combos.set(select,sync);
 }
 // Propiedad artículo uses the same typed filter for its Proveedor, Fabricante and Nuevo valor lists.
 window.sqlEnhanceCombo=select=>{if(select instanceof HTMLSelectElement&&!combos.has(select))enhance(select);};
 function enhanceAll(){
  for(const name of comboNames){
   const select=form.elements[name];
   if(select instanceof HTMLSelectElement&&!combos.has(select))enhance(select);
  }
 }
 enhanceAll();
 form.addEventListener('reset',()=>setTimeout(()=>combos.forEach(sync=>sync())));
 // Code that sets a value directly (loading an article, category defaults) fires no event: keep the text in step.
 setInterval(()=>{if(!form.offsetParent)return;enhanceAll();combos.forEach(sync=>sync());},400);
}
// Existencias: one box per active warehouse (its name and its units in SQL) and Total, the sum of those
// boxes. A warehouse switched on or added later gets its own box; one switched off or removed leaves.
// Apartados is not used.
let sqlArticleStock=null;
function sqlArticleStockPaint(){
 const grid=form.querySelector('.article-existence>.grid');if(!grid)return;
 const qty=key=>{if(!sqlArticleStock)return 0;const k=Object.keys(sqlArticleStock).find(k=>k.localeCompare(key,'es',{sensitivity:'accent'})===0);return Number(k?sqlArticleStock[k]:0)||0;};
 const fmt=n=>n.toLocaleString('es-CR',{maximumFractionDigits:3});
 const box=(text,value,attr)=>{const l=document.createElement('label');l.setAttribute(attr[0],attr[1]);const i=document.createElement('input');i.readOnly=true;i.tabIndex=-1;i.value=fmt(value);l.append(text,i);return l;};
 let total=0;
 const boxes=warehouseDirectory.filter(w=>w.active).sort((a,b)=>(a.code||'~').localeCompare(b.code||'~')).map(w=>{const n=qty(w.key);total+=n;return box(w.name,n,['data-stock-warehouse',w.key]);});
 for(const l of [...grid.children])if(!l.querySelector('[name]'))l.remove();
 grid.prepend(...boxes,box('Total',total,['data-stock-total','']));
 grid.style.gridTemplateColumns='repeat('+Math.min(boxes.length+1,4)+',minmax(0,1fr))';
}
window.sqlArticleStockPaint=sqlArticleStockPaint;
form.addEventListener('reset',()=>{sqlArticleStock=null;setTimeout(sqlArticleStockPaint);});
sqlArticleStockPaint();
// General, tidier (5/12/2026): Categoría 1-4 fit on one line, Presentaciones keeps only Cantidad por caja,
// Tipo y estado keeps Producto and Servicio plus Combos (not available yet, so disabled and never saved), and
// the checks sit on one row with Estado del artículo. Hidden fields stay in the form, so saving is unchanged.
{
 const style=document.createElement('style');
 style.textContent='@media (min-width:1000px) and (max-height:900px){#articulos-cedi .article-view #art-form fieldset.article-classification .grid>label{display:grid;grid-template-columns:5.9em minmax(0,1fr);align-items:center;white-space:nowrap}#articulos-cedi .article-view #art-form fieldset.article-presentations label{white-space:nowrap}}'+
  '#articulos-cedi #art-form fieldset.article-presentations .grid{grid-template-columns:repeat(2,minmax(0,1fr))}'+
  '#articulos-cedi #art-form fieldset.article-type{display:flex;flex-wrap:wrap;align-items:center;justify-content:space-between;gap:8px 16px}'+
  '#articulos-cedi #art-form fieldset.article-type>legend{flex-basis:100%}'+
  '#articulos-cedi #art-form fieldset.article-type>.checks{display:flex;flex-wrap:wrap;gap:4px 16px;border:0;margin:0;padding:0}'+
  '#articulos-cedi #art-form fieldset.article-type>.status-control{border:0;margin:0 0 0 auto;padding:0;display:flex;align-items:center;gap:10px}';
 root.append(style);
 const tidy=()=>{
  const sets=[...form.querySelectorAll('fieldset')],by=name=>sets.find(f=>f.querySelector(':scope>legend')?.textContent.trim()===name);
  const classes=by('Clasificación'),presentations=by('Presentaciones'),type=by('Tipo y estado');
  if(!classes||!presentations||!type)return false;
  if(type.querySelector('[data-article-combos]'))return true;
  classes.classList.add('article-classification');presentations.classList.add('article-presentations');type.classList.add('article-type');
  for(const name of ['fraccionado','automatico'])form.elements[name]?.closest('label')?.setAttribute('hidden','');
  for(const box of type.querySelectorAll('input[name=tipo]'))if(['Alquiler','Materia prima','Activo fijo'].includes(box.value))box.closest('label').hidden=true;
  const combos=document.createElement('label');combos.className='check';combos.title='Combos todavía no está disponible.';
  combos.innerHTML='<input type="checkbox" disabled data-article-combos>Combos';
  type.querySelector('.checks')?.append(combos);
  return true;
 };
 if(!tidy()){const timer=setInterval(()=>{if(tidy())clearInterval(timer);},300);setTimeout(()=>clearInterval(timer),30000);}
}
